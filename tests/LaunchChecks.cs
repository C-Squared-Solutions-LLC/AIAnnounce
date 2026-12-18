using System.Text;
using System.Text.Json;
using AIAnnounce;

// Starting and finding sessions: the catalog against made-up logs for each CLI, and the launcher's
// checks on what a phone may ask for.
static class LaunchChecks
{
    public static void Run(Action<bool, string> check)
    {
        string home = Path.Combine(Path.GetTempPath(), "AIAnnounce-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            Catalog(check, home);
            Names(check, home);
            Commands(check);
            Usage(check);
        }
        finally { try { Directory.Delete(home, true); } catch (IOException) { } }
    }

    static string L(object o) => JsonSerializer.Serialize(o);

    static void Catalog(Action<bool, string> check, string home)
    {
        string projects = Path.Combine(home, "work");
        string alpha = Path.Combine(projects, "alpha"), beta = Path.Combine(projects, "beta");
        Directory.CreateDirectory(alpha);
        Directory.CreateDirectory(beta);

        // Claude: a named interactive session, one with only its first prompt, and a headless run
        string claude = Path.Combine(home, ".claude", "projects", "work-alpha");
        Directory.CreateDirectory(claude);
        File.WriteAllLines(Path.Combine(claude, "11111111-aaaa-4aaa-8aaa-000000000001.jsonl"), new[]
        {
            L(new { type = "user", isMeta = true, entrypoint = "cli", cwd = alpha, message = new { role = "user", content = "<system-reminder>meta</system-reminder>" } }),
            L(new { type = "user", entrypoint = "cli", cwd = alpha, message = new { role = "user", content = "tidy the build scripts" } }),
            L(new { type = "ai-title", aiTitle = "Build script cleanup" }),
            L(new { type = "custom-title", customTitle = "Release Helper" }),
        });
        // a long session: its newest name is only in the tail, past what the head reads
        var big = new StringBuilder();
        big.AppendLine(L(new { type = "user", entrypoint = "cli", cwd = beta, message = new { role = "user", content = new[] { new { type = "text", text = "map the API" } } } }));
        big.AppendLine(L(new { type = "ai-title", aiTitle = "Early name" }));
        string filler = L(new { type = "assistant", message = new { content = new string('x', 4000) } });
        while (big.Length < 700_000) big.AppendLine(filler);
        big.AppendLine(L(new { type = "ai-title", aiTitle = "API map and endpoints" }));
        File.WriteAllText(Path.Combine(claude, "11111111-aaaa-4aaa-8aaa-000000000002.jsonl"), big.ToString());
        File.WriteAllLines(Path.Combine(claude, "11111111-aaaa-4aaa-8aaa-000000000003.jsonl"), new[]
        {
            L(new { type = "user", entrypoint = "sdk-cli", cwd = alpha, message = new { role = "user", content = "tag these images" } }),
        });

        // Codex: a terminal thread with a rename, one without, an exec run and a subagent
        string codex = Path.Combine(home, ".codex", "sessions", "2026", "12", "01");
        Directory.CreateDirectory(codex);
        void Rollout(string id, string originator, object? source, string? parent, string prompt) =>
            File.WriteAllLines(Path.Combine(codex, $"rollout-2026-12-01T10-00-00-{id}.jsonl"), new[]
            {
                L(new { type = "session_meta", payload = new Dictionary<string, object?> { ["id"] = id, ["cwd"] = beta, ["originator"] = originator, ["source"] = source, ["parent_thread_id"] = parent } }),
                L(new { type = "response_item", payload = new { type = "message", role = "user", content = new[] { new { type = "input_text", text = "<environment_context>x</environment_context>" } } } }),
                L(new { type = "response_item", payload = new { type = "message", role = "user", content = new[] { new { type = "input_text", text = prompt } } } }),
            });
        Rollout("01a00000-0000-7000-8000-000000000001", "codex-tui", null, null, "write the migration");
        Rollout("01a00000-0000-7000-8000-000000000002", "codex-tui", "vscode", null, "fix the flaky test");
        Rollout("01a00000-0000-7000-8000-000000000003", "codex_exec", "exec", null, "one-off job");
        Rollout("01a00000-0000-7000-8000-000000000004", "codex-tui", new { subagent = "guardian" }, "01a00000-0000-7000-8000-000000000001", "review");
        File.WriteAllLines(Path.Combine(home, ".codex", "session_index.jsonl"), new[]
        {
            L(new { id = "01a00000-0000-7000-8000-000000000001", thread_name = "Old name" }),
            L(new { id = "01a00000-0000-7000-8000-000000000001", thread_name = "Schema Migration" }),
        });

        // agy: history lines per prompt, a title note, and the conversation's store
        string agy = Path.Combine(home, ".gemini", "antigravity-cli");
        Directory.CreateDirectory(Path.Combine(agy, "conversations"));
        Directory.CreateDirectory(Path.Combine(agy, "annotations"));
        File.WriteAllLines(Path.Combine(agy, "history.jsonl"), new[]
        {
            L(new { display = "plan the launch", timestamp = 1795137805392L, workspace = alpha, conversationId = "22222222-bbbb-4bbb-8bbb-000000000001" }),
            L(new { display = "/resume", timestamp = 1795137905392L, workspace = alpha, type = "slash_command" }),
        });
        File.WriteAllBytes(Path.Combine(agy, "conversations", "22222222-bbbb-4bbb-8bbb-000000000001.db"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(agy, "annotations", "22222222-bbbb-4bbb-8bbb-000000000001.pbtxt"), "title:\"Launch Plan \\342\\200\\224 v2\"\n");

        var cat = new SessionCatalog(home, Path.Combine(home, "cache"));
        var all = cat.All;
        string Title(Cli cli, string id) => all.FirstOrDefault(e => e.Cli == cli && e.Id == id)?.Title ?? "(missing)";
        check(all.Count == 5, $"The catalog lists your interactive sessions only (found {string.Join(", ", all.Select(e => e.Cli + " " + e.Title))})");
        check(Title(Cli.Claude, "11111111-aaaa-4aaa-8aaa-000000000001") == "Release Helper", "A Claude session goes by the name you gave it");
        check(Title(Cli.Claude, "11111111-aaaa-4aaa-8aaa-000000000002") == "API map and endpoints", "A long Claude log's newest name is read from its end");
        check(all.First(e => e.Id.EndsWith("02") && e.Cli == Cli.Claude).Prompt == "map the API", "The first prompt comes from the start of the log");
        check(!all.Any(e => e.Id.EndsWith("0003") && e.Cli == Cli.Claude), "Headless claude -p runs are left out");
        check(Title(Cli.Codex, "01a00000-0000-7000-8000-000000000001") == "Schema Migration", "A Codex thread's latest rename wins");
        check(Title(Cli.Codex, "01a00000-0000-7000-8000-000000000002") == "fix the flaky test", "An unnamed Codex thread goes by its first prompt");
        check(!all.Any(e => e.Id.EndsWith("0003") || e.Id.EndsWith("0004")), "Codex exec runs and subagent threads are left out");
        check(Title(Cli.Agy, "22222222-bbbb-4bbb-8bbb-000000000001") == "Launch Plan — v2", "An agy conversation's title is decoded");
        check(cat.Search("schema").Select(e => e.Id).SequenceEqual(new[] { "01a00000-0000-7000-8000-000000000001" }), "Search finds a session by name");
        check(cat.Search("beta map").Count == 1 && cat.Search("flaky BETA").Count == 1, "Every word has to match, in any case, across name, folder and prompt");

        // a second catalog starts from the saved results and sees a renamed session
        File.AppendAllLines(Path.Combine(claude, "11111111-aaaa-4aaa-8aaa-000000000001.jsonl"), new[] { L(new { type = "custom-title", customTitle = "Ship It" }) });
        var again = new SessionCatalog(home, Path.Combine(home, "cache"));
        check(again.Cached.Count == 4, "Saved Claude and Codex results are there before the first scan");
        check(again.Find(Cli.Claude, "11111111-aaaa-4aaa-8aaa-000000000001")?.Title == "Ship It", "A log that changed is read again");

        check(Launcher.Root(null, all) == Path.GetFullPath(projects), "The projects folder defaults to where your sessions ran");
        check(Launcher.Root(beta, all) == Path.GetFullPath(beta), "A chosen projects folder wins");
        var folders = Launcher.Folders(projects, all);
        check(folders.Select(f => f.Name).OrderBy(n => n).SequenceEqual(new[] { "alpha", "beta" }), "The folder list shows the folders inside it");
    }

    static void Names(Action<bool, string> check, string home)
    {
        string root = Path.Combine(home, "work");
        foreach (string bad in new[] { "", " ", "..", "../x", "a\\b", "a/b", "C:", "con", "LPT1.txt", "x;calc", "a\"b", "-rf", "name.", new string('a', 70) })
            check(Launcher.CheckName(bad) != null, $"Folder name {bad} is refused");
        foreach (string good in new[] { "alpha", "My Project", "game-2", "v1.2_final", "Tools (old)" })
            check(Launcher.CheckName(good) == null, $"Folder name {good} is allowed");
        check(Throws(() => Launcher.Folder(root, "..", false)), "A folder outside the projects folder is refused");
        check(Throws(() => Launcher.Folder(root, "missing", false)), "A folder that isn't there is refused unless it's being made");
        check(Throws(() => Launcher.Folder(root, "alpha", true)), "Making a folder that already exists is refused");
        string made = Launcher.Folder(root, "gamma", true);
        check(Directory.Exists(made) && Path.GetDirectoryName(made) == Path.GetFullPath(root), "A new folder is made directly inside the projects folder");
    }

    static void Commands(Action<bool, string> check)
    {
        check(Launcher.Script(Cli.Claude, null, "Alpha") == "$Host.UI.RawUI.WindowTitle = 'Alpha'\n& 'claude.exe'", "A new Claude session runs plain claude");
        check(Launcher.Script(Cli.Claude, "11111111-aaaa-4aaa-8aaa-000000000001", "x").EndsWith("& 'claude.exe' --resume '11111111-aaaa-4aaa-8aaa-000000000001'"), "Claude resumes with --resume");
        check(Launcher.Script(Cli.Codex, "01a00000-0000-7000-8000-000000000001", "x").EndsWith("& 'codex.cmd' resume '01a00000-0000-7000-8000-000000000001'"), "Codex resumes with codex resume");
        check(Launcher.Script(Cli.Agy, "22222222-bbbb-4bbb-8bbb-000000000001", "x").EndsWith("& 'agy.exe' --conversation '22222222-bbbb-4bbb-8bbb-000000000001'"), "agy resumes with --conversation");
        check(Launcher.Script(Cli.Claude, null, "it's").Contains("'it''s'"), "A quote in the tab title can't end the string");
        check(Launcher.TabTitle("a;b\"c'd`e$(f)\n") == "a b c d e (f)", "The tab title keeps only plain characters");
        check(Launcher.WtArguments(@"D:\Proj x\", "T", "pwsh.exe", "QQ==") == "-w 0 new-tab --title \"T\" -d \"D:\\Proj x\" pwsh.exe -NoLogo -NoExit -EncodedCommand QQ==",
            "Windows Terminal gets the folder quoted, without a trailing backslash");
        check(!Launcher.UsesTerminal(@"D:\Proj;x") && Launcher.UsesTerminal(@"D:\Proj x"), "A folder with a semicolon, which wt would split at, opens in a plain console");
        check(Launcher.WtArguments(@"D:\", "T", "pwsh.exe", "QQ==").Contains("-d \"D:\\.\""), "A drive root doesn't end the quote with a backslash");
        check(Launcher.ParseCli("gemini") == Cli.Agy && Launcher.ParseCli("CODEX") == Cli.Codex && Launcher.ParseCli("bash") == null, "Only the three CLIs can be asked for");
        check(Throws(() => Launcher.Start(Cli.Claude, Path.GetTempPath(), "x; calc", "t")), "A resume id that isn't an id is refused before anything starts");
    }

    static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (LaunchRefusal) { return true; }
    }

    // The meter against a made-up process tree: a Claude with an MCP server and a shell under it, a
    // Codex under its node wrapper, a stranger. CPU is the time used between two scans over all cores.
    static void Usage(Action<bool, string> check)
    {
        const long MB = 1 << 20, Second = TimeSpan.TicksPerSecond;
        SessionView View(int pid, Cli cli) => new() { SessionId = "s" + pid, Pid = pid, Source = cli, Title = "t", Project = "p", Cwd = "C:\\p" };
        Dictionary<int, ProcEntry> Procs(long claudeCpu, long shellCpu, bool shell = true)
        {
            var list = new List<ProcEntry>
            {
                new(10, 1, "pwsh.exe", 50 * Second, 90 * MB),
                new(100, 10, "claude.exe", claudeCpu, 300 * MB),
                new(101, 100, "node.exe", 1 * Second, 60 * MB),
                new(20, 1, "cmd.exe", 0, 2 * MB),
                new(200, 20, "node.exe", 1 * Second, 40 * MB),
                new(201, 200, "codex.exe", 4 * Second, 100 * MB),
                new(300, 1, "chrome.exe", 900 * Second, 900 * MB),
            };
            if (shell) list.Add(new(102, 100, "bash.exe", shellCpu, 12 * MB));
            return list.ToDictionary(p => p.Pid);
        }
        Dictionary<int, List<ProcEntry>> Kids(Dictionary<int, ProcEntry> procs) =>
            procs.Values.GroupBy(p => p.ParentPid).ToDictionary(g => g.Key, g => g.ToList());

        var meter = new ResourceMeter();
        var views = new List<SessionView> { View(100, Cli.Claude), View(201, Cli.Codex) };
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var first = Procs(10 * Second, 2 * Second);
        meter.Scan(first, Kids(first), t0);
        meter.Apply(views);
        var claude = views[0].Usage;
        check(claude is { MemoryBytes: 372 * MB, Processes: 3, CpuPercent: null },
            $"usage: a Claude counts itself, its MCP server and its shell, not the shell it runs in; no CPU from one scan (got {claude})");
        check(views[1].Usage is { MemoryBytes: 140 * MB, Processes: 2 }, $"usage: a Codex counts its node wrapper (got {views[1].Usage})");

        // 2 s later the Claude tree used 1 s more CPU; that's 50% of one core, which on N cores is 50/N %
        var second = Procs(10 * Second + Second / 2, 2 * Second + Second / 2);
        meter.Scan(second, Kids(second), t0.AddSeconds(2));
        views = new List<SessionView> { View(100, Cli.Claude), View(201, Cli.Codex) };
        meter.Apply(views);
        double expected = 50.0 / Environment.ProcessorCount;
        check(views[0].Usage?.CpuPercent is double c && Math.Abs(c - expected) < 0.01, $"usage: CPU is the time used between scans over every core (got {views[0].Usage?.CpuPercent}, want {expected})");
        check(views[1].Usage?.CpuPercent == 0, "usage: an idle session reads 0%");

        // between scans the numbers hold; a shell that exited takes its CPU time away without going negative
        views = new List<SessionView> { View(100, Cli.Claude) };
        meter.Apply(views);
        check(views[0].Usage?.CpuPercent is double held && Math.Abs(held - expected) < 0.01, "usage: views built between scans keep the last numbers");
        var third = Procs(11 * Second, 0, shell: false);
        meter.Scan(third, Kids(third), t0.AddSeconds(4));
        meter.Apply(views);
        check(views[0].Usage is { CpuPercent: 0, Processes: 2 }, $"usage: a child exiting never makes CPU negative (got {views[0].Usage})");

        check(ResourceMeter.Bytes(372 * MB) == "372 MB" && ResourceMeter.Bytes(3L << 30) == "3.0 GB" && ResourceMeter.Bytes(1000) == "1 MB",
            "usage: memory reads as MB, then GB");
        check(ResourceMeter.Format(new SessionUsage(3.25, 412 * MB, 3)) == "3.3% CPU · 412 MB" && ResourceMeter.Format(new SessionUsage(null, 412 * MB, 3)) == "412 MB",
            "usage: the tooltip line shows CPU only once it's measured");
    }
}
