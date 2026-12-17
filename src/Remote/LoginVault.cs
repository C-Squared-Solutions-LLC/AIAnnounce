using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIAnnounce.Remote;

// Claude logins this PC has used, so you can switch between them from the phone. Claude Code keeps
// one login: claudeAiOauth in .credentials.json plus oauthAccount in .claude.json. Whenever a login is
// current, its latest copy is saved here, encrypted with Windows DPAPI for this Windows user. Switching
// writes another saved login back into those two places and leaves everything else (MCP server
// tokens, settings, project history) alone. Tokens never leave this PC; the phone sees names only.
//
// Refresh tokens rotate when used. Only the current login is ever used, and it's re-saved before a
// switch away, so the saved copy of every other login is the newest one there is.
sealed class LoginVault
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AIAnnounce login vault v1");
    readonly string claudeDir, credentialsPath, dir;

    public sealed record Login(string Id, string? Email, string? Name, string? Org, string? Plan, DateTime SavedAt, bool Active, bool Expired);

    public LoginVault(string claudeDir, string vaultDir)
    {
        this.claudeDir = claudeDir;
        credentialsPath = Path.Combine(claudeDir, ".credentials.json");
        dir = vaultDir;
    }

    // .claude.json lives beside the .claude folder, or inside it when CLAUDE_CONFIG_DIR is set
    string configPath
    {
        get
        {
            string inside = Path.Combine(claudeDir, ".claude.json");
            return File.Exists(inside) ? inside
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(claudeDir).TrimEnd('\\', '/')) ?? claudeDir, ".claude.json");
        }
    }

    sealed class Saved
    {
        public string Id { get; set; } = "";
        public JsonObject? Oauth { get; set; }
        public JsonObject? Account { get; set; }
        public DateTime SavedAt { get; set; }
    }

    string FileFor(string id) => Path.Combine(dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..20] + ".bin");

    (JsonObject? Oauth, JsonObject? Account) ReadCurrent()
    {
        JsonObject? oauth = null, account = null;
        try
        {
            if (File.Exists(credentialsPath))
                oauth = JsonNode.Parse(Encoding.UTF8.GetString(Json.ReadShared(credentialsPath)))?["claudeAiOauth"] as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        try
        {
            if (File.Exists(configPath))
                account = JsonNode.Parse(Encoding.UTF8.GetString(Json.ReadShared(configPath)))?["oauthAccount"] as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return (oauth?.DeepClone() as JsonObject, account?.DeepClone() as JsonObject);
    }

    static string? IdOf(JsonObject? oauth, JsonObject? account) =>
        oauth?["accountUuid"]?.GetValue<string>() ?? account?["accountUuid"]?.GetValue<string>();

    public string? CurrentId
    {
        get
        {
            var (oauth, account) = ReadCurrent();
            return oauth == null ? null : IdOf(oauth, account);
        }
    }

    // Saves the current login if it changed since it was last saved. Cheap enough for a timer.
    public bool Capture()
    {
        var (oauth, account) = ReadCurrent();
        string? id = IdOf(oauth, account);
        if (oauth == null || id == null || oauth["refreshToken"] == null) return false;
        if (account != null && account["accountUuid"]?.GetValue<string>() is string other && other != id) account = null;  // not this login's details
        var existing = Load(id);
        account ??= existing?.Account;
        if (existing != null && JsonNode.DeepEquals(existing.Oauth, oauth) && JsonNode.DeepEquals(existing.Account, account)) return false;
        Store(new Saved { Id = id, Oauth = oauth, Account = account, SavedAt = DateTime.UtcNow });
        if (existing == null) Log.Write("logins: saved a new Claude login");
        return true;
    }

    public IReadOnlyList<Login> List()
    {
        string? current = CurrentId;
        var list = new List<Login>();
        if (!Directory.Exists(dir)) return list;
        foreach (string file in Directory.EnumerateFiles(dir, "*.bin"))
        {
            var s = Read(file);
            if (s?.Oauth == null) continue;
            long refreshExpires = s.Oauth["refreshTokenExpiresAt"] is JsonValue v && v.TryGetValue(out long ms) ? ms : 0;
            list.Add(new Login(s.Id,
                Str(s.Account, "emailAddress"),
                Str(s.Account, "displayName") ?? Str(s.Account, "fullName"),
                Str(s.Account, "organizationName"),
                Str(s.Account, "planDisplayName") ?? Str(s.Oauth, "subscriptionType"),
                s.SavedAt, s.Id == current,
                refreshExpires > 0 && Json.FromUnixMs(refreshExpires) < DateTime.UtcNow));
        }
        return list.OrderByDescending(l => l.Active).ThenBy(l => l.Email ?? l.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string? Str(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    // Null on success, or why nothing changed.
    public string? Switch(string id)
    {
        Capture();
        var target = Load(id);
        if (target?.Oauth == null) return "That login isn't saved on this PC.";
        if (CurrentId == id) return null;
        try
        {
            var credentials = File.Exists(credentialsPath)
                ? JsonNode.Parse(Encoding.UTF8.GetString(Json.ReadShared(credentialsPath))) as JsonObject ?? new JsonObject()
                : new JsonObject();
            credentials["claudeAiOauth"] = target.Oauth.DeepClone();
            WriteAtomic(credentialsPath, credentials.ToJsonString());
            if (target.Account != null && File.Exists(configPath))
            {
                var config = JsonNode.Parse(Encoding.UTF8.GetString(Json.ReadShared(configPath))) as JsonObject;
                if (config != null)
                {
                    config["oauthAccount"] = target.Account.DeepClone();
                    WriteAtomic(configPath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write("logins: switch failed: " + ex.Message);
            return "Couldn't write Claude's login files: " + ex.Message;
        }
        Log.Write("logins: switched Claude login");
        return null;
    }

    public bool Forget(string id)
    {
        if (CurrentId == id) return false;
        string file = FileFor(id);
        if (!File.Exists(file)) return false;
        File.Delete(file);
        return true;
    }

    Saved? Load(string id) => Read(FileFor(id));

    static Saved? Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<Saved>(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    void Store(Saved s)
    {
        Directory.CreateDirectory(dir);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(s);
        try { WriteAtomic(FileFor(s.Id), ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    static void WriteAtomic(string path, string text) => WriteAtomic(path, new UTF8Encoding(false).GetBytes(text));

    static void WriteAtomic(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
