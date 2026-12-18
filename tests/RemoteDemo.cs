using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIAnnounce;
using AIAnnounce.Remote;

// A pretend PC for trying the phone app: `AIAnnounce.Tests --remote-demo <dir> [port] [--name <pc>]`.
// Listens on loopback only (an Android emulator reaches it at 10.0.2.2) with a throwaway
// certificate, serves made-up sessions, and writes the pairing link to <dir>/link.txt.
static class RemoteDemo
{
    public static async Task<int> Run(string[] args)
    {
        string dir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "aiannounce-remote-demo"));
        int port = args.Length > 1 && int.TryParse(args[1], out int p) ? p : RemoteServer.DefaultPort;
        Directory.CreateDirectory(dir);

        using var cert = RemoteCert.CreateEphemeral();
        var devices = new RemoteDevices(Path.Combine(dir, "devices.json"));
        string repo = AppContext.BaseDirectory;
        while (repo.Length > 3 && !File.Exists(Path.Combine(repo, "AIAnnounce.csproj"))) repo = Path.GetDirectoryName(repo)!;
        string image = Path.Combine(dir, "overlay.png");
        File.Copy(Path.Combine(repo, "docs", "overlay.png"), image, true);
        // a second picture, so the phone's viewer has a next and a previous
        string variant = Path.Combine(dir, "overlay-mirrored.png");
        using (var bmp = new System.Drawing.Bitmap(image)) { bmp.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipX); bmp.Save(variant); }
        string video = Path.Combine(dir, "clip.mp4");
        string transcript = Path.Combine(dir, "chat.jsonl");
        var lines = new List<string>();
        var at = DateTime.UtcNow.AddMinutes(-30);
        for (int i = 0; i < 80; i++)
        {
            lines.Add(Line(new { type = "user", timestamp = at.AddSeconds(i * 20).ToString("o"), message = new { content = $"Step {i}: tidy the next module" } }));
            lines.Add(Line(new { type = "assistant", timestamp = at.AddSeconds(i * 20 + 5).ToString("o"), message = new { content = new object[] { new { type = "text", text = $"Module {i} is tidy. Tests pass." } } } }));
        }
        lines.Add(Line(new { type = "user", timestamp = DateTime.UtcNow.AddMinutes(-2).ToString("o"), message = new { content = "Render the overlay and show me" } }));
        lines.Add(Line(new
        {
            type = "assistant", timestamp = DateTime.UtcNow.AddMinutes(-1).ToString("o"),
            message = new
            {
                content = new object[]
                {
                    new { type = "text", text = $"Rendered it to {image} with a mirrored take at {variant}" + (File.Exists(video) ? $" and recorded {video}" : "") + ". Want me to commit?" },
                    new { type = "tool_use", id = "t1", name = "Bash", input = new { command = "dotnet build -c Release", description = "Build" } },
                },
            },
        }));
        lines.Add(Line(new
        {
            type = "user", timestamp = DateTime.UtcNow.AddSeconds(-50).ToString("o"),
            message = new { content = new object[] { new { type = "tool_result", tool_use_id = "t1", content = "  Determining projects to restore...\n  AIAnnounce -> bin/Release/AIAnnounce.dll\nBuild succeeded.\n    0 Warning(s)\n    0 Error(s)" } } },
        }));
        lines.Add(Line(new
        {
            type = "assistant", timestamp = DateTime.UtcNow.AddSeconds(-45).ToString("o"),
            message = new { content = new object[] { new { type = "tool_use", id = "t2", name = "Read", input = new { file_path = "src/OverlayForm.cs" } } } },
        }));
        lines.Add(Line(new
        {
            type = "user", timestamp = DateTime.UtcNow.AddSeconds(-44).ToString("o"),
            message = new { content = new object[] { new { type = "tool_result", tool_use_id = "t2", content = "1  using System;\n2  using System.Drawing;" } } },
        }));
        lines.Add(Line(new { type = "assistant", timestamp = DateTime.UtcNow.AddSeconds(-40).ToString("o"), message = new { content = new object[] { new { type = "text", text = "## Build results\n\nThe build is **clean**. Two things changed:\n\n| Area | Before | After | Notes |\n|:-----|-------:|------:|:------|\n| Overlay | 412 ms | 180 ms | `Paint` cached |\n| Startup | 1.9 s | 1.2 s | lazy *fonts* |\n| Memory | 210 MB | 188 MB | ~~leak~~ fixed |\n\n- Tests pass\n- Lint is clean\n  1. no warnings\n\n> Ready when you are.\n\n```bash\ndotnet test -c Release\n```" } } } }));
        File.WriteAllText(transcript, string.Join("\n", lines) + "\n");

        var sessions = new List<SessionView>
        {
            new() { SessionId = "demo-1", Pid = 4101, ProcStart = 134_093_721_600_000_011, Title = "overlay-polish", Project = "AIAnnounce", Cwd = dir, Source = Cli.Claude, TranscriptPath = transcript },
            new() { SessionId = "demo-2", Pid = 4102, ProcStart = 134_093_721_600_000_012, Title = "api-refactor", Project = "server", Cwd = dir, Source = Cli.Claude, TranscriptPath = transcript },
            new() { SessionId = "demo-3", Pid = 4103, ProcStart = 134_093_721_600_000_013, Title = "docs-pass", Project = "docs", Cwd = dir, Source = Cli.Codex },
        };
        // mutable demo state
        bool waiting = true, paused = false, notifications = true, sound = true, hideIdle = false;
        int attention = 1;
        var startedAt = DateTime.UtcNow.AddSeconds(-95);
        // closing: pid -> when its close was asked; it shows "closing" for 3 s, then leaves the list
        var closing = new Dictionary<int, DateTime>();
        // the question on demo-1's fake terminal: which option is highlighted, and what's typed into "Other"
        int highlight = 0;
        string other = "";
        string question = $"Do you approve the overlay design for the release? The full render is {image}";
        string Screen()
        {
            var opts = new[] { ("Approve (Recommended)", "Ship it as rendered."), ("Change the colours", "I redo the palette and show you again."), ("Wait", "Nothing changes yet.") };
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("● Rendered the overlay.").AppendLine(new string('─', 110)).AppendLine("  Ask · Design").AppendLine();
            sb.AppendLine("  │ " + question);
            for (int i = 0; i < opts.Length; i++) sb.AppendLine($"  {(highlight == i ? "❯" : " ")} {i + 1}. {opts[i].Item1}").AppendLine($"       {opts[i].Item2}");
            sb.AppendLine($"  {(highlight == 3 ? "❯" : " ")} 4. {(other.Length > 0 ? other : "Type something.")}").AppendLine();
            sb.AppendLine("  ↑/↓ to navigate · enter to submit · esc to cancel").AppendLine(new string('─', 96) + " overlay-polish ─");
            return sb.ToString();
        }
        // each Claude session's model and effort, as /model and /effort would leave them
        var presets = ModelSwitch.Defaults();
        var models = new Dictionary<int, (string Model, string? Effort)> { [4101] = ("Opus 5.5", "max"), [4102] = ("Fable 5.2", null) };
        string activeLogin = "acct-a";
        int? pauseWeek = 90;

        // --name <pc>: a second demo PC beside the first, for trying several PCs on one phone
        int named = Array.IndexOf(args, "--name");
        string pcName = named >= 0 && named + 1 < args.Length ? args[named + 1] : "DEMO-PC";
        var hub = new RemoteHub { FindSession = key => sessions.FirstOrDefault(s => key.Matches(s)) };
        JsonObject Key(SessionView s) => new() { ["pid"] = s.Pid, ["procStart"] = s.ProcStart, ["id"] = s.SessionId };
        void Publish()
        {
            var now = DateTime.UtcNow;
            JsonObject S(SessionView s, string state, string status, bool alert, string? attn, string? kind, string? activity) => new()
            {
                ["key"] = Key(s), ["source"] = s.Source.ToString(), ["product"] = s.Source == Cli.Codex ? "Codex" : "Claude Code",
                ["title"] = s.Title, ["project"] = s.Project, ["cwd"] = s.Cwd, ["state"] = state, ["statusText"] = status,
                ["since"] = startedAt.ToString("o"), ["attention"] = attn, ["attentionKind"] = kind,
                ["attentionKey"] = alert ? $"{s.SessionId}-{attention}" : "", ["activity"] = activity, ["alert"] = alert,
                ["paused"] = paused && state == "Busy", ["pauseLabel"] = paused && state == "Busy" ? "Paused for usage" : null, ["pauseError"] = null,
                ["takesPrompt"] = state is "Idle" or "Asked", ["takesQueued"] = state == "Busy" && s.Source == Cli.Claude, ["backgroundOnly"] = false, ["canRestart"] = state == "Idle", ["restarting"] = false,
                ["cpu"] = s.Pid switch { 4102 => 14.5, 4101 => 0.4, _ => 0.0 }, ["memory"] = s.Pid switch { 4101 => 612L << 20, 4102 => 1530L << 20, _ => 48L << 20 },
                ["processes"] = 30, ["closing"] = closing.ContainsKey(s.Pid),
                ["version"] = "2.1.0", ["latestVersion"] = "2.1.0", ["hasChat"] = s.TranscriptPath != null,
                ["model"] = models.TryGetValue(s.Pid, out var m) ? m.Model : null, ["effort"] = models.TryGetValue(s.Pid, out m) ? m.Effort : null,
                ["preset"] = models.TryGetValue(s.Pid, out m) ? ModelSwitch.Active(presets, m.Model, m.Effort)?.Name : null, ["switching"] = false,
                ["items"] = state == "Busy" ? new JsonArray(new JsonObject { ["kind"] = "Agent", ["label"] = "Explore", ["detail"] = "find callers", ["activity"] = null, ["started"] = now.AddSeconds(-40).ToString("o") }) : new JsonArray(),
            };
            hub.PublishState(new JsonObject
            {
                ["version"] = "demo", ["pcName"] = pcName,
                ["sessions"] = new JsonArray(
                    waiting
                        ? S(sessions[0], "Waiting", "Needs you", true, question, "question", null)
                        : S(sessions[0], "Asked", "Asked you", true, "Want me to commit?", "asked", null),
                    S(sessions[1], "Busy", "Working", false, null, null, "Editing src/api/routes.ts"),
                    S(sessions[2], "Idle", "Idle", false, null, null, null)).Where(o => !closing.TryGetValue(o!["key"]!["pid"]!.GetValue<int>(), out var at) || now - at < TimeSpan.FromSeconds(3))
                    .Select(o => o!.DeepClone()).Aggregate(new JsonArray(), (a, o) => { a.Add(o); return a; }),
                ["usage"] = new JsonArray(new JsonObject
                {
                    ["provider"] = "Claude", ["name"] = "Claude", ["plan"] = "Max 20x", ["live"] = true, ["message"] = null, ["fetchedAt"] = now.ToString("o"),
                    ["limits"] = new JsonArray(
                        new JsonObject { ["label"] = "Session", ["percent"] = 42.0, ["available"] = true, ["warning"] = false, ["critical"] = false, ["resetsAt"] = now.AddHours(2.3).ToString("o"), ["pauseAt"] = null },
                        new JsonObject { ["label"] = "Week", ["percent"] = 73.0, ["available"] = true, ["warning"] = true, ["critical"] = false, ["resetsAt"] = now.AddDays(3.2).ToString("o"), ["pauseAt"] = pauseWeek }),
                }),
                ["limitHits"] = new JsonArray(),
                ["pausedCount"] = paused ? 1 : 0, ["pauseChanging"] = false, ["pauseError"] = null,
                ["settings"] = new JsonObject
                {
                    ["notifications"] = notifications, ["sound"] = sound, ["finishedNotify"] = true, ["finishedSound"] = true, ["planUsage"] = true,
                    ["hideIdle"] = hideIdle, ["collapsed"] = false, ["overlayVisible"] = true, ["claudeFeed"] = true,
                    ["pauseAt"] = new JsonObject(), ["pauseChoices"] = new JsonArray(50, 70, 80, 85, 90, 95, 99, 100),
                },
                ["logins"] = new JsonArray(
                    new JsonObject { ["id"] = "acct-a", ["email"] = "work@example.com", ["org"] = "Example Co", ["plan"] = "max", ["active"] = activeLogin == "acct-a", ["expired"] = false },
                    new JsonObject { ["id"] = "acct-b", ["email"] = "home@example.com", ["plan"] = "pro", ["active"] = activeLogin == "acct-b", ["expired"] = false }),
                ["presets"] = new JsonArray(presets.Select(p => (JsonNode)new JsonObject
                {
                    ["name"] = p.Name, ["commands"] = new JsonArray(p.Commands.Select(c => (JsonNode)c!).ToArray()),
                }).ToArray()),
            });
        }

        JsonObject DialogReply() => DialogScreen.ToJson(DialogScreen.Parse(Screen()), new[]
        {
            new JsonObject { ["kind"] = "image", ["name"] = Path.GetFileName(image), ["ref"] = hub.Media.AddFile(image, "image/png"), ["mime"] = "image/png" },
        });

        hub.Actions = (client, action, args) =>
        {
            Console.WriteLine($"action: {action} {(action == "send" ? "(" + (Json.Str(args, "text")?.Length ?? 0) + " chars)" : args.ToString())}");
            JsonNode? result = null;
            switch (action)
            {
                case "screen":
                    result = DialogReply();
                    break;
                case "keys":
                    foreach (var k in Json.Get(args, "keys").EnumerateArray().Select(k => k.GetString() ?? ""))
                        switch (k)
                        {
                            case "up": highlight = Math.Max(0, highlight - 1); break;
                            case "down": highlight = Math.Min(3, highlight + 1); break;
                            case "backspace": if (highlight == 3 && other.Length > 0) other = other[..^1]; break;
                            case "enter" or "esc": waiting = false; attention++; highlight = 0; other = ""; break;
                            default: if (highlight == 3 && k.Length == 1) other += k; break;
                        }
                    result = DialogReply();
                    break;
                case "choose":
                    if (Json.Str(args, "text") is string typed) { highlight = 3; other = typed; }
                    else highlight = (int)Json.Long(args, "n") - 1;
                    result = DialogReply();
                    waiting = false; attention++; highlight = 0; other = "";
                    break;
                case "send":
                    var s = hub.Session(args);
                    File.AppendAllText(transcript, Line(new { type = "user", timestamp = DateTime.UtcNow.ToString("o"), message = new { content = Json.Str(args, "text") } }) + "\n" +
                        Line(new { type = "assistant", timestamp = DateTime.UtcNow.ToString("o"), message = new { content = new object[] { new { type = "text", text = "Got it (demo reply)." } } } }) + "\n");
                    waiting = true; attention++;
                    break;
                case "projects":
                    result = new JsonObject
                    {
                        ["root"] = @"D:\Projects",
                        ["folders"] = new JsonArray(new[] { "AIAnnounce", "server", "docs", "mobile-app", "design-tokens", "api-gateway" }
                            .Select(n => (JsonNode)new JsonObject { ["name"] = n, ["lastUsed"] = DateTime.UtcNow.ToString("o") }).ToArray()),
                    };
                    break;
                case "findSessions":
                {
                    string q = Json.Str(args, "query") ?? "";
                    var past = new (string Cli, string Product, string Id, string Title, string Prompt, string Project, int Hours, bool Live)[]
                    {
                        ("claude", "Claude", "demo-1", "overlay-polish", "Render the overlay and show me", "AIAnnounce", 0, true),
                        ("claude", "Claude", "1b2c3d4e-0000-4000-8000-000000000001", "Release Helper", "tidy the build scripts", "server", 5, false),
                        ("codex", "Codex", "01a00000-0000-7000-8000-000000000001", "Schema Migration", "write the migration", "server", 30, false),
                        ("agy", "Gemini (agy)", "22222222-bbbb-4bbb-8bbb-000000000001", "Launch Plan", "plan the launch", "docs", 80, false),
                    };
                    var found = new JsonArray();
                    foreach (var e in past.Where(e => q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
                                 (e.Title + " " + e.Project + " " + e.Prompt).Contains(w, StringComparison.OrdinalIgnoreCase))))
                        found.Add(new JsonObject
                        {
                            ["cli"] = e.Cli, ["product"] = e.Product, ["id"] = e.Id, ["title"] = e.Title, ["prompt"] = e.Prompt, ["project"] = e.Project,
                            ["lastActive"] = DateTime.UtcNow.AddHours(-e.Hours).ToString("o"), ["running"] = e.Live,
                            ["key"] = e.Live ? Key(sessions[0]) : null,
                        });
                    result = new JsonObject { ["sessions"] = found };
                    break;
                }
                case "preset":
                {
                    var target = hub.Session(args);
                    var p = presets.FirstOrDefault(x => x.Name == Json.Str(args, "name")) ?? throw new RemoteRefusal("No such preset.");
                    if (target.Pid != 4101 || waiting) throw new RemoteRefusal("It's working. Switch once it's idle, or stop it first.");
                    string want = ModelSwitch.Arg(p, "/model") ?? "";
                    models[target.Pid] = (want.Contains("fable") ? "Fable 5.2" : "Opus 5.5", ModelSwitch.Arg(p, "/effort"));
                    result = new JsonObject { ["result"] = $"Switched to {p.Name}" };
                    break;
                }
                case "close":
                {
                    var gone = hub.Session(args);
                    closing.TryAdd(gone.Pid, DateTime.UtcNow);
                    _ = Task.Delay(3500).ContinueWith(_ => Publish());
                    result = new JsonObject { ["result"] = "Closing" };
                    break;
                }
                case "launch":
                case "resume":
                    result = new JsonObject { ["started"] = true };
                    break;
                case "pauseToggle": paused = !paused; break;
                case "dismiss": waiting = !waiting; attention++; break;
                case "setSetting":
                    bool v = Json.Bool(args, "value");
                    switch (Json.Str(args, "name")) { case "notifications": notifications = v; break; case "sound": sound = v; break; case "hideIdle": hideIdle = v; break; }
                    break;
                case "setPauseAt": pauseWeek = Json.Get(args, "percent") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : null; break;
                case "switchLogin": activeLogin = Json.Str(args, "id") ?? activeLogin; result = new JsonObject { ["restartable"] = 1, ["claudeSessions"] = 2 }; break;
                case "restartClaude": result = new JsonObject { ["restarted"] = 1, ["busy"] = 1 }; break;
                case "devices":
                    var list = new JsonArray();
                    foreach (var d in devices.List) list.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["paired"] = d.Paired.ToString("o"), ["lastSeen"] = d.LastSeen.ToString("o"), ["you"] = d.Id == client.Device.Id });
                    result = list;
                    break;
                case "unpairSelf": devices.Remove(client.Device.Id); hub.Disconnect(client.Device.Id); break;
                case "stop" or "restart" or "stopAll" or "forgetLogin" or "refreshUsage" or "dismissLimit": break;
                default: throw new RemoteRefusal($"Unknown action {action}.");
            }
            Publish();
            return Task.FromResult(result);
        };

        using var server = new RemoteServer(cert, devices, hub);
        server.Start(IPAddress.Loopback, port);
        Publish();
        string code = devices.StartPairing(TimeSpan.FromHours(1));
        var payload = new JsonObject
        {
            ["v"] = 1, ["pc"] = pcName, ["hosts"] = new JsonArray("10.0.2.2", "127.0.0.1"), ["port"] = server.Port, ["pin"] = RemoteCert.Pin(cert), ["code"] = code,
        };
        string link = "aiannounce://pair?d=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(Path.Combine(dir, "link.txt"), link);
        Console.WriteLine($"demo PC on 127.0.0.1:{server.Port}; pairing link in {Path.Combine(dir, "link.txt")}");

        // --chat <out>: the PC's own chat window against this demo, scripted, then done
        int chat = Array.IndexOf(args, "--chat");
        if (chat >= 0 && chat + 1 < args.Length)
        {
            ChatWindowDemo.Run(hub, Path.GetFullPath(args[chat + 1]));
            server.Dispose();
            return 0;
        }

        // every 45 s something new needs you, and something finishes
        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };
        while (!stop.Task.IsCompleted)
        {
            await Task.WhenAny(stop.Task, Task.Delay(TimeSpan.FromSeconds(45)));
            if (File.Exists(Path.Combine(dir, "stop"))) break;
            hub.PublishEvent(new JsonObject { ["id"] = RemoteDevices.Random(6), ["kind"] = "finished", ["title"] = "api-refactor finished", ["text"] = "Claude Code is done in server", ["at"] = DateTime.UtcNow.ToString("o"), ["session"] = Key(sessions[1]) });
            waiting = true; attention++;
            Publish();
        }
        server.Dispose();
        return 0;
    }

    static string Line(object o) => JsonSerializer.Serialize(o);
}
