using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIAnnounce.Remote;

// Media a chat page pointed at, by an id the phone can't guess. Only what a transcript referenced
// and this PC handed out can be fetched: never an arbitrary path.
sealed class MediaStore
{
    sealed record Entry(string? File, string? Transcript, long Offset, int Index, string Mime);

    readonly Dictionary<string, Entry> byId = new();
    readonly Dictionary<string, string> idByKey = new();
    readonly Queue<string> order = new();
    const int Max = 20000;

    static readonly Dictionary<string, (string Kind, string Mime)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = ("image", "image/png"), [".jpg"] = ("image", "image/jpeg"), [".jpeg"] = ("image", "image/jpeg"),
        [".gif"] = ("image", "image/gif"), [".webp"] = ("image", "image/webp"), [".bmp"] = ("image", "image/bmp"),
        [".mp4"] = ("video", "video/mp4"), [".m4v"] = ("video", "video/mp4"), [".webm"] = ("video", "video/webm"),
        [".mov"] = ("video", "video/quicktime"), [".mkv"] = ("video", "video/x-matroska"),
    };

    public static (string Kind, string Mime)? TypeOf(string path) =>
        Types.TryGetValue(System.IO.Path.GetExtension(path), out var t) ? t : null;

    public string AddFile(string path, string mime) => Add("f|" + path.ToUpperInvariant(), new Entry(path, null, 0, 0, mime));
    public string AddInline(string transcript, long offset, int index, string mime) =>
        Add($"i|{transcript.ToUpperInvariant()}|{offset}|{index}", new Entry(null, transcript, offset, index, mime));

    string Add(string key, Entry entry)
    {
        lock (byId)
        {
            if (idByKey.TryGetValue(key, out string? id)) return id;
            id = RemoteDevices.Random(16);
            byId[id] = entry;
            idByKey[key] = id;
            order.Enqueue(key);
            while (order.Count > Max)
            {
                string old = order.Dequeue();
                if (idByKey.Remove(old, out string? oldId)) byId.Remove(oldId);
            }
            return id;
        }
    }

    public (Stream Stream, string Mime)? Open(string id)
    {
        Entry? entry;
        lock (byId) byId.TryGetValue(id, out entry);
        if (entry == null) return null;
        try
        {
            if (entry.File != null)
                return File.Exists(entry.File)
                    ? (new FileStream(entry.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), entry.Mime)
                    : null;
            byte[]? line = ChatReader.LineAt(entry.Transcript!, entry.Offset);
            if (line == null) return null;
            using var doc = JsonDocument.Parse(line);
            var images = new List<(string Mime, string Data)>();
            ChatReader.InlineImages(doc.RootElement, images);
            if (entry.Index >= images.Count) return null;
            return (new MemoryStream(Convert.FromBase64String(images[entry.Index].Data)), images[entry.Index].Mime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            return null;
        }
    }
}

// Pages through a session's conversation newest-first, for the phone's chat view.
static class ChatReader
{
    public const int PageMessages = 60;
    const long PageBytes = 32L << 20;
    const int ClipTool = 600, ClipResult = 2000, ClipText = 40000;

    sealed class Builder
    {
        public readonly List<JsonObject> Messages = new();
        public required MediaStore Media;
        public required string Cwd;
        public required string Transcript;
        public long Offset;
        int n;

        public JsonObject Add(string role, DateTime? at, string? text, string? tool = null, bool error = false)
        {
            var m = new JsonObject { ["id"] = $"{Offset}-{n++}", ["role"] = role };
            if (at is DateTime t) m["at"] = t.ToString("o");
            if (!string.IsNullOrEmpty(text)) m["text"] = text;
            if (tool != null) m["tool"] = tool;
            if (error) m["error"] = true;
            Messages.Add(m);
            return m;
        }

        public void Files(JsonObject message, string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (string path in MediaPaths(text, Cwd).Take(12))
            {
                var type = MediaStore.TypeOf(path)!.Value;
                Attach(message, type.Kind, Path.GetFileName(path), Media.AddFile(path, type.Mime), type.Mime);
            }
        }

        public void Inline(JsonObject message, int index, string mime) =>
            Attach(message, "image", $"image {index + 1}", Media.AddInline(Transcript, Offset, index, mime), mime);

