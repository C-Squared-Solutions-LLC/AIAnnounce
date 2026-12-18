using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AIAnnounce.Remote;

namespace AIAnnounce;

// Phone access: the overlay's state and controls, served to paired phones by Remote.RemoteServer.
sealed partial class OverlayForm
{
    string? claudeDirectory;
    RemoteHub? remoteHub;
    RemoteServer? remoteServer;
    RemoteDevices? remoteDevices;
    LoginVault? loginVault;
    IReadOnlyList<LoginVault.Login> savedLogins = Array.Empty<LoginVault.Login>();
    DateTime machineSentAt;
    string? remoteProblem;

    static string RemoteDir => Path.Combine(Settings.Dir, "remote");

    void InitRemote(string claudeDir)
    {
        claudeDirectory = claudeDir;
        remoteDevices = new RemoteDevices(Path.Combine(RemoteDir, "devices.json"));
        remoteDevices.Changed += () => Post(PublishRemote);
        loginVault = new LoginVault(claudeDir, Path.Combine(RemoteDir, "logins"));
        // The hub serves the chat window as well as phones, so it lives whether or not phone access is on.
        remoteHub = new RemoteHub
        {
            FindSession = key => monitor?.Latest.Sessions.FirstOrDefault(key.Matches),
            Actions = RemoteAction,
        };
        remoteHub.ClientsChanged += () => Post(() => { PublishRemote(); Invalidate(); });
    }

