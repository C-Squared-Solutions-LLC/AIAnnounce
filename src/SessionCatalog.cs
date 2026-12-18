using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIAnnounce;

// A past conversation that can be brought back: `claude --resume <id>`, `codex resume <id>`,
// `agy --conversation <id>`.
sealed record CatalogEntry(Cli Cli, string Id, string Title, string? Prompt, string Cwd, DateTime LastActive)
{
    public string Project => SessionMonitor.ProjectName(Cwd);
}

// Every conversation you had with Claude, Codex or agy, by name, so one can be found and resumed.
// Logs run to gigabytes, so only their ends are read: the first prompt and folder sit near the
// start, the latest name near the end (Claude re-writes its title line as the session goes on).
// What was read is kept by file size and date, so after the first scan only changed logs are read.
// Headless runs (claude -p, codex exec, subagents) are left out: there's nothing to go back to.
sealed class SessionCatalog
{
    sealed record FileRead(long Length, long Ticks, CatalogEntry? Entry);

    readonly string claudeProjects, codexSessions, codexIndex, agyRoot, cachePath;
    readonly object gate = new();
    Dictionary<string, FileRead> files = new(StringComparer.OrdinalIgnoreCase);
    List<CatalogEntry> entries = new();
    DateTime scanned;

    public SessionCatalog(string home, string cacheDir)
    {
        claudeProjects = Path.Combine(home, ".claude", "projects");
        codexSessions = Path.Combine(home, ".codex", "sessions");
        codexIndex = Path.Combine(home, ".codex", "session_index.jsonl");
        agyRoot = Path.Combine(home, ".gemini", "antigravity-cli");
        cachePath = Path.Combine(cacheDir, "session-catalog.json");
        Load();
    }

    public IReadOnlyList<CatalogEntry> All { get { Refresh(); lock (gate) return entries; } }
    // what the last scan found, without scanning again (for when a stale answer is fine)
    public IReadOnlyList<CatalogEntry> Cached => entries;

