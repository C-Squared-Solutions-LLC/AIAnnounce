using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIAnnounce;
using AIAnnounce.Remote;

static class RemoteChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "AIAnnounce-remote-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Reach(check);
        Dialogs(check);
        Devices(check, dir);
        Paths(check, dir);
        Paging(check, dir);
        Logins(check, dir);
        await Server(check, dir);
        OverlayState(check, dir);
    }

    // The real overlay's state as the phone gets it, and the QR window, built off screen.
    static void OverlayState(Action<bool, string> check, string dir)
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        var demo = (Snapshot)typeof(OverlayForm).Assembly.GetType("AIAnnounce.Program")!.GetMethod("Demo", flags)!.Invoke(null, null)!;
        var usage = new[] { new UsageInfo(new[] { new UsageLimit("Week", 73, DateTime.UtcNow.AddDays(3), "warning") }, "Max", DateTime.UtcNow, true) };
        using var form = new OverlayForm(Path.Combine(dir, "claude-none"), null, demo, usage);
        var state = (JsonObject)typeof(OverlayForm).GetMethod("RemoteState", flags)!.Invoke(form, null)!;
        var sessions = state["sessions"]!.AsArray();
        check(sessions.Count == demo.Sessions.Count, "Every session reaches the phone");
        bool shaped = sessions.All(n => n!["key"]!["pid"] != null && n["key"]!["id"] != null && n["state"] != null && n["takesPrompt"] != null && n["attentionKey"] != null);
        check(shaped, "Each session carries the key and fields the phone reads");
        check(sessions.Any(n => n!["alert"]!.GetValue<bool>()), "A demo session needing you is flagged for the phone");
        check(state["usage"]!.AsArray().Count == 1 && state["usage"]![0]!["limits"]![0]!["label"]!.GetValue<string>() == "Week", "Plan usage reaches the phone");
        check(state["settings"]!["pauseChoices"]!.AsArray().Count > 0 && state["logins"] is JsonArray, "Settings and logins reach the phone");
        string json = state.ToJsonString();
        check(!json.Contains("accessToken") && !json.Contains("refreshToken"), "No token is ever in the phone's state");

        // An overlay left beyond every screen (a monitor unplugged) comes back to the nearest one.
        check(Settings.Dir.Contains("AIAnnounce-tests-"), "The checks keep settings and the log out of the real data folder");
        var all = System.Windows.Forms.SystemInformation.VirtualScreen;
        form.Location = new System.Drawing.Point(all.Right + 4000, all.Top + 200);
        var onScreen = typeof(OverlayForm).GetMethod("IsOnScreen", flags)!;
        bool lost = !(bool)onScreen.Invoke(form, null)!;
        typeof(OverlayForm).GetMethod("BringOnScreen", flags)!.Invoke(form, null);
        check(lost && (bool)onScreen.Invoke(form, null)! && all.Contains(form.Location), "An overlay left off screen is brought back onto one");

        var devices = new RemoteDevices(Path.Combine(dir, "pair-devices.json"));
        devices.StartPairing(TimeSpan.FromMinutes(10));
        using var pair = new PairForm("aiannounce://pair?d=eyJ2IjoxfQ", devices, new[] { "100.64.0.1", "192.168.1.5" }, RemoteServer.DefaultPort);
        using var bmp = new System.Drawing.Bitmap(Math.Max(1, pair.Width), Math.Max(1, pair.Height));
        pair.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
        check(pair.Width > 200 && pair.Height > 200, "The pairing window lays out its QR code");
    }

    static void Dialogs(Action<bool, string> check)
    {
        string rule = new string('─', 120);
        // Claude's AskUserQuestion: quoted question, numbered options with wrapped descriptions, highlight on 4
        var q = DialogScreen.Parse(string.Join("\n",
            "● Earlier output", rule, "  Ask · Design", "",
            "  │ Do you approve the page design? It wraps across", "  │ two lines. 1. not an option",
            "    1. Approve (Recommended)", "       Starts building from these", "       nine pages.",
            "    2. Wait", "       Nothing is built yet.",
            "  ❯ 3. typed text",
            "", "  ↑/↓ to navigate · enter to submit", new string('─', 90) + " Session title ─", "-- title: x"));
        check(q.Text.EndsWith("Do you approve the page design? It wraps across two lines. 1. not an option", StringComparison.Ordinal),
            "A wrapped question reads as one paragraph, and a quoted \"1.\" isn't an option");
        check(q.Options.Count == 3 && q.Options[0].Description == "Starts building from these nine pages." && !q.Options[0].Selected
              && q.Selected?.Label == "typed text", "Options keep their wrapped descriptions, and the highlighted one is found");
        var skip = DialogScreen.Parse(string.Join("\n", rule, "  Pick", "    1. A", "    2. B", "    5. C", rule));
        check(skip.Options.Count == 2, "A number that skips ahead isn't an option");
        var sel = DialogScreen.Parse(string.Join("\n", rule, "  Pick one", "    1. A", "  ❯ 2. B", "    3. C", rule));
        check(sel.Selected?.Number == 2 && sel.Options.Count == 3, "The highlighted option is found");
        check(q.Hint == "↑/↓ to navigate · enter to submit", "The key hint is kept apart from the options");
        // a permission prompt in the older boxed style
        var box = DialogScreen.Parse(string.Join("\n",
            "╭" + new string('─', 60) + "╮", "│ Bash command                                               │", "│   git push origin main                                     │",
            "│ Do you want to proceed?                                    │", "│ ❯ 1. Yes                                                   │",
            "│   2. Yes, and don't ask again                              │", "│   3. No (esc)                                              │", "╰" + new string('─', 60) + "╯"));
        check(box.Options.Count == 3 && box.Selected?.Number == 1 && box.Text.Contains("git push origin main"), "A boxed permission prompt parses the same way");
        var idle = DialogScreen.Parse(string.Join("\n", "Some output", rule, "❯ ", rule, "  ? for shortcuts"));
        check(idle.Options.Count == 0, "An idle prompt has no options");
        var json = DialogScreen.ToJson(sel, Array.Empty<JsonObject>());
        check(json["options"]!.AsArray().Count == 3 && json["options"]![1]!["selected"]!.GetValue<bool>(), "The phone gets the options and the highlight");
    }

    static void Reach(Action<bool, string> check)
    {
        bool Local(string a) => RemoteServer.IsLocal(IPAddress.Parse(a));
        check(Local("127.0.0.1") && Local("192.168.2.10") && Local("10.1.2.3") && Local("172.20.0.1") && Local("100.101.102.103") && Local("::ffff:192.168.1.4"),
            "Loopback, private ranges and Tailscale count as local");
        check(!Local("8.8.8.8") && !Local("172.32.0.1") && !Local("100.128.0.1") && !Local("2001:4860::1"), "Public addresses don't");
        var outside = IPAddress.Parse("203.0.113.9");
        check(!RemoteServer.Admit(outside, false) && RemoteServer.Admit(outside, true) && RemoteServer.Admit(IPAddress.Parse("100.64.0.5"), false),
            "The internet gets in only when allowed; Tailscale always does");
        check(!RemoteServer.MayPair(outside) && RemoteServer.MayPair(IPAddress.Parse("192.168.1.4")) && RemoteServer.MayPair(IPAddress.Parse("100.64.0.5")),
            "Pairing works on the local network and Tailscale, never from the internet");
        check(OverlayForm.ValidHost("home.example.net") && OverlayForm.ValidHost("203.0.113.9") && !OverlayForm.ValidHost("http://x") &&
              !OverlayForm.ValidHost("x:443") && !OverlayForm.ValidHost("a/b") && !OverlayForm.ValidHost("-x") && !OverlayForm.ValidHost(""),
            "Only a bare DNS name or IP is accepted as the public address");
        var hosts = OverlayForm.PairingHosts("home.example.net");
        check(hosts[^1] == "home.example.net" && !OverlayForm.PairingHosts("bad/host").Contains("bad/host"), "The public address goes last in the pairing code");
    }

    static void Devices(Action<bool, string> check, string dir)
    {
        var devices = new RemoteDevices(Path.Combine(dir, "devices.json"));
        check(devices.Pair("anything", "Phone") == null, "No pairing without an open pairing window");
        string code = devices.StartPairing(TimeSpan.FromMinutes(1));
        check(devices.Pair(code + "x", "Phone") == null, "A wrong pairing code is refused");
        var paired = devices.Pair(code, "Pixel\u0007 9");
        check(paired != null && paired.Value.Device.Name == "Pixel 9", "The right code pairs, with control characters stripped from the name");
        check(devices.Pair(code, "Second") == null, "A pairing code works once");
        check(devices.Authenticate(paired!.Value.Token)?.Id == paired.Value.Device.Id && devices.Authenticate("nope") == null, "Tokens authenticate their own device only");
        check(!File.ReadAllText(Path.Combine(dir, "devices.json")).Contains(paired.Value.Token), "Only a hash of the token is stored");
        check(new RemoteDevices(Path.Combine(dir, "devices.json")).Authenticate(paired.Value.Token) != null, "Pairing survives a restart");
        devices.Remove(paired.Value.Device.Id);
        check(devices.Authenticate(paired.Value.Token) == null, "A removed phone's token stops working");
        string expired = devices.StartPairing(TimeSpan.FromMilliseconds(-1));
        check(devices.Pair(expired, "Late") == null, "An expired pairing code is refused");
        var gate = new FailureGate(3);
        for (int i = 0; i < 3; i++) gate.Fail("1.2.3.4");
        check(gate.Blocked("1.2.3.4") && !gate.Blocked("5.6.7.8"), "Repeated failures lock out that address only");
    }

    static void Paths(Action<bool, string> check, string dir)
    {
        string shots = Path.Combine(dir, "shots");
        Directory.CreateDirectory(shots);
        File.WriteAllBytes(Path.Combine(shots, "hero.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(shots, "clip.mp4"), new byte[] { 2 });
        string bash = "/" + char.ToLowerInvariant(dir[0]) + dir[2..].Replace('\\', '/') + "/shots/clip.mp4";
        string text = $"Saved {Path.Combine(shots, "hero.png")}, and the take is at {bash}. Also shots/hero.png and missing.png and notes.txt";
        var found = ChatReader.MediaPaths(text, dir).ToList();
        check(found.Count == 2 && found.Any(f => f.EndsWith("hero.png")) && found.Any(f => f.EndsWith("clip.mp4")),
            "Absolute, Git Bash and folder-relative media paths resolve; missing files and other types are skipped");
        check(ChatReader.MediaPaths("{\"file_path\":\"" + Path.Combine(shots, "hero.png").Replace("\\", "\\\\") + "\"}", "").Count() == 1,
            "JSON-escaped paths in tool input are found");

        // a long path-like line that ends in no picture (a build log, a long listing) once made the
        // pattern try every way of splitting it into folders, and its timeout escaped to the caller
        string listing = string.Concat(Enumerable.Repeat("src/module/part/", 400)) + "end and then " + Path.Combine(shots, "hero.png");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<string>? slow = null;
        try { slow = ChatReader.MediaPaths(listing, dir).ToList(); } catch (RegexMatchTimeoutException) { }
        check(slow is { Count: 1 } && clock.ElapsedMilliseconds < 500,
            $"A long path-like line is read quickly and doesn't throw (took {clock.ElapsedMilliseconds} ms, found {slow?.Count.ToString() ?? "an exception"})");
    }

    static string Line(object o) => JsonSerializer.Serialize(o);

    static void Paging(Action<bool, string> check, string dir)
    {
        string path = Path.Combine(dir, "long.jsonl");
        var lines = new List<string>();
        for (int i = 0; i < 150; i++)
            lines.Add(Line(new { type = i % 2 == 0 ? "user" : "assistant", timestamp = "2026-12-17T10:00:00Z", message = new { content = new[] { new { type = "text", text = $"message {i}" } } } }));
        lines.Insert(40, Line(new { type = "progress", data = "noise" }));
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        var session = Session(path, dir);
        var media = new MediaStore();
        var seen = new List<string>();
        long? before = null;
        int pages = 0;
        do
        {
            var page = ChatReader.Page(session, before, media);
            var texts = page["messages"]!.AsArray().Select(m => m!["text"]!.GetValue<string>()).ToList();
            seen.InsertRange(0, texts);
            before = page["before"]?.GetValue<long>();
            pages++;
        } while (before != null && pages < 10);
        check(pages == 3 && seen.Count == 150 && seen.Distinct().Count() == 150 && seen[0] == "message 0" && seen[^1] == "message 149",
            "Paging back through a transcript returns every message once, in order");
    }

    static SessionView Session(string transcript, string cwd, Cli source = Cli.Claude) => new()
    {
        SessionId = "s1", Pid = 4242, ProcStart = 99, Title = "Test", Project = "test", Cwd = cwd, Source = source, TranscriptPath = transcript,
    };

    static void Logins(Action<bool, string> check, string dir)
    {
        string claude = Path.Combine(dir, "claude");
        Directory.CreateDirectory(claude);
        string creds = Path.Combine(claude, ".credentials.json"), config = Path.Combine(claude, ".claude.json");
        void SignIn(string id, string email)
        {
            File.WriteAllText(creds, "{\"mcpOAuth\":{\"server\":{\"accessToken\":\"mcp-secret\"}},\"claudeAiOauth\":{\"accessToken\":\"access-" + id +
                "\",\"refreshToken\":\"refresh-" + id + "\",\"accountUuid\":\"" + id + "\",\"subscriptionType\":\"max\"}}");
            File.WriteAllText(config, "{\"projects\":{\"x\":1},\"oauthAccount\":{\"accountUuid\":\"" + id + "\",\"emailAddress\":\"" + email + "\",\"organizationName\":\"Org " + id + "\"}}");
        }
        var vault = new LoginVault(claude, Path.Combine(dir, "vault"));
        SignIn("acct-a", "a@example.com");
        check(vault.Capture() && !vault.Capture(), "The current login is saved once, then only when it changes");
        SignIn("acct-b", "b@example.com");
        vault.Capture();
        var list = vault.List();
        check(list.Count == 2 && list[0].Email == "b@example.com" && list[0].Active && list.Single(l => l.Email == "a@example.com").Org == "Org acct-a",
            "Both logins are listed, the one in use first");
        check(Directory.GetFiles(Path.Combine(dir, "vault")).All(f => !File.ReadAllText(f).Contains("refresh-") && !File.ReadAllText(f).Contains("example.com")),
            "Saved logins are encrypted at rest");
        check(vault.Switch("acct-a") == null, "Switching to a saved login succeeds");
        var c = JsonNode.Parse(File.ReadAllText(creds))!;
        var cfg = JsonNode.Parse(File.ReadAllText(config))!;
        check(c["claudeAiOauth"]!["refreshToken"]!.GetValue<string>() == "refresh-acct-a" && c["mcpOAuth"]!["server"]!["accessToken"]!.GetValue<string>() == "mcp-secret",
            "A switch swaps only the Claude login; MCP server tokens stay");
        check(cfg["oauthAccount"]!["emailAddress"]!.GetValue<string>() == "a@example.com" && cfg["projects"]!["x"]!.GetValue<int>() == 1,
            "The account details follow, and the rest of .claude.json is kept");
        // B refreshed its token while in use; switching away must keep that newest copy
        SignIn("acct-b", "b@example.com");
        File.WriteAllText(creds, File.ReadAllText(creds).Replace("refresh-acct-b", "refresh-acct-b-rotated"));
        vault.Switch("acct-a");
        vault.Switch("acct-b");
        check(JsonNode.Parse(File.ReadAllText(creds))!["claudeAiOauth"]!["refreshToken"]!.GetValue<string>() == "refresh-acct-b-rotated",
            "Switching away saves the login's newest token first");
        check(!vault.Forget("acct-b") && vault.Forget("acct-a") && vault.List().Count == 1, "The login in use can't be forgotten; others can");
        check(vault.Switch("acct-zzz") != null, "An unknown login is refused");
    }

    sealed class Pinned
    {
        public static RemoteCertificateValidationCallback For(string pin) => (_, cert, _, _) =>
            cert != null && Convert.ToBase64String(SHA256.HashData(new X509Certificate2(cert).PublicKey.ExportSubjectPublicKeyInfo())) == pin;
    }

    static async Task Server(Action<bool, string> check, string dir)
    {
        using var cert = RemoteCert.CreateEphemeral();
        string pin = RemoteCert.Pin(cert);
        var devices = new RemoteDevices(Path.Combine(dir, "server-devices.json"));
        string png = Path.Combine(dir, "shot.png");
        byte[] pngBytes = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(png, pngBytes);
        string transcript = Path.Combine(dir, "chat.jsonl");
        byte[] inlineBytes = { 137, 80, 78, 71, 9, 9 };
        File.WriteAllText(transcript, string.Join("\n",
            Line(new { type = "user", timestamp = "2026-12-17T10:00:00Z", message = new { content = "Render the hero shot" } }),
            Line(new
            {
                type = "assistant", timestamp = "2026-12-17T10:00:05Z",
                message = new { content = new object[] { new { type = "text", text = "Done, see " + png }, new { type = "tool_use", id = "t1", name = "Read", input = new { file_path = png } } } },
            }),
            Line(new
            {
                type = "user", timestamp = "2026-12-17T10:00:06Z",
                message = new { content = new object[] { new { type = "tool_result", tool_use_id = "t1", content = new object[] { new { type = "image", source = new { type = "base64", media_type = "image/png", data = Convert.ToBase64String(inlineBytes) } } } } } },
            })) + "\n");
        var session = Session(transcript, dir);
        var actions = new List<string>();
        var hub = new RemoteHub
        {
            FindSession = key => key.Matches(session) ? session : null,
            Actions = (client, action, args) =>
            {
                actions.Add(action);
                return action == "boom" ? throw new RemoteRefusal("Nope.") : Task.FromResult<JsonNode?>(new JsonObject { ["did"] = action });
            },
        };
        using var server = new RemoteServer(cert, devices, hub);
        server.Start(IPAddress.Loopback, 0);
        string origin = $"https://127.0.0.1:{server.Port}";

        using var pinned = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = Pinned.For(pin) } });
        using var wrongPin = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = Pinned.For(Convert.ToBase64String(new byte[32])) } });
        bool refused = false;
        try { await wrongPin.GetAsync(origin + "/api/ws"); }
        catch (HttpRequestException) { refused = true; }
        check(refused, "A client pinned to another key refuses the connection");

        // One address can hold at most 8 connections: a 9th is closed before TLS starts.
        var hogs = new List<System.Net.Sockets.TcpClient>();
        for (int i = 0; i < 8; i++) { var t = new System.Net.Sockets.TcpClient(); await t.ConnectAsync(IPAddress.Loopback, server.Port); hogs.Add(t); }
        await Task.Delay(300);
        using (var ninth = new System.Net.Sockets.TcpClient())
        {
            await ninth.ConnectAsync(IPAddress.Loopback, server.Port);
            var buffer = new byte[1];
            var read = ninth.GetStream().ReadAsync(buffer).AsTask();
            bool closed = await Task.WhenAny(read, Task.Delay(3000)) == read && read.Result == 0;
            check(closed, "A ninth connection from one address is turned away");
        }
        hogs.ForEach(t => t.Dispose());
        await Task.Delay(300);

        var bad = await pinned.PostAsync(origin + "/api/pair", new StringContent("{\"code\":\"guess\",\"name\":\"Mallory\"}"));
        check(bad.StatusCode == HttpStatusCode.Forbidden, "Pairing with a guessed code is refused");
        string code = devices.StartPairing(TimeSpan.FromMinutes(1));
        var pair = await pinned.PostAsync(origin + "/api/pair", new StringContent("{\"code\":\"" + code + "\",\"name\":\"Pixel\"}"));
        var paired = JsonNode.Parse(await pair.Content.ReadAsStringAsync())!;
        string token = paired["token"]!.GetValue<string>();
        check(pair.IsSuccessStatusCode && token.Length >= 40, "Pairing over TLS returns a device token");

        var anon = await pinned.GetAsync(origin + "/api/media/x");
        check(anon.StatusCode == HttpStatusCode.Unauthorized, "Requests without a token are refused");

        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = Pinned.For(pin);
        ws.Options.SetRequestHeader("Authorization", "Bearer " + token);
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.Port}/api/ws"), CancellationToken.None);
        var hello = await Receive(ws);
        check(hello["t"]!.GetValue<string>() == "hello" && hello["device"]!["name"]!.GetValue<string>() == "Pixel", "A connected phone is greeted by name");
        hub.PublishState(new JsonObject { ["sessions"] = new JsonArray() });
        check((await Receive(ws))["t"]!.GetValue<string>() == "state", "State reaches the phone");
        hub.PublishState(new JsonObject { ["sessions"] = new JsonArray() });
        hub.PublishEvent(new JsonObject { ["kind"] = "finished" });
        check((await Receive(ws))["t"]!.GetValue<string>() == "event", "Unchanged state isn't sent twice");

        var keyJson = new JsonObject { ["pid"] = session.Pid, ["procStart"] = session.ProcStart, ["id"] = session.SessionId };
        await Send(ws, new JsonObject { ["id"] = 7, ["action"] = "chat", ["args"] = new JsonObject { ["session"] = keyJson } });
        var chat = await Receive(ws);
        var messages = chat["data"]!["messages"]!.AsArray();
        check(chat["id"]!.GetValue<long>() == 7 && chat["ok"]!.GetValue<bool>() && messages.Count == 4, "The chat comes back as messages");
        var refs = messages.SelectMany(m => m!["media"]?.AsArray() ?? new JsonArray()).Select(x => x!["ref"]!.GetValue<string>()).Distinct().ToList();
        check(refs.Count == 2, "A referenced file and an inline image both become media");
        check(!chat.ToJsonString().Contains(Convert.ToBase64String(inlineBytes)), "Inline images aren't sent inside the chat");

        var authed = new HttpRequestMessage(HttpMethod.Get, origin + "/api/media/" + refs[0]);
        authed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var file = await pinned.SendAsync(authed);
        check(file.IsSuccessStatusCode && (await file.Content.ReadAsByteArrayAsync()).SequenceEqual(pngBytes) && file.Content.Headers.ContentType?.MediaType == "image/png",
            "A referenced file downloads with its type");
        var ranged = new HttpRequestMessage(HttpMethod.Get, origin + "/api/media/" + refs[0]);
        ranged.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        ranged.Headers.Range = new RangeHeaderValue(100, 199);
        var part = await pinned.SendAsync(ranged);
        check(part.StatusCode == HttpStatusCode.PartialContent && (await part.Content.ReadAsByteArrayAsync()).SequenceEqual(pngBytes[100..200]),
            "Range requests stream part of a video");
        var inline = new HttpRequestMessage(HttpMethod.Get, origin + "/api/media/" + refs[1]);
        inline.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        check((await (await pinned.SendAsync(inline)).Content.ReadAsByteArrayAsync()).SequenceEqual(inlineBytes), "An inline image decodes from the transcript");
        var guess = new HttpRequestMessage(HttpMethod.Get, origin + "/api/media/" + Uri.EscapeDataString(png));
        guess.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        check((await pinned.SendAsync(guess)).StatusCode == HttpStatusCode.NotFound, "A raw file path is never served");

        await Send(ws, new JsonObject { ["id"] = 8, ["action"] = "pauseToggle" });
        var did = await Receive(ws);
        await Send(ws, new JsonObject { ["id"] = 9, ["action"] = "boom" });
        var no = await Receive(ws);
        check(did["data"]!["did"]!.GetValue<string>() == "pauseToggle" && !no["ok"]!.GetValue<bool>() && no["error"]!.GetValue<string>() == "Nope.",
            "Actions reach the overlay and refusals come back with their reason");
        await Send(ws, new JsonObject { ["id"] = 10, ["action"] = "chat", ["args"] = new JsonObject { ["session"] = new JsonObject { ["pid"] = 1, ["procStart"] = 2, ["id"] = "other" } } });
        check(!(await Receive(ws))["ok"]!.GetValue<bool>(), "A session the PC doesn't have is refused");
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
    }

    static async Task Send(ClientWebSocket ws, JsonObject o) =>
        await ws.SendAsync(Encoding.UTF8.GetBytes(o.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

    static async Task<JsonNode> Receive(ClientWebSocket ws)
    {
        var buffer = new byte[1 << 20];
        using var ms = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, timeout.Token);
            ms.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(ms.ToArray())!;
    }
}