    void StartRemote()
    {
        if (remoteServer != null || remoteDevices == null || remoteHub == null) return;
        try
        {
            var cert = RemoteCert.LoadOrCreate(RemoteDir);
            remoteServer = new RemoteServer(cert, remoteDevices, remoteHub);
            if (settings.RemotePort == RemoteServer.OldDefaultPort)
            {
                settings.RemotePort = RemoteServer.DefaultPort;
                settings.Save();
            }
            remoteServer.AllowInternet = settings.RemoteInternet;
            remoteServer.Start(IPAddress.Any, settings.RemotePort is > 0 and < 65536 ? settings.RemotePort : RemoteServer.DefaultPort);
            remoteProblem = null;
            _ = Task.Run(CaptureLogins);
            PublishRemote();
        }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            remoteProblem = ex.Message;
            Log.Write("remote: could not start: " + ex.Message);
            remoteServer?.Dispose();
            remoteServer = null;
            tray?.ShowBalloonTip(8000, "Phone access couldn't start", ex.Message, ToolTipIcon.None);
        }
    }

    void StopRemote()
    {
        remoteServer?.Dispose();
        remoteServer = null;
    }

    void SetRemoteAccess(bool on)
    {
        settings.RemoteAccess = on;
        settings.Save();
        if (on) StartRemote();
        else StopRemote();
    }

    async Task CaptureLogins()
    {
        if (loginVault == null) return;
        try
        {
            loginVault.Capture();
            var list = loginVault.List();
            Post(() => { savedLogins = list; PublishRemote(); });
        }
        catch (Exception ex) { Log.Write("logins: " + ex.GetType().Name + " " + ex.Message); }
        await Task.CompletedTask;
    }

    // Every second from Housekeeping.
    void RemoteTick()
    {
        if (remoteHub == null || remoteServer == null) return;  // logins and machine stats are for phones
        if (ticks % 30 == 0) _ = Task.Run(CaptureLogins);
        if (remoteHub.Count > 0 && DateTime.UtcNow - machineSentAt >= TimeSpan.FromSeconds(5))
        {
            machineSentAt = DateTime.UtcNow;
            remoteHub.PublishMachine(MachineJson());
        }
    }

    JsonObject MachineJson()
    {
        var m = new JsonObject();
        if (snapshot.System is { } sys)
        {
            m["cpu"] = sys.Cpu;
            m["memUsed"] = sys.MemoryUsed;
            m["memTotal"] = sys.MemoryTotal;
        }
        var gpus = new JsonArray();
        foreach (var g in snapshot.Gpus)
            gpus.Add(new JsonObject { ["name"] = g.Name, ["used"] = g.Used, ["total"] = g.Total, ["util"] = g.Utilization });
        m["gpus"] = gpus;
        return m;
    }

    void PublishRemote()
    {
        // nobody listening: skip building it; a client that joins gets a fresh one via ClientsChanged
        if (remoteHub is not { HasClients: true }) return;
        try { remoteHub.PublishState(RemoteState()); }
        catch (Exception ex) { Log.Write("remote state: " + ex.GetType().Name + " " + ex.Message); }
    }

    static JsonObject KeyJson(SessionView s) => new() { ["pid"] = s.Pid, ["procStart"] = s.ProcStart, ["id"] = s.SessionId };

    JsonObject RemoteState()
    {
        var presets = settings.Presets();
        var sessions = new JsonArray();
        foreach (var s in snapshot.Sessions)
        {
            var items = new JsonArray();
            foreach (var i in s.Items)
                items.Add(new JsonObject
                {
                    ["kind"] = i.Kind.ToString(), ["label"] = i.Label, ["detail"] = i.Detail, ["activity"] = i.Activity,
                    ["started"] = i.Started == default ? null : i.Started.ToString("o"),
                });
            bool paused = IsPaused(s);
            sessions.Add(new JsonObject
            {
                ["key"] = KeyJson(s),
                ["source"] = s.Source.ToString(),
                ["product"] = s.Product,
                ["title"] = s.Title,
                ["project"] = s.Project,
                ["cwd"] = s.Cwd,
                ["state"] = s.State.ToString(),
                ["statusText"] = s.StatusText,
                ["since"] = s.Since == default ? null : s.Since.ToString("o"),
                ["attention"] = s.Attention,
                ["attentionKind"] = s.AttentionKind,
                ["attentionKey"] = s.AttentionKey,
                ["activity"] = s.Activity,
                ["alert"] = IsAlert(s),
                ["paused"] = paused,
                ["pauseLabel"] = paused ? PauseLabel(s) : null,
                ["pauseError"] = pause?.Find(s)?.Error,
                ["takesPrompt"] = s.TakesPrompt,
                ["takesQueued"] = s.TakesQueued,
                ["cpu"] = s.Usage?.CpuPercent is double cpu ? Math.Round(cpu, 1) : null,
                ["memory"] = s.Usage?.MemoryBytes,
                ["processes"] = s.Usage?.Processes,
                ["closing"] = closing.Contains(s.Pid),
                ["backgroundOnly"] = s.BackgroundOnly,
                ["canRestart"] = s.CanRestart && !paused && !restarting.Contains(s.Pid),
                ["restarting"] = restarting.Contains(s.Pid),
                ["version"] = s.Version,
                ["latestVersion"] = s.LatestVersion,
                ["hasChat"] = s.TranscriptPath != null,
                ["model"] = s.Model,
                ["effort"] = s.Effort,
                ["preset"] = s.Source == Cli.Claude ? ModelSwitch.Active(presets, s.Model, s.Effort)?.Name : null,
                ["switching"] = switching.Contains(s.Pid),
                ["items"] = items,
            });
        }
        var usageArray = new JsonArray();
        foreach (var u in usage)
        {
            var limitsArray = new JsonArray();
            foreach (var l in u.Limits)
                limitsArray.Add(new JsonObject
                {
                    ["label"] = l.Label, ["percent"] = l.Percent, ["available"] = l.Available, ["warning"] = l.Warning, ["critical"] = l.Critical,
                    ["resetsAt"] = l.ResetsAt?.ToString("o"), ["pauseAt"] = LimitGuard.Threshold(settings.PauseAt, u.Provider, l.Label),
                });
            usageArray.Add(new JsonObject
            {
                ["provider"] = u.Provider.ToString(), ["name"] = u.DisplayName, ["plan"] = u.Plan, ["live"] = u.Live,
                ["message"] = u.Message, ["fetchedAt"] = u.FetchedAt.ToString("o"), ["limits"] = limitsArray,
            });
        }
        var hits = new JsonArray();
        foreach (var t in limitHits)
            hits.Add(new JsonObject { ["provider"] = t.Provider.ToString(), ["name"] = t.ProviderName, ["label"] = t.Label, ["percent"] = t.Percent, ["threshold"] = t.Threshold });
        var pauseAt = new JsonObject();
        foreach (var (k, v) in settings.PauseAt) pauseAt[k] = v;
        var logins = new JsonArray();
        foreach (var l in savedLogins)
            logins.Add(new JsonObject
            {
                ["id"] = l.Id, ["email"] = l.Email, ["name"] = l.Name, ["org"] = l.Org, ["plan"] = l.Plan,
                ["savedAt"] = l.SavedAt.ToString("o"), ["active"] = l.Active, ["expired"] = l.Expired,
            });
        return new JsonObject
        {
            ["version"] = AppVersion.Current,
            ["pcName"] = Environment.MachineName,
            ["sessions"] = sessions,
            ["usage"] = usageArray,
            ["limitHits"] = hits,
            ["pausedCount"] = PausedCount,
            ["pauseChanging"] = pause?.Changing == true,
            ["pauseError"] = pause?.Error,
            ["settings"] = new JsonObject
            {
                ["notifications"] = settings.Notifications,
                ["sound"] = settings.Sound,
                ["finishedNotify"] = settings.FinishedNotify,
                ["finishedSound"] = settings.FinishedSound,
                ["planUsage"] = settings.PlanUsage,
                ["hideIdle"] = settings.HideIdle,
                ["collapsed"] = settings.Collapsed,
                ["overlayVisible"] = !settings.Hidden,
                ["claudeFeed"] = claudeFeed?.Connected == true,
                ["pauseAt"] = pauseAt,
                ["pauseChoices"] = new JsonArray(LimitGuard.Choices.Select(c => (JsonNode)c).ToArray()),
            },
            ["logins"] = logins,
            // names and what each types; the phone sends a name back, never the commands
            ["presets"] = new JsonArray(presets.Select(p => (JsonNode)new JsonObject
            {
                ["name"] = p.Name, ["commands"] = new JsonArray(p.Commands.Select(c => (JsonNode)c!).ToArray()),
            }).ToArray()),
        };
    }

    void RemoteEvent(string kind, SessionView? s, string title, string? text, JsonObject? extra = null)
    {
        if (remoteHub == null) return;
        var e = new JsonObject
        {
            ["id"] = RemoteDevices.Random(9), ["kind"] = kind, ["title"] = title, ["text"] = text, ["at"] = DateTime.UtcNow.ToString("o"),
        };
        if (s != null) e["session"] = KeyJson(s);
        if (extra != null) foreach (var (k, v) in extra) e[k] = v?.DeepClone();
        remoteHub.PublishEvent(e);
    }

    // ---- requests from the phone ----------------------------------------------------------------

    Task<JsonNode?> RemoteAction(HubClient client, string action, JsonElement args)
    {
        var done = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { done.TrySetResult(await DoRemote(client, action, args)); }
            catch (Exception ex) { done.TrySetException(ex); }
            PublishRemote();
        });
        return done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    static readonly Dictionary<string, ConsoleInput.Stroke> AnswerKeys = new()
    {
        ["enter"] = ConsoleInput.Enter, ["esc"] = ConsoleInput.Escape,
        ["up"] = ConsoleInput.Up, ["down"] = ConsoleInput.Down, ["left"] = ConsoleInput.Left, ["right"] = ConsoleInput.Right,
        ["tab"] = ConsoleInput.Tab, ["shifttab"] = ConsoleInput.ShiftTab,
        ["space"] = ConsoleInput.Space, ["backspace"] = ConsoleInput.Backspace,
    };

    // What the session's terminal shows in its dialog area right now, or null when it can't be read.
    static DialogScreen.Dialog? ReadDialog(SessionView s) =>
        Processes.IsAlive(s.Pid, s.ProcStart) && ConsoleInput.ReadScreen(s.Pid) is string screen ? DialogScreen.Parse(screen) : null;

    JsonObject DialogReply(SessionView s, DialogScreen.Dialog d)
    {
        var media = new List<JsonObject>();
        if (remoteHub is { } hub)
            foreach (string path in ChatReader.MediaPaths(d.Text + "\n" + s.Attention, s.Cwd).Take(8))
            {
                var type = MediaStore.TypeOf(path)!.Value;
                media.Add(new JsonObject { ["kind"] = type.Kind, ["name"] = Path.GetFileName(path), ["ref"] = hub.Media.AddFile(path, type.Mime), ["mime"] = type.Mime });
            }
        return DialogScreen.ToJson(d, media);
    }

    // Picks an option the way you would: move the highlight there, check it landed, then press Enter.
    // An answer of your own goes into the last option, which is the free-text one in Claude's questions.
    JsonObject Choose(SessionView s, int number, string? text)
    {
        Func<SessionView?> live = () => monitor?.Latest.Sessions.FirstOrDefault(x => SessionPause.Same(x, s));
        var d = ReadDialog(s) ?? throw new RemoteRefusal("Couldn't read that terminal.");
        if (d.Options.Count == 0) throw new RemoteRefusal("There's no list of choices on screen. Use the keys instead.");
        var target = text != null ? d.Options[^1]
            : d.Options.FirstOrDefault(o => o.Number == number) ?? throw new RemoteRefusal($"Option {number} isn't on screen anymore.");
        var current = d.Selected ?? throw new RemoteRefusal("Can't tell which option is highlighted. Use the keys instead.");
        int steps = d.Options.ToList().IndexOf(target) - d.Options.ToList().IndexOf(current);
        var move = new List<ConsoleInput.Stroke>();
        for (int i = 0; i < Math.Abs(steps); i++) { move.Add(steps > 0 ? ConsoleInput.Down : ConsoleInput.Up); move.Add(ConsoleInput.Pause(60)); }
        if (move.Count > 0 && !ConsoleInput.SendKeys(s, live, move)) throw new RemoteRefusal("Couldn't reach that terminal.");
        Thread.Sleep(200);
        var landed = ReadDialog(s);
        if (landed?.Selected?.Number != target.Number) throw new RemoteRefusal("The highlight didn't land on that option, so nothing was submitted.");
        var submit = new List<ConsoleInput.Stroke>();
        if (text != null)
        {
            // clear whatever is already in the field (or its placeholder; backspace on an empty field does nothing)
            for (int i = 0; i < Math.Min(landed.Selected!.Label.Length, 400); i++) submit.Add(ConsoleInput.Backspace);
            submit.AddRange(ConsoleInput.Text(text));
            submit.Add(ConsoleInput.Pause(80));
        }
        submit.Add(ConsoleInput.Enter);
        if (!ConsoleInput.SendKeys(s, live, submit)) throw new RemoteRefusal("Couldn't reach that terminal.");
        Thread.Sleep(400);
        return DialogReply(s, ReadDialog(s) ?? landed);
    }

    async Task<JsonNode?> DoRemote(HubClient client, string action, JsonElement args)
    {
        var hub = remoteHub ?? throw new RemoteRefusal("Phone access is off.");
        string who = client.Device.Name;
        switch (action)
        {
            case "pauseToggle":
                Log.Write($"remote ({who}): {(PausedCount > 0 ? "play" : "pause all")}");
                TogglePause();
                return null;
            case "stopAll":
            {
                var working = snapshot.Sessions.Where(s => s.IsWorking).ToList();
                if (working.Count == 0) throw new RemoteRefusal("Nothing is working.");
                Log.Write($"remote ({who}): emergency stop");
                StopNow(working);
                return null;
            }
            case "stop":
            {
                var s = hub.Session(args);
                if (!s.IsWorking) throw new RemoteRefusal("That session isn't working.");
                Log.Write($"remote ({who}): stop {s.Title}");
                StopNow(new[] { s });
                return null;
            }
            case "restart":
            {
                var s = hub.Session(args);
                if (IsPaused(s)) throw new RemoteRefusal("Press Play first; this session is paused.");
                if (!s.CanRestart) throw new RemoteRefusal("Restart needs an idle Claude session started from a shell.");
                Log.Write($"remote ({who}): restart {s.Title}");
                RestartSession(s);
                return null;
            }
            case "restartStale":
                RestartAll(snapshot.Sessions.Where(ShowRestart).ToList());
                return null;
            case "restartClaude":
            {
                var idle = snapshot.Sessions.Where(s => s.Source == Cli.Claude && s.CanRestart && !IsPaused(s) && !restarting.Contains(s.Pid)).ToList();
                Log.Write($"remote ({who}): restart {idle.Count} idle Claude sessions");
                RestartAll(idle);
                return new JsonObject { ["restarted"] = idle.Count, ["busy"] = snapshot.Sessions.Count(s => s.Source == Cli.Claude) - idle.Count };
            }
            case "dismiss":
            {
                var s = hub.Session(args);
                dismissed.Add(s.AttentionKey);
                Apply(snapshot);
                return null;
            }
            case "dismissLimit":
                DismissLimitHit();
                return null;
            case "send":
            {
                var s = hub.Session(args);
                string text = Json.Str(args, "text") ?? "";
                text = new string(text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Where(c => !char.IsControl(c)).ToArray()).Trim();
                if (text.Length == 0) throw new RemoteRefusal("Nothing to send.");
                if (text.Length > 8000) throw new RemoteRefusal("That's too long to type into a terminal (8,000 characters max).");
                if (!s.TakesPrompt && !s.TakesQueued) throw new RemoteRefusal(s.State == SessionState.Waiting
                    ? "It's waiting on a prompt in the terminal. Answer that first."
                    : "This session is working. Wait for it to finish, or stop it first.");
                SessionView? Live() => monitor?.Latest.Sessions.FirstOrDefault(x => SessionPause.Same(x, s));
                // The state can flip between the check and the typing: if one way is refused, try the other once.
                bool queued = !s.TakesPrompt;
                bool ok = await Task.Run(() => ConsoleInput.SendSession(s, Live, queued ? SessionPause.Queued(text) : SessionPause.Prompt(s.Source, text)));
                if (!ok && Live() is SessionView now && (now.TakesPrompt || now.TakesQueued) && now.TakesQueued != queued)
                {
                    queued = now.TakesQueued;
                    ok = await Task.Run(() => ConsoleInput.SendSession(s, Live, queued ? SessionPause.Queued(text) : SessionPause.Prompt(s.Source, text)));
                }
                if (!ok) throw new RemoteRefusal("Couldn't reach that terminal.");
                Log.Write($"remote ({who}): {(queued ? "queued" : "typed")} {text.Length} characters {(queued ? "for" : "into")} {s.Title}");
                return new JsonObject { ["queued"] = queued };
            }
            case "close":
            {
                // answered at once: the close takes up to 20 s, and the session's "closing" flag, then
                // its leaving the list, tell the phone how it went
                var s = hub.Session(args);
                if (closing.Contains(s.Pid)) return new JsonObject { ["result"] = "It's already closing." };
                _ = CloseSession(s, $"remote ({who})");
                return new JsonObject { ["result"] = "Closing" };
            }
            case "preset":
            {
                var s = hub.Session(args);
                string name = Json.Str(args, "name") ?? "";
                var preset = settings.Presets().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new RemoteRefusal($"There's no preset called {name} on the PC anymore.");
                await SwitchModel(s, preset, $"remote ({who})");
                return new JsonObject { ["result"] = $"Switched to {preset.Name}" };
            }
            case "projects": return await RemoteProjects();
            case "findSessions": return await RemoteFind(args);
            case "launch": return await RemoteLaunch(args, who);
            case "resume": return await RemoteResume(args, who);
            case "screen":
            {
                var s = hub.Session(args);
                return await Task.Run(() => DialogReply(s, ReadDialog(s) ?? throw new RemoteRefusal("Couldn't read that terminal.")));
            }
            case "choose":
            {
                var s = hub.Session(args);
                int number = (int)Json.Long(args, "n");
                string? text = Json.Str(args, "text");
                if (text != null)
                {
                    text = new string(text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Where(c => !char.IsControl(c)).ToArray()).Trim();
                    if (text.Length == 0) throw new RemoteRefusal("Nothing to send.");
                    if (text.Length > 2000) throw new RemoteRefusal("That answer is too long (2,000 characters max).");
                    if (s.AttentionKind != "question") throw new RemoteRefusal("This prompt doesn't take a typed answer.");
                }
                if (s.State != SessionState.Waiting) throw new RemoteRefusal("It isn't waiting on a prompt anymore.");
                Log.Write(text != null ? $"remote ({who}): typed a {text.Length}-character answer into {s.Title}" : $"remote ({who}): chose option {number} in {s.Title}");
                return await Task.Run(() => Choose(s, number, text));
            }
            case "keys":
            {
                var s = hub.Session(args);
                var strokes = new List<ConsoleInput.Stroke>();
                var keys = Json.Get(args, "keys");
                if (keys.ValueKind != JsonValueKind.Array || keys.GetArrayLength() is 0 or > 12) throw new RemoteRefusal("No keys to press.");
                foreach (var k in keys.EnumerateArray())
                {
                    string name = k.GetString() ?? "";
                    if (name.Length == 1 && (char.IsDigit(name[0]) || name is "y" or "n")) strokes.AddRange(ConsoleInput.Text(name));
                    else if (AnswerKeys.TryGetValue(name, out var stroke)) strokes.Add(stroke);
                    else throw new RemoteRefusal($"The key {name} isn't allowed from the phone.");
                    strokes.Add(ConsoleInput.Pause(120));
                }
                Log.Write($"remote ({who}): keys {string.Join(" ", keys.EnumerateArray().Select(k => k.GetString()))} into {s.Title}");
                return await Task.Run(() =>
                {
                    if (!ConsoleInput.SendKeys(s, () => monitor?.Latest.Sessions.FirstOrDefault(x => SessionPause.Same(x, s)), strokes))
                        throw new RemoteRefusal("Couldn't reach that terminal.");
                    // the reply carries what the terminal shows now, so the phone can see the key land
                    Thread.Sleep(250);
                    return ReadDialog(s) is { } after ? DialogReply(s, after) : null;
                });
            }
            case "setSetting":
            {
                string name = Json.Str(args, "name") ?? "";
                bool value = Json.Bool(args, "value");
                switch (name)
                {
                    case "notifications": settings.Notifications = value; break;
                    case "sound": settings.Sound = value; break;
                    case "finishedNotify": settings.FinishedNotify = value; break;
                    case "finishedSound": settings.FinishedSound = value; break;
                    case "hideIdle": settings.HideIdle = value; break;
                    case "collapsed": settings.Collapsed = value; break;
                    case "overlayVisible": SetOverlayVisible(value); return null;
                    case "planUsage": SetPlanUsage(value); break;
                    case "claudeFeed": SetClaudeFeed(value); break;
                    default: throw new RemoteRefusal($"Unknown setting {name}.");
                }
                Log.Write($"remote ({who}): {name} -> {value}");
                settings.Save();
                LayoutRows();
                Invalidate();
                return null;
            }
            case "setPauseAt":
            {
                if (!Enum.TryParse(Json.Str(args, "provider"), out Cli provider)) throw new RemoteRefusal("Unknown provider.");
                string label = Json.Str(args, "label") ?? throw new RemoteRefusal("Which limit?");
                int? percent = Json.Get(args, "percent") is { ValueKind: JsonValueKind.Number } p ? p.GetInt32() : null;
                if (percent is int v && !LimitGuard.Choices.Contains(v)) throw new RemoteRefusal("Pick one of the offered percentages.");
                SetPauseAt(provider, label, percent);
                settings.Save();
                return null;
            }
            case "refreshUsage":
                if (usageMonitor == null || !settings.PlanUsage) throw new RemoteRefusal("Plan usage is off on the PC.");
                _ = usageMonitor.RefreshAsync();
                return null;
            case "switchLogin":
            {
                string id = Json.Str(args, "id") ?? throw new RemoteRefusal("Which login?");
                if (loginVault == null) throw new RemoteRefusal("Login switching isn't available.");
                string? problem = await Task.Run(() => loginVault.Switch(id));
                if (problem != null) throw new RemoteRefusal(problem);
                Log.Write($"remote ({who}): switched Claude login");
                await CaptureLogins();
                // you've just switched accounts: fetch the new numbers so a red limit state can clear
                if (usageMonitor != null && settings.PlanUsage) _ = usageMonitor.RefreshAsync(true);
                int restartable = snapshot.Sessions.Count(s => s.Source == Cli.Claude && s.CanRestart && !IsPaused(s));
                return new JsonObject { ["restartable"] = restartable, ["claudeSessions"] = snapshot.Sessions.Count(s => s.Source == Cli.Claude) };
            }
            case "forgetLogin":
            {
                string id = Json.Str(args, "id") ?? throw new RemoteRefusal("Which login?");
                if (loginVault == null || !loginVault.Forget(id)) throw new RemoteRefusal("Can't forget the login in use.");
                await CaptureLogins();
                return null;
            }
            case "devices":
            {
                var list = new JsonArray();
                foreach (var d in remoteDevices?.List ?? Array.Empty<RemoteDevices.Device>())
                    list.Add(new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["paired"] = d.Paired.ToString("o"), ["lastSeen"] = d.LastSeen.ToString("o"), ["you"] = d.Id == client.Device.Id });
                return list;
            }
            case "unpairSelf":
                remoteDevices?.Remove(client.Device.Id);
                hub.Disconnect(client.Device.Id);
                return null;
        }
        throw new RemoteRefusal($"Unknown action {action}.");
    }

    // ---- menu -----------------------------------------------------------------------------------

    ToolStripMenuItem RemoteMenu()
    {
        bool on = remoteServer != null;
        int connected = remoteHub?.Count ?? 0;
        var menu = new ToolStripMenuItem("Phone access" + (connected > 0 ? $" ({connected} connected)" : "")) { Checked = on };
        menu.DropDownItems.Add(new ToolStripMenuItem("Allow phone access", null, (_, _) => SetRemoteAccess(!settings.RemoteAccess))
        {
            Checked = settings.RemoteAccess,
            ToolTipText = "Paired phones can see sessions and chats, answer prompts and run the overlay's controls, over TLS.",
        });
        menu.DropDownItems.Add(new ToolStripMenuItem("Pair a phone...", null, (_, _) => ShowPairing()) { Enabled = on });
        menu.DropDownItems.Add(new ToolStripMenuItem("Internet access (port forwarding)...", null, (_, _) => ShowInternetAccess())
        {
            Checked = settings.RemoteInternet,
            ToolTipText = "Off: only your local network and Tailscale can connect. On: paired phones can also connect through a port your router forwards.",
        });
        var devices = remoteDevices?.List ?? Array.Empty<RemoteDevices.Device>();
        if (devices.Count > 0)
        {
            var paired = new ToolStripMenuItem("Paired phones");
            foreach (var d in devices)
            {
                var device = d;
                var item = new ToolStripMenuItem($"{d.Name} · last seen {d.LastSeen.ToLocalTime():g}");
                item.DropDownItems.Add("Remove", null, (_, _) =>
                {
                    remoteDevices?.Remove(device.Id);
                    remoteHub?.Disconnect(device.Id);
                    Log.Write($"remote: removed {device.Name}");
                });
                paired.DropDownItems.Add(item);
            }
            menu.DropDownItems.Add(paired);
        }
        if (remoteProblem != null) menu.DropDownItems.Add(new ToolStripMenuItem("Couldn't start: " + ToolText.Clip(remoteProblem, 60)) { Enabled = false });
        if (on && savedLogins.Count > 0)
        {
            menu.DropDownItems.Add(new ToolStripSeparator());
            var logins = new ToolStripMenuItem("Claude login");
            foreach (var l in savedLogins)
            {
                var login = l;
                logins.DropDownItems.Add(new ToolStripMenuItem((l.Email ?? l.Name ?? l.Id) + (l.Org != null ? $" · {l.Org}" : "") + (l.Expired ? " (sign in again)" : ""), null, (_, _) =>
                {
                    string? problem = loginVault?.Switch(login.Id);
                    tray?.ShowBalloonTip(6000, problem == null ? "Claude login switched" : "Claude login not switched",
                        problem ?? "Restart idle Claude sessions so they pick it up.", ToolTipIcon.None);
                    _ = Task.Run(CaptureLogins);
                    if (problem == null && usageMonitor != null && settings.PlanUsage) _ = usageMonitor.RefreshAsync(true);
                }) { Checked = l.Active });
            }
            menu.DropDownItems.Add(logins);
        }
        return menu;
    }

    void ShowPairing()
    {
        if (remoteServer == null || remoteDevices == null) return;
        var cert = RemoteCert.LoadOrCreate(RemoteDir);
        string code = remoteDevices.StartPairing(TimeSpan.FromMinutes(10));
        var payload = new JsonObject
        {
            ["v"] = 1,
            ["pc"] = Environment.MachineName,
            ["hosts"] = new JsonArray(PairingHosts(settings.RemoteInternet ? settings.RemotePublicHost : null).Select(h => (JsonNode)h).ToArray()),
            ["port"] = remoteServer.Port,
            ["pin"] = RemoteCert.Pin(cert),
            ["code"] = code,
        };
        string link = "aiannounce://pair?d=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload.ToJsonString()))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var form = new PairForm(link, remoteDevices, payload["hosts"]!.AsArray().Select(h => h!.GetValue<string>()).ToList(), remoteServer.Port,
            settings.RemoteInternet ? settings.RemotePublicHost : null);
        form.ShowDialog(this);
        remoteDevices.StopPairing();
    }

    void ShowInternetAccess()
    {
        using var form = new InternetForm(settings.RemoteInternet, settings.RemotePublicHost, remoteServer?.Port ?? settings.RemotePort,
            PairingHosts(null).Where(h => !h.StartsWith("100.", StringComparison.Ordinal)).ToList());
        if (form.ShowDialog(this) != DialogResult.OK) return;
        settings.RemoteInternet = form.Allow;
        settings.RemotePublicHost = form.PublicHost;
        bool moved = form.Port != settings.RemotePort;
        settings.RemotePort = form.Port;
        settings.Save();
        if (remoteServer != null) remoteServer.AllowInternet = form.Allow;
        Log.Write($"remote: internet access {(form.Allow ? "on" : "off")}, port {form.Port}");
        if (moved && settings.RemoteAccess)
        {
            // phones paired on the old port keep trying it; the pairing code carries the new one
            StopRemote();
            StartRemote();
            if (remoteServer != null)
                tray?.ShowBalloonTip(8000, $"Phone access moved to port {form.Port}", "Pair your phone again: Phone access → Pair a phone.", ToolTipIcon.None);
        }
    }

    // A DNS name or IPv4 address, nothing that could carry a path, port or credentials.
    internal static bool ValidHost(string? h) =>
        !string.IsNullOrEmpty(h) && h.Length <= 253 && h.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') && !h.StartsWith('-') && !h.StartsWith('.');

    // Where the phone can reach this PC: Tailscale first (works from anywhere), then the local network,
    // then the public address your router forwards, if you set one.
    internal static List<string> PairingHosts(string? publicHost)
    {
        var tailscale = new List<string>();
        var lan = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork || IsVirtual(nic)) continue;
                byte[] b = a.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue;
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) tailscale.Add(a.Address.ToString());
                else lan.Add(a.Address.ToString());
            }
        }
        var hosts = tailscale.Concat(lan).Distinct().Take(6).ToList();
        if (ValidHost(publicHost)) hosts.Add(publicHost!);
        return hosts;
    }

    // Hyper-V, WSL, Docker and VM adapters: a phone can never reach them, and trying costs it seconds each.
    static bool IsVirtual(NetworkInterface nic)
    {
        string d = nic.Description + " " + nic.Name;
        return d.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) || d.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
            || d.Contains("WSL", StringComparison.OrdinalIgnoreCase) || d.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
            || d.Contains("VMware", StringComparison.OrdinalIgnoreCase) || d.Contains("Docker", StringComparison.OrdinalIgnoreCase);
    }
}
