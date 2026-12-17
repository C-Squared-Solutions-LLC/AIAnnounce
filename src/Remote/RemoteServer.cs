using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AIAnnounce.Remote;

// A parsed HTTP/1.1 request head. Bodies are only read for the pairing call.
sealed class HttpHead
{
    public string Method = "", Target = "";
    public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    public string Path => Target.Split('?', 2)[0];
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

    public static async Task<HttpHead?> ReadAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes];
        int length = 0;
        // one byte at a time: the head is small, and nothing past it may be consumed
        while (length < maxBytes)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(length, 1), ct);
            if (n == 0) return null;
            length++;
            if (length >= 4 && buffer[length - 4] == '\r' && buffer[length - 3] == '\n' && buffer[length - 2] == '\r' && buffer[length - 1] == '\n')
                return Parse(Encoding.ASCII.GetString(buffer, 0, length));
        }
        return null;
    }

    internal static HttpHead? Parse(string text)
    {
        var lines = text.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;
        var head = new HttpHead { Method = first[0], Target = first[1] };
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            head.Headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        return head;
    }
}

sealed class RemoteServer : IDisposable
{
    // 47823 was the first default, but Dropper (a file-sharing app) listens there too and wins the LAN address.
    public const int DefaultPort = 47861;
    public const int OldDefaultPort = 47823;
    const int PerAddress = 8;
    const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    readonly X509Certificate2 cert;
    readonly RemoteDevices devices;
    readonly RemoteHub hub;
    readonly FailureGate failures = new();
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim slots = new(48);
    readonly Dictionary<IPAddress, int> perAddress = new();
    TcpListener? listener;

    // Off: connections from outside the local network and Tailscale are dropped before TLS starts.
    public volatile bool AllowInternet;

    public RemoteServer(X509Certificate2 cert, RemoteDevices devices, RemoteHub hub)
    {
        this.cert = cert;
        this.devices = devices;
        this.hub = hub;
    }

    public int Port { get; private set; }

