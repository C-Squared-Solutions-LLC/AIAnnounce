using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AIAnnounce;

sealed class LaunchRefusal(string message) : Exception(message);

// Starts Claude, Codex or agy in a new Windows Terminal tab: a new session in one of your project
// folders (or a new folder), or a past conversation resumed where it ran. The tab is opened the way
// you'd open it yourself, `wt new-tab -d <folder> pwsh -NoExit`, so the session lives in an
// ordinary shell you can keep using after it exits.
//
// What a phone can ask for is narrow on purpose: one of the three CLIs, a folder by name directly
// inside the projects folder, or a conversation id the catalog already knows (its folder comes from
// the PC's own records, never from the phone). No paths, flags or commands come from outside.
static class Launcher
{
    static readonly Regex FolderRx = new(@"^[A-Za-z0-9](?:[A-Za-z0-9 ._()+-]{0,62}[A-Za-z0-9)_])?$");
    static readonly Regex IdRx = new(@"^[A-Za-z0-9][A-Za-z0-9-]{7,63}$");
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Product(Cli cli) => cli switch { Cli.Codex => "Codex", Cli.Agy => "Gemini (agy)", _ => "Claude" };

    public static Cli? ParseCli(string? name) => name?.ToLowerInvariant() switch
    {
        "claude" => Cli.Claude, "codex" => Cli.Codex, "agy" or "gemini" => Cli.Agy, _ => null,
    };