    public CatalogEntry? Find(Cli cli, string id) => All.FirstOrDefault(e => e.Cli == cli && e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    // Every word has to appear in the name, the folder, the first prompt or the id; newest first.
    public List<CatalogEntry> Search(string? query, int limit = 60)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All
            .Where(e => words.All(w =>
                e.Title.Contains(w, StringComparison.OrdinalIgnoreCase) || e.Project.Contains(w, StringComparison.OrdinalIgnoreCase)
                || (e.Prompt?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) || e.Id.StartsWith(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => words.Length > 0 && e.Title.Contains(string.Join(' ', words), StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(e => e.LastActive)
            .Take(limit)
            .ToList();
    }

    // At most every 20 s; a scan after the first reads only logs that changed.
    public void Refresh(bool force = false)
    {
        lock (gate)
        {
            if (!force && DateTime.UtcNow - scanned < TimeSpan.FromSeconds(20)) return;
            var seen = new Dictionary<string, FileRead>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;

            void Visit(string path, Func<string, CatalogEntry?> read)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (files.TryGetValue(path, out var c) && c.Length == info.Length && c.Ticks == info.LastWriteTimeUtc.Ticks)
                    {
                        seen[path] = c.Entry is { } e && e.LastActive != info.LastWriteTimeUtc ? c with { Entry = e with { LastActive = info.LastWriteTimeUtc } } : c;
                        return;
                    }
                    var entry = read(path);
                    if (entry != null) entry = entry with { LastActive = info.LastWriteTimeUtc };
                    seen[path] = new FileRead(info.Length, info.LastWriteTimeUtc.Ticks, entry);
                    changed = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }

            if (Directory.Exists(claudeProjects))
                foreach (string dir in SafeDirs(claudeProjects))
                    foreach (string file in SafeFiles(dir, "*.jsonl")) Visit(file, ReadClaude);

            var codexNames = CodexNames();
            if (Directory.Exists(codexSessions))
                foreach (string file in SafeFiles(codexSessions, "rollout-*.jsonl", SearchOption.AllDirectories)) Visit(file, ReadCodex);

            changed |= seen.Count != files.Count;
            files = seen;
            var list = files.Values.Select(c => c.Entry).OfType<CatalogEntry>()
                .Select(e => e.Cli == Cli.Codex && codexNames.TryGetValue(e.Id, out var name) ? e with { Title = name } : e)
                .ToList();
            list.AddRange(ReadAgy());
            entries = list;
            scanned = DateTime.UtcNow;
            if (changed) Save();
        }
    }

    // ---- Claude ------------------------------------------------------------------------------

    static CatalogEntry? ReadClaude(string path)
    {
        string id = Path.GetFileNameWithoutExtension(path);
        string? cwd = null, entrypoint = null, prompt = null, custom = null, ai = null;

        void Line(string line, bool titlesOnly)
        {
            if (line.Contains("\"type\":\"custom-title\"") || line.Contains("\"type\":\"ai-title\""))
            {
                using var d = JsonDocument.Parse(line);
                if (Json.Str(d.RootElement, "customTitle") is { Length: > 0 } c) custom = c;
                if (Json.Str(d.RootElement, "aiTitle") is { Length: > 0 } a) ai = a;
                return;
            }
            if (titlesOnly || (cwd != null && entrypoint != null && prompt != null)) return;
            if (!line.Contains("\"cwd\"") && !line.Contains("\"type\":\"user\"")) return;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            cwd ??= Json.Str(root, "cwd");
            entrypoint ??= Json.Str(root, "entrypoint");
            if (prompt == null && Json.Str(root, "type") == "user" && !Json.Bool(root, "isMeta") && !Json.Bool(root, "isSidechain"))
            {
                var content = Json.Get(Json.Get(root, "message"), "content");
                string? text = content.ValueKind == JsonValueKind.String ? content.GetString()
                    : content.ValueKind == JsonValueKind.Array ? content.EnumerateArray().Select(b => Json.Str(b, "text")).FirstOrDefault(t => t != null) : null;
                if (text != null && !text.StartsWith('<') && !text.StartsWith("Caveat:")) prompt = Clip(text);
            }
        }

        foreach (string line in Head(path, 256 * 1024)) Safe(() => Line(line, false));
        if (entrypoint != null && entrypoint.StartsWith("sdk", StringComparison.Ordinal)) return null;  // claude -p, an SDK run
        if (cwd == null) return null;
        // the head holds the first title lines; the tail the latest name
        foreach (string line in Tail(path, 256 * 1024)) Safe(() => Line(line, true));
        string title = custom ?? ai ?? prompt ?? SessionMonitor.ProjectName(cwd);
        return new CatalogEntry(Cli.Claude, id, title, prompt, cwd, default);
    }

    // ---- Codex -------------------------------------------------------------------------------

    static CatalogEntry? ReadCodex(string path)
    {
        string? id = null, cwd = null, prompt = null;
        bool first = true;
        foreach (string line in Head(path, 512 * 1024))
        {
            if (first)
            {
                first = false;
                using var meta = JsonDocument.Parse(line);
                var p = Json.Get(meta.RootElement, "payload");
                if (Json.Str(meta.RootElement, "type") != "session_meta") return null;
                // the terminal UI only: `codex exec` runs and subagent threads have no conversation of yours
                if (Json.Str(p, "originator") != "codex-tui" || Json.Str(p, "parent_thread_id") != null
                    || Json.Get(p, "source").ValueKind == JsonValueKind.Object) return null;
                id = Json.Str(p, "id");
                cwd = Json.Str(p, "cwd");
                if (id == null || cwd == null) return null;
                continue;
            }
            if (!line.Contains("\"role\":\"user\"")) continue;
            Safe(() =>
            {
                using var d = JsonDocument.Parse(line);
                foreach (var part in Json.Get(Json.Get(d.RootElement, "payload"), "content").EnumerateArray())
                    if (Json.Str(part, "text") is { } t && !t.StartsWith('<') && !t.StartsWith("# AGENTS.md")) { prompt ??= Clip(t); break; }
            });
            if (prompt != null) break;
        }
        if (id == null || cwd == null) return null;
        return new CatalogEntry(Cli.Codex, id, prompt ?? SessionMonitor.ProjectName(cwd), prompt, cwd, default);
    }

    // session_index.jsonl: id -> thread name, a line per rename; the last one counts
    Dictionary<string, string> CodexNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(codexIndex)) return names;
            foreach (string line in Encoding.UTF8.GetString(Json.ReadShared(codexIndex)).Split('\n'))
                Safe(() =>
                {
                    if (line.Length < 2) return;
                    using var d = JsonDocument.Parse(line);
                    if (Json.Str(d.RootElement, "id") is { } id && Json.Str(d.RootElement, "thread_name") is { Length: > 0 } n) names[id] = n;
                });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return names;
    }

    // ---- agy ---------------------------------------------------------------------------------

    static readonly Regex AgyTitle = new(@"title:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);

    // history.jsonl has a line per prompt with its folder and conversation; annotations/<id>.pbtxt the title.
    List<CatalogEntry> ReadAgy()
    {
        var list = new List<CatalogEntry>();
        string history = Path.Combine(agyRoot, "history.jsonl");
        try
        {
            if (!File.Exists(history)) return list;
            var found = new Dictionary<string, (string Cwd, string? Prompt, DateTime Last)>();
            foreach (string line in Encoding.UTF8.GetString(Json.ReadShared(history)).Split('\n'))
                Safe(() =>
                {
                    if (line.Length < 2) return;
                    using var d = JsonDocument.Parse(line);
                    var r = d.RootElement;
                    if (Json.Str(r, "conversationId") is not { Length: > 0 } id || Json.Str(r, "workspace") is not { Length: > 0 } cwd) return;
                    var at = DateTimeOffset.FromUnixTimeMilliseconds(Json.Long(r, "timestamp")).UtcDateTime;
                    string? text = Json.Str(r, "type") == null ? Json.Str(r, "display") : null;
                    found[id] = found.TryGetValue(id, out var f) ? (f.Cwd, f.Prompt ?? Clip(text), at > f.Last ? at : f.Last) : (cwd, Clip(text), at);
                });
            foreach (var (id, f) in found)
            {
                if (!File.Exists(Path.Combine(agyRoot, "conversations", id + ".db"))) continue;
                string? title = null;
                string note = Path.Combine(agyRoot, "annotations", id + ".pbtxt");
                if (File.Exists(note) && AgyTitle.Match(Encoding.UTF8.GetString(Json.ReadShared(note))) is { Success: true } m)
                    title = AgyMonitor.Unescape(m.Groups[1].Value);
                list.Add(new CatalogEntry(Cli.Agy, id, title ?? f.Prompt ?? SessionMonitor.ProjectName(f.Cwd), f.Prompt, f.Cwd, f.Last));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return list;
    }

    // ---- files -------------------------------------------------------------------------------

    // whole lines from the first `bytes` of a file (the last, cut-off one dropped)
    static IEnumerable<string> Head(string path, int bytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[(int)Math.Min(bytes, fs.Length)];
        int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        var lines = Encoding.UTF8.GetString(buf, 0, n).Split('\n');
        return n == fs.Length ? lines : lines.Take(lines.Length - 1);
    }

    // whole lines from the last `bytes` (the first, cut-off one dropped)
    static IEnumerable<string> Tail(string path, int bytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length <= bytes) return Array.Empty<string>();  // Head already read all of it
        fs.Seek(-bytes, SeekOrigin.End);
        var buf = new byte[bytes];
        int n = fs.ReadAtLeast(buf, bytes, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buf, 0, n).Split('\n').Skip(1);
    }

    static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    static IEnumerable<string> SafeFiles(string dir, string pattern, SearchOption option = SearchOption.TopDirectoryOnly)
    {
        try { return Directory.GetFiles(dir, pattern, option); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    static void Safe(Action a)
    {
        try { a(); } catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { }
    }

    static string? Clip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string one = Regex.Replace(text, @"\s+", " ").Trim();
        return one.Length <= 140 ? one : one[..139] + "…";
    }

    // ---- cache -------------------------------------------------------------------------------

    void Load()
    {
        try
        {
            if (!File.Exists(cachePath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, FileRead>>(File.ReadAllText(cachePath));
            if (saved != null) files = new Dictionary<string, FileRead>(saved, StringComparer.OrdinalIgnoreCase);
            entries = files.Values.Select(c => c.Entry).OfType<CatalogEntry>().ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            File.WriteAllText(cachePath + ".tmp", JsonSerializer.Serialize(files));
            File.Move(cachePath + ".tmp", cachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { Log.Write("session catalog save: " + ex.Message); }
    }
}