    public void Start(IPAddress address, int port)
    {
        listener = new TcpListener(address, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
        Log.Write($"remote: listening on {address}:{Port}");
    }

    async Task AcceptLoop()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener!.AcceptTcpClientAsync(stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            var ip = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (ip == null || !Admit(ip, AllowInternet) || !Enter(ip)) { client.Dispose(); continue; }
            if (!await slots.WaitAsync(0)) { Leave(ip); client.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await Handle(client); }
                catch (Exception ex) when (ex is IOException or AuthenticationException or WebSocketException or OperationCanceledException or ObjectDisposedException or SocketException) { }
                catch (Exception ex) { Log.Write("remote: " + ex.GetType().Name + " " + ex.Message); }
                finally { client.Dispose(); slots.Release(); Leave(ip); }
            });
        }
    }

    // One address can't hold every slot: a slow or hostile client leaves room for the phone.
    bool Enter(IPAddress ip)
    {
        lock (perAddress)
        {
            perAddress.TryGetValue(ip, out int n);
            if (n >= PerAddress) return false;
            perAddress[ip] = n + 1;
            return true;
        }
    }

    void Leave(IPAddress ip)
    {
        lock (perAddress)
        {
            if (!perAddress.TryGetValue(ip, out int n)) return;
            if (n <= 1) perAddress.Remove(ip); else perAddress[ip] = n - 1;
        }
    }

    public static bool Admit(IPAddress ip, bool allowInternet) => allowInternet || IsLocal(ip);

    // Pairing hands out a token, so it only happens on your own network or tailnet, never from the internet.
    public static bool MayPair(IPAddress ip) => IsLocal(ip);

    // Loopback, private ranges, link-local and Tailscale's 100.64.0.0/10.
    public static bool IsLocal(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    async Task Handle(TcpClient client)
    {
        string address = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
        if (failures.Blocked(address)) return;
        client.NoDelay = true;
        using var ssl = new SslStream(client.GetStream(), false);
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = cert,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificateRequired = false,
            }, handshake.Token);
        }
        HttpHead? head;
        using (var read = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            read.CancelAfter(TimeSpan.FromSeconds(15));
            head = await HttpHead.ReadAsync(ssl, 16 * 1024, read.Token);
        }
        if (head == null) return;
        if (await Route(client, ssl, head, address)) await Finish(client, ssl);
    }

    // Serves one request. True when a plain HTTP reply was written and the connection should now
    // be closed; false after a WebSocket session, which closes itself.
    async Task<bool> Route(TcpClient client, SslStream ssl, HttpHead head, string address)
    {
        if (head.Method == "POST" && head.Path == "/api/pair")
        {
            if (client.Client.RemoteEndPoint is not IPEndPoint { Address: var from } || !MayPair(from))
            {
                failures.Fail(address);
                Log.Write($"remote: pairing refused from {address}, outside the local network");
                await Respond(ssl, 403, "text/plain", "Pair on the same network as the PC, or over Tailscale. Once paired, the phone can connect from anywhere.");
                return true;
            }
            await Pair(ssl, head, address);
            return true;
        }
        string? auth = head.Header("Authorization");
        var device = auth != null && auth.StartsWith("Bearer ", StringComparison.Ordinal) ? devices.Authenticate(auth[7..].Trim()) : null;
        if (device == null)
        {
            failures.Fail(address);
            await Respond(ssl, 401, "text/plain", "Not paired");
            return true;
        }
        devices.Touch(device.Id);

        if (head.Method == "GET" && head.Path == "/api/ws" && string.Equals(head.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase))
        {
            await Upgrade(ssl, head, device);
            return false;
        }
        if (head.Method == "GET" && head.Path.StartsWith("/api/media/", StringComparison.Ordinal))
        {
            await Media(ssl, head, head.Path["/api/media/".Length..]);
            return true;
        }
        await Respond(ssl, 404, "text/plain", "Not found");
        return true;
    }

    // Ends a "Connection: close" reply gracefully: TLS close_notify, then a half-close, then a short
    // wait for the phone to hang up. Closing the socket straight away while the client still has
    // bytes in flight (a TLS 1.3 post-handshake record, say) makes Windows send a reset, and the
    // reset can discard the tail of the reply before the phone has read it.
    static async Task Finish(TcpClient client, SslStream ssl)
    {
        try
        {
            await ssl.ShutdownAsync();
            client.Client.Shutdown(SocketShutdown.Send);
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var sink = new byte[4096];
            var raw = client.GetStream();
            while (await raw.ReadAsync(sink, wait.Token) > 0) { }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
    }

    async Task Pair(SslStream ssl, HttpHead head, string address)
    {
        if (!int.TryParse(head.Header("Content-Length"), out int length) || length <= 0 || length > 4096)
        {
            await Respond(ssl, 400, "text/plain", "Bad request");
            return;
        }
        var body = new byte[length];
        int read = 0;
        while (read < length)
        {
            int n = await ssl.ReadAsync(body.AsMemory(read));
            if (n == 0) return;
            read += n;
        }
        string? code = null, name = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            code = Json.Str(doc.RootElement, "code");
            name = Json.Str(doc.RootElement, "name");
        }
        catch (JsonException) { }
        var paired = code != null ? devices.Pair(code, name ?? "Phone") : null;
        if (paired == null)
        {
            failures.Fail(address);
            Log.Write($"remote: pairing refused from {address}");
            await Respond(ssl, 403, "text/plain", "Pairing code not valid. Open Pair a phone on the PC again.");
            return;
        }
        Log.Write($"remote: paired {paired.Value.Device.Name} ({paired.Value.Device.Id}) from {address}");
        var reply = new JsonObject
        {
            ["deviceId"] = paired.Value.Device.Id,
            ["token"] = paired.Value.Token,
            ["pcName"] = Environment.MachineName,
        };
        await Respond(ssl, 200, "application/json", reply.ToJsonString());
    }

    async Task Upgrade(SslStream ssl, HttpHead head, RemoteDevices.Device device)
    {
        string? key = head.Header("Sec-WebSocket-Key");
        if (key == null)
        {
            await Respond(ssl, 400, "text/plain", "Bad request");
            return;
        }
        string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
        string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                          $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(response));
        using var socket = WebSocket.CreateFromStream(ssl, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
        await new RemoteClient(socket, device, hub).RunAsync(stop.Token);
    }

    async Task Media(SslStream ssl, HttpHead head, string id)
    {
        var media = hub.Media.Open(id);
        if (media == null)
        {
            await Respond(ssl, 404, "text/plain", "Gone");
            return;
        }
        using var stream = media.Value.Stream;
        long total = stream.Length, start = 0, end = total - 1;
        bool partial = false;
        if (head.Header("Range") is string range && range.StartsWith("bytes=", StringComparison.Ordinal) && !range.Contains(','))
        {
            var parts = range[6..].Split('-', 2);
            if (parts[0].Length == 0 && long.TryParse(parts[1], out long suffix)) { start = Math.Max(0, total - suffix); partial = true; }
            else if (long.TryParse(parts[0], out long s))
            {
                start = s;
                if (parts[1].Length > 0 && long.TryParse(parts[1], out long e)) end = Math.Min(e, total - 1);
                partial = true;
            }
            if (start > end || start >= total)
            {
                await ssl.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{total}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return;
            }
        }
        long count = end - start + 1;
        var sb = new StringBuilder();
        sb.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        sb.Append($"Content-Type: {media.Value.Mime}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\nCache-Control: private, max-age=3600\r\nConnection: close\r\n");
        if (partial) sb.Append($"Content-Range: bytes {start}-{end}/{total}\r\n");
        sb.Append("\r\n");
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()));
        if (head.Method == "HEAD") return;
        stream.Position = start;
        var buffer = new byte[64 * 1024];
        while (count > 0)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)));
            if (n <= 0) break;
            await ssl.WriteAsync(buffer.AsMemory(0, n));
            count -= n;
        }
    }

    static async Task Respond(Stream stream, int status, string type, string body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string reason = status switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\n" +
                      "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        stop.Cancel();
        try { listener?.Stop(); } catch (SocketException) { }
        hub.CloseAll();
    }
}

// One connected phone. Writes go through a queue so state pushes from the UI thread never block on
// a slow network.
sealed class RemoteClient
{
    readonly WebSocket socket;
    readonly RemoteHub hub;
    readonly Channel<string> outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });

    public RemoteClient(WebSocket socket, RemoteDevices.Device device, RemoteHub hub)
    {
        this.socket = socket;
        Device = device;
        this.hub = hub;
    }

    public RemoteDevices.Device Device { get; }
    public bool Quiet { get; set; }  // the phone is in the background: skip the machine stats

    public void Send(string json) => outbox.Writer.TryWrite(json);
    public void Close() => outbox.Writer.TryComplete();

    public async Task RunAsync(CancellationToken ct)
    {
        hub.Add(this);
        var writer = Task.Run(async () =>
        {
            try
            {
                await foreach (string json in outbox.Reader.ReadAllAsync(ct))
                    await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
                // answer the phone's close, or start one when the PC is closing the connection
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException) { }
        });
        try
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, result.Count);
                if (message.Length > 1024 * 1024) break;  // nothing the phone sends is this big
                if (!result.EndOfMessage) continue;
                string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                _ = hub.HandleAsync(this, text);
            }
        }
        finally
        {
            hub.Remove(this);
            outbox.Writer.TryComplete();
            await writer;
        }
    }
}