    // The folder your projects live in: the setting, or else the parent most of your sessions ran under.
    public static string Root(string? setting, IEnumerable<CatalogEntry> catalog)
    {
        if (!string.IsNullOrWhiteSpace(setting) && Directory.Exists(setting)) return Path.GetFullPath(setting);
        // where your recent projects are: the parent holding most of the 15 folders you worked in
        // last (folders, not sessions, so one busy project doesn't decide, and recent, so a move to
        // a new drive counts)
        string? common = catalog
            .GroupBy(e => RealPath(e.Cwd), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(e => e.LastActive))
            .Take(15)
            .Select(g => Path.GetDirectoryName(g.Key))
            .Where(d => !string.IsNullOrEmpty(d) && !d.Equals(UserPaths.Home, StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => d!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault(Directory.Exists);
        return common ?? UserPaths.Home;
    }

    // The same folder reached through a junction or symlink (C:\Users\you\Projects -> D:\Projects)
    // counts once: each part of the path that's a link is swapped for where it points.
    static readonly Dictionary<string, string> realPaths = new(StringComparer.OrdinalIgnoreCase);
    internal static string RealPath(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        lock (realPaths)
            if (realPaths.TryGetValue(trimmed, out var known)) return known;
        string real = trimmed;
        try
        {
            var parts = new Stack<string>();
            for (var dir = new DirectoryInfo(trimmed); dir != null; dir = dir.Parent)
            {
                if (dir.Exists && dir.LinkTarget != null && dir.ResolveLinkTarget(true) is DirectoryInfo target)
                {
                    real = parts.Aggregate(target.FullName.TrimEnd('\\'), (acc, part) => acc + "\\" + part);
                    break;
                }
                parts.Push(dir.Name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        lock (realPaths) realPaths[trimmed] = real;
        return real;
    }

    // Why a folder name won't do, or null when it's fine.
    public static string? CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Give the folder a name.";
        if (name.Length > 64) return "Keep the name under 64 characters.";
        if (!FolderRx.IsMatch(name)) return "Use letters, numbers, spaces, dots, dashes and underscores, starting and ending with a letter or number.";
        if (Reserved.Contains(name.Split('.')[0])) return $"Windows reserves the name {name}.";
        return null;
    }

    // Folders directly inside the root, the ones you used most recently first.
    public static List<(string Name, DateTime LastUsed)> Folders(string root, IEnumerable<CatalogEntry> catalog)
    {
        var used = catalog
            .GroupBy(e => RealPath(e.Cwd), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Max(e => e.LastActive), StringComparer.OrdinalIgnoreCase);
        var list = new List<(string, DateTime)>();
        try
        {
            foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
            {
                if (dir.Name.StartsWith('.') || dir.Attributes.HasFlag(FileAttributes.Hidden) || dir.Attributes.HasFlag(FileAttributes.System)) continue;
                var last = used.TryGetValue(RealPath(dir.FullName), out var at) && at > dir.LastWriteTimeUtc ? at : dir.LastWriteTimeUtc;
                list.Add((dir.Name, last));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(f => f.Item2).ToList();
    }

    // A folder directly inside the root: an existing one, or a new one made now.
    public static string Folder(string root, string name, bool create)
    {
        if (CheckName(name) is { } problem) throw new LaunchRefusal(problem);
        string path = Path.GetFullPath(Path.Combine(root, name));
        if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new LaunchRefusal("That folder isn't inside the projects folder.");
        if (create)
        {
            if (Directory.Exists(path) || File.Exists(path)) throw new LaunchRefusal($"{name} already exists. Pick it from the list instead.");
            Directory.CreateDirectory(path);
        }
        else if (!Directory.Exists(path)) throw new LaunchRefusal($"There's no folder called {name}.");
        return path;
    }

    // Opens the tab. resumeId brings back a past conversation; without it a new one starts.
    public static void Start(Cli cli, string cwd, string? resumeId, string title)
    {
        if (!Directory.Exists(cwd)) throw new LaunchRefusal($"{cwd} doesn't exist anymore.");
        if (resumeId != null && !IdRx.IsMatch(resumeId)) throw new LaunchRefusal("That isn't a session id.");
        string exe = Executable(cli);
        if (FindOnPath(exe) == null) throw new LaunchRefusal($"{exe} isn't installed or isn't on PATH.");
        string shell = FindOnPath("pwsh.exe") != null ? "pwsh.exe" : "powershell.exe";
        string tab = TabTitle(title);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script(cli, resumeId, tab)));

        // wt splits its command line at ';' and has no escape for one inside a quoted folder, so such a
        // folder gets a plain console window instead
        // Started through the shell, never CreateProcess with inherited handles: the overlay attaches to
        // other consoles to read and type into them, and after it detaches its own standard handles
        // point at a console it no longer has. Passed on, they fail with "The handle is invalid".
        var psi = FindOnPath("wt.exe") is { } wt && UsesTerminal(cwd)
            ? new ProcessStartInfo(wt, WtArguments(cwd, tab, shell, encoded))
            : new ProcessStartInfo(shell, $"-NoLogo -NoExit -EncodedCommand {encoded}");
        psi.UseShellExecute = true;
        psi.WorkingDirectory = cwd;
        using var p = Process.Start(psi) ?? throw new LaunchRefusal("Windows didn't start the terminal.");
        Log.Write($"launch: {Product(cli)} {(resumeId != null ? "resume " + resumeId : "new")} in {cwd}");
    }

    static string Executable(Cli cli) => cli switch { Cli.Codex => "codex.cmd", Cli.Agy => "agy.exe", _ => "claude.exe" };

    // What the tab's shell runs: name the tab, then the CLI. Single-quoted, so nothing in it expands.
    internal static string Script(Cli cli, string? resumeId, string tab)
    {
        string q(string s) => "'" + s.Replace("'", "''") + "'";
        string args = resumeId == null ? "" : cli switch
        {
            Cli.Codex => " resume " + q(resumeId),
            Cli.Agy => " --conversation " + q(resumeId),
            _ => " --resume " + q(resumeId),
        };
        return $"$Host.UI.RawUI.WindowTitle = {q(tab)}\n& {q(Executable(cli))}{args}";
    }

    internal static bool UsesTerminal(string cwd) => !cwd.Contains(';');

    // A quoted path can't end in a backslash, or it would escape the closing quote.
    internal static string WtArguments(string cwd, string tab, string shell, string encoded)
    {
        string dir = cwd.TrimEnd('\\');
        if (dir.EndsWith(':')) dir += "\\.";
        return $"-w 0 new-tab --title \"{tab}\" -d \"{dir}\" {shell} -NoLogo -NoExit -EncodedCommand {encoded}";
    }

    // letters, digits and plain punctuation only: no quotes, semicolons or control characters
    internal static string TabTitle(string title)
    {
        string t = Regex.Replace(title, @"[^\p{L}\p{N} ._()+&,!?#@-]", " ");
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length > 60) t = t[..60].TrimEnd();
        return t.Length > 0 ? t : "Session";
    }

    static string? FindOnPath(string exe)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"));
        foreach (string dir in dirs)
        {
            try
            {
                string path = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
