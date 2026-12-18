using System.Text.Json;
using AIAnnounce;

static class Tests
{
    static int checks;
    static void Check(bool ok, string message)
    {
        checks++;
        if (!ok) throw new Exception(message);
    }
    static UsageInfo? Codex(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return CodexUsage.Parse(doc.RootElement, DateTime.UtcNow, false);
    }
    static IReadOnlyList<UsageInfo> Agy(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return AgyUsage.Parse(doc.RootElement, DateTime.UtcNow);
    }
    static SessionView Session(int pid, Cli provider, SessionState state, long start = 123, string? id = null, bool agent = false) => new()
    {
        Pid = pid, Source = provider, State = state, ProcStart = start, SessionId = id ?? $"s{pid}",
        Title = $"Test {pid}", Cwd = "C:\\test", Project = "test", Since = DateTime.UtcNow,
        Items = agent ? new() { new ItemView { Kind = ItemKind.Agent, Label = "agent" } } : new(),
    };

    static void SessionsWindowShot(string png)
    {
        var cat = new SessionCatalog(UserPaths.Home, Settings.Dir);
        using var form = new SessionsForm(() => Launcher.Root(null, cat.Cached), _ => { }, () => Launcher.Folders(Launcher.Root(null, cat.Cached), cat.Cached),
            q => cat.Search(q), _ => null, (_, _, _) => { }, _ => { }, _ => { });
        form.Show();
        var shot = new System.Windows.Forms.Timer { Interval = 1500 };
        shot.Tick += (_, _) =>
        {
            shot.Stop();
            using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
            bmp.Save(png);
            form.Close();
        };
        form.Shown += (_, _) => shot.Start();
        form.FormClosed += (_, _) => System.Windows.Forms.Application.ExitThread();
        System.Windows.Forms.Application.Run();
    }