        static void Attach(JsonObject message, string kind, string name, string id, string mime)
        {
            if (message["media"] is not JsonArray list) message["media"] = list = new JsonArray();
            if (list.Any(x => x?["ref"]?.GetValue<string>() == id)) return;
            list.Add(new JsonObject { ["kind"] = kind, ["name"] = name, ["ref"] = id, ["mime"] = mime });
        }
    }

    public static JsonObject Page(SessionView s, long? before, MediaStore media)
    {
        if (s.TranscriptPath == null || !File.Exists(s.TranscriptPath))
            return new JsonObject { ["messages"] = new JsonArray(), ["before"] = null, ["note"] = "No conversation file found for this session yet." };
        return s.Source == Cli.Agy ? AgyPage(s, before, media) : JsonlPage(s, before, media);
    }

    static JsonObject JsonlPage(SessionView s, long? before, MediaStore media)
    {
        string path = s.TranscriptPath!;
        var collected = new List<JsonObject>();
        long end = before ?? long.MaxValue, budget = PageBytes;
        long? cursor = null;
        while (collected.Count < PageMessages && budget > 0)
        {
            var lines = LinesBefore(path, end, 300, budget);
            if (lines.Count == 0) { cursor = null; break; }
            var batch = new List<JsonObject>();
            foreach (var (offset, line) in lines)
            {
                budget -= line.Length;
                var b = new Builder { Media = media, Cwd = s.Cwd, Transcript = path, Offset = offset };
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (s.Source == Cli.Codex) CodexLine(doc.RootElement, b);
                    else ClaudeLine(doc.RootElement, b);
                }
                catch (JsonException) { }
                batch.AddRange(b.Messages);
            }
            collected.InsertRange(0, batch);
            end = lines[0].Offset;
            cursor = end > 0 ? end : null;
            if (end <= 0) break;
        }
        // keep about the newest PageMessages, whole lines only: the next page starts before the
        // oldest line kept, so a line split here would lose its earlier messages
        static long LineOf(JsonObject m) => long.Parse(m["id"]!.GetValue<string>().Split('-')[0]);
        if (collected.Count > PageMessages)
        {
            long cut = LineOf(collected[collected.Count - PageMessages]);
            collected = collected.Where(m => LineOf(m) >= cut).ToList();
            cursor = cut > 0 ? cut : null;
        }
        var array = new JsonArray();
        foreach (var m in collected) array.Add(m);
        return new JsonObject { ["messages"] = array, ["before"] = cursor };
    }

    // ---- Claude -----------------------------------------------------------------------------

    static void ClaudeLine(JsonElement root, Builder b)
    {
        string? type = Json.Str(root, "type");
        if (type is not ("user" or "assistant") || Json.Bool(root, "isSidechain") || Json.Bool(root, "isMeta")) return;
        DateTime at = Json.Timestamp(root);
        var content = Json.Get(Json.Get(root, "message"), "content");
        if (content.ValueKind == JsonValueKind.String)
        {
            string text = content.GetString() ?? "";
            if (type == "user" && SkipUserText(text)) return;
            var m = b.Add(type, at, Clip(text, ClipText));
            b.Files(m, text);
            return;
        }
        if (content.ValueKind != JsonValueKind.Array) return;
        int images = 0;
        foreach (var block in content.EnumerateArray())
        {
            switch (Json.Str(block, "type"))
            {
                case "text":
                    string text = Json.Str(block, "text") ?? "";
                    if (type == "user" && SkipUserText(text)) break;
                    if (text.Trim().Length == 0) break;
                    var m = b.Add(text.StartsWith("[Request interrupted", StringComparison.Ordinal) ? "system" : type, at, Clip(text, ClipText));
                    b.Files(m, text);
                    break;
                case "image":
                    if (IsBase64Image(block, out string mime)) b.Inline(b.Add(type, at, null), images++, mime);
                    break;
                case "tool_use":
                    string name = Json.Str(block, "name") ?? "tool";
                    var input = Json.Get(block, "input");
                    var call = b.Add("tool", at, Clip(ToolText.Summarize(name, input), ClipTool), ToolText.PrettyName(name));
                    if (input.ValueKind != JsonValueKind.Undefined) b.Files(call, input.GetRawText());
                    break;
                case "tool_result":
                    var result = b.Add("result", at, null, error: Json.Bool(block, "is_error"));
                    var inner = Json.Get(block, "content");
                    var parts = new List<string>();
                    if (inner.ValueKind == JsonValueKind.String) parts.Add(inner.GetString() ?? "");
                    else if (inner.ValueKind == JsonValueKind.Array)
                        foreach (var item in inner.EnumerateArray())
                        {
                            if (Json.Str(item, "type") == "text") parts.Add(Json.Str(item, "text") ?? "");
                            else if (IsBase64Image(item, out string m2)) b.Inline(result, images++, m2);
                        }
                    string output = string.Join("\n", parts);
                    if (output.Length > 0) result["text"] = Clip(output, ClipResult);
                    b.Files(result, output);
                    if (result["text"] == null && result["media"] == null) result["text"] = "(no output)";
                    break;
            }
        }
    }

    static bool SkipUserText(string text)
    {
        string t = text.TrimStart();
        return t.StartsWith("<command-", StringComparison.Ordinal) || t.StartsWith("<local-command", StringComparison.Ordinal)
            || t.StartsWith("<system-reminder>", StringComparison.Ordinal) || t.StartsWith("Caveat:", StringComparison.Ordinal);
    }

    // ---- Codex ------------------------------------------------------------------------------

    static void CodexLine(JsonElement root, Builder b)
    {
        if (Json.Str(root, "type") != "response_item") return;
        var p = Json.Get(root, "payload");
        DateTime at = Json.Timestamp(root);
        switch (Json.Str(p, "type"))
        {
            case "message":
                string? role = Json.Str(p, "role");
                if (role is not ("user" or "assistant")) return;
                int images = 0;
                var content = Json.Get(p, "content");
                if (content.ValueKind != JsonValueKind.Array) return;
                foreach (var c in content.EnumerateArray())
                {
                    string? ct = Json.Str(c, "type");
                    if (ct is "input_text" or "output_text" or "text")
                    {
                        string text = Json.Str(c, "text") ?? "";
                        string t = text.TrimStart();
                        if (role == "user" && (t.StartsWith('<') || t.StartsWith("# AGENTS.md", StringComparison.Ordinal))) continue;
                        if (t.Length == 0) continue;
                        var m = b.Add(role, at, Clip(text, ClipText));
                        b.Files(m, text);
                    }
                    else if (ct == "input_image" && Json.Str(c, "image_url") is string url && DataUrl(url, out string mime, out _))
                        b.Inline(b.Add(role, at, null), images++, mime);
                }
                break;
            case "function_call" or "custom_tool_call":
                string name = Json.Str(p, "name") ?? "tool";
                string args = Json.Str(p, "arguments") ?? Json.Str(p, "input") ?? "";
                string summary = args;
                try
                {
                    using var doc = JsonDocument.Parse(args);
                    var cmd = Json.Get(doc.RootElement, "cmd");
                    if (cmd.ValueKind == JsonValueKind.Undefined) cmd = Json.Get(doc.RootElement, "command");
                    summary = cmd.ValueKind == JsonValueKind.String ? cmd.GetString()! :
                              cmd.ValueKind == JsonValueKind.Array ? string.Join(" ", cmd.EnumerateArray().Select(x => x.ToString())) : args;
                }
                catch (JsonException) { }
                var call = b.Add("tool", at, Clip(summary, ClipTool), name);
                b.Files(call, args);
                break;
            case "function_call_output" or "custom_tool_call_output":
                var output = Json.Get(p, "output");
                string text2 = output.ValueKind == JsonValueKind.String ? output.GetString() ?? "" : output.ValueKind == JsonValueKind.Undefined ? "" : output.GetRawText();
                var result = b.Add("result", at, Clip(text2.Length > 0 ? text2 : "(no output)", ClipResult));
                b.Files(result, text2);
                break;
        }
    }

    // ---- agy --------------------------------------------------------------------------------

    static JsonObject AgyPage(SessionView s, long? before, MediaStore media)
    {
        var steps = new List<(long Idx, long Type, byte[] Payload)>();
        using (var db = SqliteDb.OpenReadOnly(s.TranscriptPath!))
        {
            if (db == null) return new JsonObject { ["messages"] = new JsonArray(), ["before"] = null, ["note"] = "agy's conversation store is busy; try again." };
            db.Query("select idx, step_type, substr(step_payload, 1, 262144) from steps where idx < ?1 order by idx desc limit 120",
                r => steps.Add((r.Int(0), r.Int(1), r.Blob(2))), before ?? long.MaxValue);
        }
        steps.Reverse();
        var array = new JsonArray();
        foreach (var (idx, type, payload) in steps)
        {
            var b = new Builder { Media = media, Cwd = s.Cwd, Transcript = s.TranscriptPath!, Offset = idx };
            if (type == AgyConversation.PlannerResponse)
            {
                string? text = Proto.Text(payload, 20, 1);
                if (!string.IsNullOrWhiteSpace(text)) b.Files(b.Add("assistant", null, Clip(text, ClipText)), text);
            }
            else if (type == AgyConversation.UserInput)
            {
                var strings = new List<string>();
                Proto.Strings(payload, strings, 0);
                string? text = strings.Where(x => x.Length > 0 && !x.StartsWith("file:", StringComparison.Ordinal)).OrderByDescending(x => x.Length).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(text)) b.Files(b.Add("user", null, Clip(text, ClipText)), text);
            }
            else if (Proto.TryField(payload, out var call, 5, 4))
            {
                string name = Proto.Text(call, 2) ?? "tool";
                string args = Proto.Text(call, 3) ?? "";
                b.Files(b.Add("tool", null, Clip(args, ClipTool), name), args);
            }
            foreach (var m in b.Messages) array.Add(m);
        }
        long? cursor = steps.Count == 120 ? steps[0].Idx : null;
        return new JsonObject { ["messages"] = array, ["before"] = cursor };
    }

    // ---- helpers ----------------------------------------------------------------------------

    static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    static bool IsBase64Image(JsonElement e, out string mime)
    {
        mime = "image/png";
        if (Json.Str(e, "type") != "image") return false;
        var source = Json.Get(e, "source");
        if (Json.Str(source, "type") != "base64" || Json.Str(source, "data") == null) return false;
        mime = Json.Str(source, "media_type") ?? "image/png";
        return mime.StartsWith("image/", StringComparison.Ordinal);
    }

    static bool DataUrl(string url, out string mime, out string data)
    {
        mime = "image/png";
        data = "";
        if (!url.StartsWith("data:image/", StringComparison.Ordinal)) return false;
        int comma = url.IndexOf(',');
        int semi = url.IndexOf(';');
        if (comma < 0 || semi < 0 || semi > comma || !url.AsSpan(semi, comma - semi).Contains("base64".AsSpan(), StringComparison.Ordinal)) return false;
        mime = url[5..semi];
        data = url[(comma + 1)..];
        return true;
    }

    // Every inline image in a transcript line, in document order: what the media ids index into.
    internal static void InlineImages(JsonElement e, List<(string Mime, string Data)> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (IsBase64Image(e, out string mime)) { into.Add((mime, Json.Str(Json.Get(e, "source"), "data")!)); return; }
                if (Json.Str(e, "type") == "input_image" && Json.Str(e, "image_url") is string url && DataUrl(url, out string m2, out string data))
                {
                    into.Add((m2, data));
                    return;
                }
                foreach (var p in e.EnumerateObject()) InlineImages(p.Value, into);
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray()) InlineImages(item, into);
                break;
        }
    }

    // A folder name can't hold a separator, so a path splits into folders one way only; when a folder
    // name could, a long path-like line with no picture at its end took exponential time.
    static readonly Regex PathPattern = new(
        @"(?:[A-Za-z]:[\\/]|/[a-zA-Z]/|\\\\|~[\\/])?(?:[^\s""'<>|*?\r\n`(){}\[\],;:/\\]+[\\/])*[^\s""'<>|*?\r\n`(){}\[\],;:/\\]+\.(?:png|jpe?g|gif|webp|bmp|mp4|m4v|webm|mov|mkv)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    // File paths to images and videos mentioned in text that exist on this PC: absolute, Git Bash
    // style (/c/Users/...), ~-relative, or relative to the session's folder. JSON-escaped
    // backslashes are undone first.
    internal static IEnumerable<string> MediaPaths(string text, string cwd)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Matches() finds them lazily, as they're walked: walk them all here, inside the catch
        List<string> found;
        try { found = PathPattern.Matches(text.Replace(@"\\", @"\")).Select(m => m.Value).ToList(); }
        catch (RegexMatchTimeoutException) { yield break; }
        foreach (string value in found)
        {
            string raw = value.TrimEnd('.');
            string? full = Resolve(raw, cwd);
            if (full == null || !seen.Add(full)) continue;
            bool exists;
            try { exists = File.Exists(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { exists = false; }
            if (exists) yield return full;
        }
    }

    static string? Resolve(string raw, string cwd)
    {
        try
        {
            if (raw.Length >= 3 && raw[0] == '/' && char.IsLetter(raw[1]) && raw[2] == '/') raw = raw[1] + ":" + raw[2..];
            else if (raw.StartsWith("~/", StringComparison.Ordinal) || raw.StartsWith(@"~\", StringComparison.Ordinal))
                raw = Path.Combine(UserPaths.Home, raw[2..]);
            if (raw.StartsWith('/')) return null;  // a Unix path this PC can't have
            string full = Path.IsPathFullyQualified(raw) ? raw : string.IsNullOrEmpty(cwd) ? "" : Path.Combine(cwd, raw);
            return full.Length == 0 ? null : Path.GetFullPath(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // ---- reading lines backwards --------------------------------------------------------------

    internal static List<(long Offset, byte[] Line)> LinesBefore(string path, long end, int maxLines, long maxBytes)
    {
        var lines = new List<(long, byte[])>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (end > fs.Length) end = fs.Length;
        var chunk = new byte[256 * 1024];
        var carry = new List<byte[]>();  // pieces of the line being assembled, newest piece first
        long pos = end, used = 0;
        bool done = false;
        while (pos > 0 && !done)
        {
            int size = (int)Math.Min(chunk.Length, pos);
            pos -= size;
            fs.Position = pos;
            fs.ReadExactly(chunk, 0, size);
            int segmentEnd = size;
            for (int i = size - 1; i >= 0; i--)
            {
                if (chunk[i] != '\n') continue;
                byte[] line = Join(chunk.AsSpan(i + 1, segmentEnd - (i + 1)), carry);
                carry.Clear();
                segmentEnd = i;
                if (line.Length > 0 && !(line.Length == 1 && line[0] == '\r'))
                {
                    lines.Add((pos + i + 1, line));
                    used += line.Length;
                    if (lines.Count >= maxLines || used >= maxBytes) { done = true; break; }
                }
            }
            if (!done && segmentEnd > 0) carry.Insert(0, chunk.AsSpan(0, segmentEnd).ToArray());
        }
        if (!done && carry.Count > 0)
        {
            byte[] first = Join(ReadOnlySpan<byte>.Empty, carry);
            if (first.Length > 0) lines.Add((0, first));
        }
        lines.Reverse();
        return lines;
    }

    static byte[] Join(ReadOnlySpan<byte> head, List<byte[]> rest)
    {
        var all = new byte[head.Length + rest.Sum(r => r.Length)];
        head.CopyTo(all);
        int at = head.Length;
        foreach (var piece in rest)
        {
            piece.CopyTo(all, at);
            at += piece.Length;
        }
        return all;
    }

    // The single line starting at offset (an inline image's home).
    internal static byte[]? LineAt(string path, long offset)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset < 0 || offset >= fs.Length) return null;
        fs.Position = offset;
        using var ms = new MemoryStream();
        var buffer = new byte[256 * 1024];
        while (true)
        {
            int n = fs.Read(buffer, 0, buffer.Length);
            if (n <= 0) break;
            int nl = Array.IndexOf(buffer, (byte)'\n', 0, n);
            if (nl >= 0) { ms.Write(buffer, 0, nl); break; }
            ms.Write(buffer, 0, n);
            if (ms.Length > (64L << 20)) return null;
        }
        return ms.ToArray();
    }
}
