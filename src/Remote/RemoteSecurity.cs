using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace AIAnnounce.Remote;

// The phone talks to this PC over TLS with a self-signed certificate. No CA vouches for it, so the
// phone pins its public key instead: the pin travels in the pairing QR code, out of band.
static class RemoteCert
{
    const string Subject = "CN=AI Announce remote access";

    // Kept in the user's certificate store with a persisted key, because SChannel can't serve TLS
    // from an ephemeral key. The thumbprint file says which one is ours.
    public static X509Certificate2 LoadOrCreate(string dir)
    {
        Directory.CreateDirectory(dir);
        string marker = Path.Combine(dir, "cert.thumbprint");
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        if (File.Exists(marker))
        {
            string thumbprint = File.ReadAllText(marker).Trim();
            var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false);
            if (found.Count > 0 && found[0].HasPrivateKey && found[0].NotAfter > DateTime.Now.AddDays(30)) return found[0];
        }
        using var made = Create();
        var cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);
        cert.FriendlyName = "AI Announce remote access";
        store.Add(cert);
        File.WriteAllText(marker, cert.Thumbprint);
        return cert;
    }

    // A throwaway certificate whose key lives only as long as the object, for tests.
    internal static X509Certificate2 CreateEphemeral()
    {
        using var made = Create();
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
    }

    static X509Certificate2 Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
    }

    // SHA-256 of the SubjectPublicKeyInfo, base64: what the phone compares the server's key against.
    public static string Pin(X509Certificate2 cert) =>
        Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
}

// Paired phones. Each holds a random 256-bit token; only its SHA-256 is stored here. A phone pairs by
// presenting the one-time code from the QR code while the pairing window is open.
sealed class RemoteDevices
{
    public sealed record Device(string Id, string Name, string TokenHash, DateTime Paired, DateTime LastSeen);

    readonly string path;
    readonly object gate = new();
    readonly List<Device> devices = new();
    string? pairingCode;
    DateTime pairingUntil;
    DateTime lastSaved;

    public RemoteDevices(string path)
    {
        this.path = path;
        try
        {
            if (File.Exists(path)) devices.AddRange(JsonSerializer.Deserialize<List<Device>>(File.ReadAllText(path)) ?? new());
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write("remote devices: " + ex.Message);
        }
    }

    public IReadOnlyList<Device> List { get { lock (gate) return devices.ToList(); } }
    public event Action? Changed;

    public static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));
    static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // A fresh single-use code; opening the pairing window again replaces the old one.
    public string StartPairing(TimeSpan life)
    {
        lock (gate)
        {
            pairingCode = Random(18);
            pairingUntil = DateTime.UtcNow + life;
            return pairingCode;
        }
    }

    public void StopPairing()
    {
        lock (gate) pairingCode = null;
    }

    public bool PairingOpen { get { lock (gate) return pairingCode != null && DateTime.UtcNow < pairingUntil; } }

    public (Device Device, string Token)? Pair(string code, string name)
    {
        lock (gate)
        {
            if (pairingCode == null || DateTime.UtcNow >= pairingUntil) return null;
            bool match = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(pairingCode));
            if (!match) return null;
            pairingCode = null;  // single use
            string token = Random(32);
            name = new string(name.Where(c => !char.IsControl(c)).Take(60).ToArray()).Trim();
            var device = new Device(Random(9), name.Length > 0 ? name : "Phone", Hash(token), DateTime.UtcNow, DateTime.UtcNow);
            devices.Add(device);
            Save();
            Changed?.Invoke();
            return (device, token);
        }
    }

    public Device? Authenticate(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200) return null;
        byte[] hash = Encoding.ASCII.GetBytes(Hash(token));
        lock (gate)
        {
            Device? found = null;
            // compare against every device, so the time taken says nothing about which one matched
            foreach (var d in devices)
                if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(d.TokenHash))) found = d;
            return found;
        }
    }

    public void Touch(string id)
    {
        lock (gate)
        {
            int i = devices.FindIndex(d => d.Id == id);
            if (i < 0) return;
            devices[i] = devices[i] with { LastSeen = DateTime.UtcNow };
            if (DateTime.UtcNow - lastSaved > TimeSpan.FromMinutes(5)) Save();
        }
    }

    public bool Remove(string id)
    {
        bool removed;
        lock (gate)
        {
            removed = devices.RemoveAll(d => d.Id == id) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(devices, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
            lastSaved = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("remote devices save: " + ex.Message);
        }
    }
}

// Too many bad tokens or pairing codes from one address shuts that address out for a while.
sealed class FailureGate
{
    readonly Dictionary<string, List<DateTime>> failures = new();
    readonly int limit;
    readonly TimeSpan window;

    public FailureGate(int limit = 10, TimeSpan? window = null)
    {
        this.limit = limit;
        this.window = window ?? TimeSpan.FromMinutes(10);
    }

    public bool Blocked(string address)
    {
        lock (failures)
        {
            if (!failures.TryGetValue(address, out var list)) return false;
            list.RemoveAll(t => DateTime.UtcNow - t > window);
            return list.Count >= limit;
        }
    }

    public void Fail(string address)
    {
        lock (failures)
        {
            if (!failures.TryGetValue(address, out var list)) failures[address] = list = new();
            list.Add(DateTime.UtcNow);
            if (list.Count == limit) Log.Write($"remote: {address} shut out for {window.TotalMinutes:0} minutes after {limit} failures");
            if (failures.Count > 1000)
            {
                // drop expired entries; a flood of addresses can't wipe out a lockout that's still running
                foreach (var key in failures.Where(kv => kv.Value.TrueForAll(t => DateTime.UtcNow - t > window)).Select(kv => kv.Key).ToList())
                    failures.Remove(key);
                if (failures.Count > 5000) failures.Remove(failures.OrderBy(kv => kv.Value.LastOrDefault()).First().Key);
            }
        }
    }
}