    [STAThread]
    static async Task<int> Main(string[] args)
    {
        // Overlays built here save settings and write the log: keep both out of the real %LOCALAPPDATA%\AIAnnounce.
        // Child processes started by the checks inherit it.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AIANNOUNCE_DATA_DIR")))
            Environment.SetEnvironmentVariable("AIANNOUNCE_DATA_DIR", Path.Combine(Path.GetTempPath(), "AIAnnounce-tests-" + Environment.ProcessId));
        if (args.Length >= 1 && args[0] == "--remote-demo") return await RemoteDemo.Run(args.Skip(1).ToArray());
        // --dialog-file <screen.txt>: how a saved terminal screen parses as a dialog, for checking the phone's view
        if (args.Length == 2 && args[0] == "--dialog-file")
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var d = AIAnnounce.Remote.DialogScreen.Parse(File.ReadAllText(args[1]));
            Console.WriteLine(AIAnnounce.Remote.DialogScreen.ToJson(d, Array.Empty<System.Text.Json.Nodes.JsonObject>())
                .ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }
        // --catalog [words]: scan this machine's session logs and show what a search finds
        if (args.Length >= 1 && args[0] == "--catalog")
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var cat = new SessionCatalog(UserPaths.Home, Settings.Dir);
            cat.Refresh(force: true);
            Console.WriteLine($"scanned in {watch.ElapsedMilliseconds} ms: " + string.Join(", ", cat.Cached.GroupBy(e => e.Cli).Select(g => $"{g.Key} {g.Count()}")));
            watch.Restart();
            cat.Refresh(force: true);
            Console.WriteLine($"rescan in {watch.ElapsedMilliseconds} ms; projects root {Launcher.Root(null, cat.Cached)}");
            foreach (var e in cat.Search(string.Join(' ', args.Skip(1)), 25))
                Console.WriteLine($"{e.LastActive.ToLocalTime():MM-dd HH:mm}  {e.Cli,-6} {e.Project,-22} {e.Title}");
            return 0;
        }
        // --sessions-window <png> [words]: the Sessions window over this machine's catalog, saved as a picture
        if (args.Length >= 2 && args[0] == "--sessions-window")
        {
            var ui = new Thread(() => SessionsWindowShot(args[1]));
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            return 0;
        }
        // --stale-console <out.txt>: attach to another console and leave it, as the overlay does, then try
        // starting a program both ways (results go to a file: this process has no console by then)
        if (args.Length == 2 && args[0] == "--stale-console")
        {
            var host = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/k") { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden })!;
            Thread.Sleep(1000);
            var lines = new List<string>();
            Native.FreeConsole();
            lines.Add("attach " + Native.AttachConsole((uint)host.Id));
            Native.FreeConsole();
            foreach (bool shell in new[] { false, true })
                try
                {
                    using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                        { UseShellExecute = shell, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden, CreateNoWindow = !shell })!;
                    p.WaitForExit();
                    lines.Add($"UseShellExecute={shell}: started");
                }
                catch (Exception ex) { lines.Add($"UseShellExecute={shell}: {ex.GetType().Name}: {ex.Message}"); }
            // the launcher's own way: a Windows Terminal tab through the shell, running a script that only
            // records where it opened and exits
            string marker = args[1] + ".tab", folder = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
            string script = $"(Get-Location).Path | Set-Content -LiteralPath '{marker}'\nexit";
            string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wt.exe", Launcher.WtArguments(folder, "AI Announce launch test", "pwsh.exe", encoded))
                    { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();
                for (int i = 0; i < 30 && !File.Exists(marker); i++) Thread.Sleep(500);
                lines.Add(File.Exists(marker) ? "terminal tab opened in " + File.ReadAllText(marker).Trim() : "terminal tab: no marker");
            }
            catch (Exception ex) { lines.Add($"terminal tab: {ex.GetType().Name}: {ex.Message}"); }
            host.Kill();
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        // --close-test <cwd> <out.txt>: start a Claude session there with the launcher, wait for it to
        // settle, then close it the way the overlay's × does. Nothing is typed into it but /exit.
        // --close-test <dir> <out> --preset "Name: /cmd; /cmd": types the preset into the new session first
        if (args.Length >= 3 && args[0] == "--close-test")
        {
            var lines = new List<string>();
            void Note(string line) { lines.Add($"{DateTime.Now:HH:mm:ss} {line}"); File.WriteAllLines(args[2], lines); }
            string claudeDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            using var monitor = new SessionMonitor(claudeDir);
            var before = monitor.Build().Sessions.Select(x => x.Pid).ToHashSet();
            Launcher.Start(Cli.Claude, args[1], null, "AI Announce close test");
            Note("started");
            SessionView? mine = null;
            for (int i = 0; i < 90 && mine is not { State: SessionState.Idle }; i++)
            {
                Thread.Sleep(1000);
                mine = monitor.Build().Sessions.FirstOrDefault(x => !before.Contains(x.Pid) && x.Source == Cli.Claude &&
                    string.Equals(Path.GetFullPath(x.Cwd).TrimEnd('\\'), Path.GetFullPath(args[1]).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            }
            if (mine == null) { Note("no new session showed up"); return 1; }
            Thread.Sleep(7000);
            mine = monitor.Build().Sessions.First(x => x.Pid == mine.Pid);
            int shell = mine.ShellPid;
            Note($"session pid {mine.Pid} [{mine.State}] shell {mine.ShellExe} {shell}; uses {(mine.Usage is { } u ? ResourceMeter.Format(u) + $" across {u.Processes} processes" : "?")}");
            if (args.Length == 5 && args[3] == "--preset")
            {
                var (parsed, problem) = ModelSwitch.Parse(args[4]);
                if (problem != null || parsed.Count != 1) { Note("preset: " + (problem ?? "give one preset")); return 1; }
                Note($"before: model {mine.Model ?? "?"}, effort {mine.Effort ?? "?"}");
                var at = mine;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string? failed = ModelSwitch.Type(at, () => monitor.Build().Sessions.FirstOrDefault(x => x.Pid == at.Pid), parsed[0]).GetAwaiter().GetResult();
                Note($"typed {parsed[0].Name} in {clock.ElapsedMilliseconds} ms: {failed ?? "ok"}");
                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(1000);
                    mine = monitor.Build().Sessions.First(x => x.Pid == at.Pid);
                    if (mine.Effort != null) break;
                }
                Note($"after: model {mine.Model ?? "?"}, effort {mine.Effort ?? "?"}, state {mine.State}, preset {ModelSwitch.Active(ModelSwitch.Defaults(), mine.Model, mine.Effort)?.Name ?? "none"}");
            }
            var target = mine;
            string result = SessionControl.Close(target, () => monitor.Build().Sessions.FirstOrDefault(x => x.Pid == target.Pid)).GetAwaiter().GetResult();
            Note("close: " + result);
            Thread.Sleep(2000);
            Note($"claude alive: {Processes.IsAlive(target.Pid, target.ProcStart)}; its shell alive: {Processes.Snapshot().ContainsKey(shell)}");
            return 0;
        }
        if (args.Contains("--menu-test-window")) { TopmostMenuChecks.RunOtherApplication(); return 0; }
        if (args.Length == 3 && args[0] == "--feed-test") return AgyUsageFeed.Receive(new AgyUsageFeed(args[1], args[2]));
        try { await Run(); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            string data = Environment.GetEnvironmentVariable("AIANNOUNCE_DATA_DIR")!;
            if (data.Contains("AIAnnounce-tests-")) try { Directory.Delete(data, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task Run()
    {
        var weekly = Codex("""{"limit_id":"codex","plan_type":"prolite","primary":{"used_percent":2,"window_minutes":10080,"resets_at":1794242939},"secondary":null}""")!;
        Check(!weekly.Limits[0].Available && weekly.Limits[1].Percent == 2, "Weekly-only Codex must not become a session limit");
        var both = Codex("""{"primary":{"used_percent":24.5,"window_minutes":300,"resets_at":1794242939},"secondary":{"used_percent":72,"window_minutes":10080,"resets_at":1794242939}}""")!;
        Check(both.Limits[0].Percent == 24.5 && both.Limits[1].Warning, "Codex rollout windows and warning");
        Check(both.Limits[0].ResetsAt == DateTimeOffset.FromUnixTimeSeconds(1794242939).UtcDateTime, "Codex Unix seconds");
        var api = Codex("""{"plan_type":"plus","rate_limit":{"primary_window":{"used_percent":8,"limit_window_seconds":18000,"reset_at":1794242939},"secondary_window":{"used_percent":40,"limit_window_seconds":604800}}}""")!;
        Check(api.Limits[0].Percent == 8 && api.Limits[1].Percent == 40, "Codex account endpoint schema");
        var rpc = Codex("""{"limitId":"codex","primary":{"usedPercent":50,"windowDurationMins":10080}}""")!;
        Check(!rpc.Limits[0].Available && rpc.Limits[1].Percent == 50, "Codex camelCase weekly schema");
        Check(Codex("""{"primary":{"used_percent":9}}""") == null, "Unknown window length must not be guessed");
        Check(Codex("""{"limit_id":"review","primary":{"used_percent":99,"window_minutes":300}}""") == null, "Other Codex buckets must not replace overall quota");
        Check(Codex("null") == null, "Null quota is not zero usage");
        Check(!new UsageLimit("Session", 99, null, "critical", false).Critical, "Missing limit must not trigger a critical taskbar");
        var quota = Agy("""{"buckets":[{"bucketId":"gemini-5-hour","remainingFraction":0.75,"resetTime":"2026-11-03T12:00:00Z"},{"bucketId":"gemini-weekly","remainingFraction":0.4}],"groups":[{"buckets":[{"bucketId":"gemini-weekly","remainingFraction":0.4},{"bucketId":"claude-gpt-weekly","remainingFraction":0.15}]}]}""");
        Check(quota.Count == 1 && quota[0].Limits.Count == 2, "Only Gemini quotas are shown; duplicated buckets and Claude/GPT quotas are excluded");
        Check(Math.Abs(quota[0].Limits[0].Percent - 25) < .001 && Math.Abs(quota[0].Limits[1].Percent - 60) < .001, "agy remaining fractions convert to usage");
        var statusLine = Agy("""{"quota":{"gemini-weekly":{"remaining_fraction":0,"reset_time":"2026-11-03T12:00:00Z"},"claude-5h":{"disabled":true,"remaining_fraction":1}}}""");
        Check(statusLine[0].Limits[1].Percent == 100 && statusLine[0].Limits[1].Critical, "agy exhausted quota remains 100 percent");
        Check(statusLine.Count == 1 && !statusLine[0].Limits[0].Available, "A missing Gemini session window never falls back to Claude's quota");
        Check(!Agy("""{"quota":{"gemini-5h":{"disabled":true,"remaining_fraction":1}}}""")[0].Limits[0].Available, "Disabled Gemini bucket is unavailable");
        Check(Agy("""{"buckets":[{"bucketId":"gemini-weekly","remainingAmount":400}]}""")[0].Limits.All(l => !l.Available), "Amounts without denominators are not percentages");
        Check(Agy("""{"quota":{"non-gemini-weekly":{"remaining_fraction":0},"non_gemini-5h":{"remaining_fraction":0},"nonGemini-weekly":{"remaining_fraction":0},"claude-weekly":{"remaining_fraction":0},"gpt-weekly":{"remaining_fraction":0},"all-models-weekly":{"remaining_fraction":0}}}""").Count == 0, "Non-Gemini and shared quotas cannot become Gemini usage");
        var geminiOnly = Agy("""{"quota":{"non-gemini-weekly":{"remaining_fraction":0},"GEMINI-weekly":{"remaining_fraction":0.9},"claude-5h":{"remaining_fraction":0}}}""");
        Check(geminiOnly.Count == 1 && Math.Abs(geminiOnly[0].Limits[1].Percent - 10) < .001 && !geminiOnly[0].Limits[1].Critical,
            "Exhausted other-model quotas must not raise Gemini's usage or taskbar severity");
        var grouped = Agy("""{"groups":[{"displayName":"Non Gemini","buckets":[{"bucketId":"session","remainingFraction":0}]},{"displayName":"Gemini models","buckets":[{"bucketId":"session","remainingFraction":0.7},{"bucketId":"weekly","remainingFraction":0.2},{"bucketId":"non-gemini-weekly","remainingFraction":0}]}]}""");
        Check(grouped.Count == 1 && Math.Abs(grouped[0].Limits[0].Percent - 30) < .001 && Math.Abs(grouped[0].Limits[1].Percent - 80) < .001,
            "Generic window IDs inherit the Gemini group; explicit other-model buckets stay excluded");
        Check(Agy("""{"buckets":[{"bucketId":"weekly","remainingFraction":0}]}""").Count == 0,
            "Unidentified account-wide quota must not substitute for Gemini quota");

        string dir = Path.Combine(Path.GetTempPath(), "AIAnnounce-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // Queueing a message for a working Claude: allowed, and typed without the keys that interrupt it.
        Check(Session(1, Cli.Claude, SessionState.Busy) is { TakesQueued: true, TakesPrompt: false }, "A working Claude session takes a queued message");
        Check(!Session(1, Cli.Codex, SessionState.Busy).TakesQueued && !Session(1, Cli.Agy, SessionState.Busy).TakesQueued, "Only Claude queues messages mid-turn");
        Check(!Session(1, Cli.Claude, SessionState.Waiting).TakesQueued, "A session waiting on a dialog doesn't take a queued message");
        Check(!Session(1, Cli.Claude, SessionState.Idle).TakesQueued, "An idle session takes a prompt, not a queued one");
        var queuedKeys = SessionPause.Queued("next step").ToList();
        Check(!queuedKeys.Contains(ConsoleInput.Escape) && !queuedKeys.Contains(ConsoleInput.Ctrl('c')) && queuedKeys[^1].Equals(ConsoleInput.Enter),
            "A queued message is typed without Esc or Ctrl+C and ends with Enter");

        var live = new Dictionary<int, SessionView>
        {
            [1] = Session(1, Cli.Claude, SessionState.Busy),
            [2] = Session(2, Cli.Codex, SessionState.Busy),
            [3] = Session(3, Cli.Agy, SessionState.Busy),
            [4] = Session(4, Cli.Claude, SessionState.Idle),
            [5] = Session(5, Cli.Agy, SessionState.Waiting),
        };
        var sent = new List<(int Pid, List<ConsoleInput.Stroke> Keys)>();
        var fail = new HashSet<int>();
        bool temporaryReadFailure = false;
        SessionView? Current(SessionView s) => temporaryReadFailure ? null : live.GetValueOrDefault(s.Pid);
        Task<bool> Send(SessionView s, IEnumerable<ConsoleInput.Stroke> keys)
        {
            if (fail.Contains(s.Pid)) return Task.FromResult(false);
            sent.Add((s.Pid, keys.ToList()));
            return Task.FromResult(true);
        }
        bool Alive(SessionView s) => live.TryGetValue(s.Pid, out var view) && view.ProcStart == s.ProcStart;
        string path = Path.Combine(dir, "pause.json");
        var pause = new SessionPause(Current, Send, path, Alive);
        await pause.PauseAsync(live.Values.ToList());
        Check(pause.Count == 3 && sent.Count == 3 && sent.All(s => s.Keys.SequenceEqual(new[] { ConsoleInput.Escape })), "Pause interrupts every active provider, not idle/approval sessions");
        Check(File.Exists(path), "Pause survives overlay restart");
        var restored = new SessionPause(Current, Send, path, Alive);
        Check(restored.Count == 3, "Restore the exact paused set");
        foreach (int pid in new[] { 1, 2, 3 }) live[pid] = Session(pid, live[pid].Source, SessionState.Idle);
        foreach (var e in pause.Entries) e.LastSent = DateTime.UtcNow.AddMinutes(-1);
        await pause.MaintainAsync();
        Check(pause.Entries.All(e => e.Notified), "Each interrupted session receives the pause instruction");
        Check(sent.Skip(3).All(s => new string(s.Keys.Where(k => (k.Modifiers & 8) == 0 && !char.IsControl(k.Ch)).Select(k => k.Ch).ToArray()).Contains("Announce")), "Pause instruction is typed");
        int afterNotice = sent.Count;
        foreach (var e in pause.Entries) e.LastSent = DateTime.UtcNow.AddMinutes(-1);
        await pause.MaintainAsync();
        Check(sent.Count == afterNotice, "Idle paused sessions are not repeatedly prompted");
        live[2] = Session(2, Cli.Codex, SessionState.Busy);
        await pause.MaintainAsync();
        Check(sent.Count == afterNotice + 1 && sent.Last().Keys.SequenceEqual(new[] { ConsoleInput.Escape }), "Reawakened paused session is interrupted");
        live[2] = Session(2, Cli.Codex, SessionState.Waiting);
        fail.Add(3);
        await pause.ResumeAsync();
        Check(pause.Count == 2 && pause.Entries.All(e => e.Session.Pid is 2 or 3), "Play removes only successfully resumed sessions");
        Check(pause.Entries.All(e => e.Error != null), "Pending approval and send failure stay visible");
        Check(sent.All(s => s.Pid is 1 or 2 or 3), "Play never wakes an originally idle session");
        temporaryReadFailure = true;
        await pause.MaintainAsync();
        Check(pause.Count == 2, "Transient monitor failure retains paused set");
        temporaryReadFailure = false;
        live[2] = Session(2, Cli.Codex, SessionState.Idle, id: "codex-2");
        await pause.MaintainAsync();
        Check(pause.Count == 2, "Startup placeholder identity retains paused set until the conversation is resolved");
        fail.Clear();
        live[2] = Session(2, Cli.Codex, SessionState.Idle);
        await pause.ResumeAsync();
        Check(pause.Count == 0 && new SessionPause(Current, Send, path, Alive).Count == 0, "Successful Play clears persistent set");
        live[1] = Session(1, Cli.Claude, SessionState.Busy);
        live[2] = Session(2, Cli.Codex, SessionState.Busy);
        live[3] = Session(3, Cli.Agy, SessionState.Busy);
        await pause.PauseAsync(live.Values.ToList());
        int beforeReplacement = sent.Count;
        live[1] = Session(1, Cli.Claude, SessionState.Idle, start: 999);
        live[2] = Session(2, Cli.Codex, SessionState.Idle, id: "different-conversation");
        live.Remove(3);
        await pause.ResumeAsync();
        Check(sent.Count == beforeReplacement && pause.Count == 0, "PID reuse, conversation switch and exit never receive resume input");
        fail.Add(1);
        live[1] = Session(1, Cli.Claude, SessionState.Busy);
        await pause.PauseAsync(live.Values.ToList());
        Check(pause.Count == 0 && pause.Error != null, "Failed interrupt is never reported as paused");
        Check(!SessionPause.Same(Session(1, Cli.Claude, SessionState.Idle, 0), Session(1, Cli.Claude, SessionState.Idle, 0)), "Unknown process creation time is not a safe identity");
        Check(!SessionPause.CanPause(Session(8, Cli.Codex, SessionState.Busy, id: "codex-8")), "Unresolved conversations are not pause targets");
        foreach (Cli provider in Enum.GetValues<Cli>())
        {
            var keys = SessionPause.Prompt(provider, SessionPause.ResumePrompt).ToList();
            Check(keys.Last() == ConsoleInput.Enter && keys[^2].PauseMs > 0, $"{provider} submit has a paste settling delay");
            Check(provider == Cli.Claude || keys.All(k => k != ConsoleInput.Ctrl('c') && k != ConsoleInput.Ctrl('k')), $"{provider} does not receive exit/fast approval chords");
        }

        // A slow sender must serialize Pause, maintenance, and Play.
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var slow = new SessionPause(Current, async (s, keys) => { started.SetResult(); await release.Task; return true; }, Path.Combine(dir, "slow.json"), Alive);
        var work = slow.PauseAsync(new[] { live[1] });
        await started.Task;
        await slow.ResumeAsync();
        Check(slow.Changing && !work.IsCompleted, "Play cannot race an in-flight pause");
        release.SetResult();
        await work;
        Check(slow.Count == 1 && !slow.Changing, "Serialized pause finishes correctly");

        fail.Clear();
        live[1] = Session(1, Cli.Claude, SessionState.Busy, agent: true);
        var agents = new SessionPause(Current, Send, Path.Combine(dir, "agents.json"), Alive);
        await agents.PauseAsync(new[] { live[1] });
        live[1] = Session(1, Cli.Claude, SessionState.Idle, agent: true);
        agents.Entries[0].LastSent = DateTime.UtcNow.AddMinutes(-1);
        await agents.MaintainAsync();
        Check(agents.Entries[0].AgentsStopped && sent.Last().Keys.Count(k => k == ConsoleInput.Ctrl('k')) == 2, "Claude's active agents get the confirmed stop chord");
        live[1] = Session(1, Cli.Claude, SessionState.Idle);
        agents.Entries[0].LastSent = DateTime.UtcNow.AddMinutes(-1);
        await agents.MaintainAsync();
        Check(agents.Entries[0].Notified && !sent.Last().Keys.Contains(ConsoleInput.Ctrl('k')), "No stop-agents chord is sent after agents are gone");

        // Claude's "shell" status: the turn ended with only a background build running.
        SessionView Building(int pid) => new()
        {
            Pid = pid, Source = Cli.Claude, State = SessionState.Busy, BackgroundOnly = true, ProcStart = 123, SessionId = $"s{pid}",
            Title = $"Test {pid}", Cwd = "C:\\test", Project = "test", Since = DateTime.UtcNow,
            Items = new() { new ItemView { Kind = ItemKind.BackgroundShell, Label = "build" } },
        };
        live.Clear();
        live[6] = Building(6);
        var shellOnly = new SessionPause(Current, Send, Path.Combine(dir, "shell.json"), Alive);
        int beforeShell = sent.Count;
        await shellOnly.PauseAsync(new[] { live[6] });
        Check(shellOnly.Count == 1 && sent.Count == beforeShell, "A session only waiting on a background command is paused without Esc");
        shellOnly.Entries[0].LastSent = DateTime.UtcNow.AddMinutes(-1);
        await shellOnly.MaintainAsync();
        Check(shellOnly.Entries[0].Notified && sent.Count == beforeShell + 1 && sent.Last().Keys.Contains(ConsoleInput.Enter),
            "It gets the pause instruction right away instead of waiting for the command to end");
        shellOnly.Entries[0].LastSent = DateTime.UtcNow.AddMinutes(-1);
        await shellOnly.MaintainAsync();
        Check(sent.Count == beforeShell + 1, "No Esc keeps hitting its composer while the command runs, so typing there isn't wiped");
        await shellOnly.ResumeAsync();
        Check(shellOnly.Count == 0 && sent.Last().Pid == 6 && sent.Last().Keys.Contains(ConsoleInput.Enter), "Play resumes it while the command is still running");
        Check(SystemLoad.Busy(100, 1000, 175, 1100) == 25 && SystemLoad.Busy(100, 1000, 100, 1000) == null,
            "CPU is the busy share of the time between two samples, and no time passing gives no reading");
        Check(new SystemLoad().Sample(DateTime.UtcNow) is { Cpu: null, MemoryTotal: > 0 } first && first.MemoryUsed <= first.MemoryTotal,
            "Memory reads on the first sample; CPU waits for a second one to compare against");
        await UsageChecks.Run(Check);
        await ClaudeUsageChecks.Run(Check);
        await ClaudeFeedChecks.Run(Check);
        await AgyFeedChecks.Run(Check);
        TopmostMenuChecks.Run(Check);
        FinishChecks.Run(Check);
        LaunchChecks.Run(Check);
        ChatChecks.Run(Check);
        {
            string modelDir = Path.Combine(Path.GetTempPath(), "AIAnnounce-model-" + Guid.NewGuid().ToString("N"));
            try { ModelChecks.Run(Check, modelDir); }
            finally { try { Directory.Delete(modelDir, true); } catch (IOException) { } }
        }
        LimitGuardChecks.Run(Check);
        await RemoteChecks.Run(Check);
        Console.WriteLine($"PASS: {checks} checks (quota schemas, credentials, diagnostics, menu z-order, pause/resume, persistence, identity, races, finish alerts, limit pauses and the Claude status-line feed)");
    }
}
