using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIAnnounce.Remote;

// Reads the dialog a terminal is showing (a question, a permission prompt, an MCP form) off its
// screen, so the phone can show the options and where the cursor is, and pick one reliably.
//
// Claude draws its input area between two horizontal rules; a dialog replaces the prompt there:
//   ──────────────────────────
//     Ask · Creator
//     │ Do you approve the page design?
//       1. Approve (Recommended)
//          Ship it as designed.
//     ❯ 2. Change the colours
//
//     ↑/↓ to navigate · enter to submit
//   ──────────────── my-session ─
static class DialogScreen
{
    public sealed record Option(int Number, string Label, string Description, bool Selected);

    public sealed record Dialog(IReadOnlyList<string> Lines, string Text, IReadOnlyList<Option> Options, string? Hint)
    {
        public Option? Selected => Options.FirstOrDefault(o => o.Selected);
    }

    static readonly Regex OptionLine = new(@"^(?<indent>\s*)(?<mark>[❯›>]\s*)?(?<n>\d{1,2})[.)]\s+(?<label>\S.*)$", RegexOptions.Compiled);

    public static Dialog Parse(string screen)
    {
        var all = screen.Replace("\r", "").Split('\n').Select(l => StripBox(l.TrimEnd())).ToList();
        int end = all.FindLastIndex(IsRule);
        int start = end > 0 ? all.FindLastIndex(end - 1, IsRule) : -1;
        List<string> region =
            start >= 0 && end - start > 1 ? all.GetRange(start + 1, end - start - 1)
            : end >= 0 && end < all.Count - 1 ? all.Skip(end + 1).ToList()
            : all.Skip(Math.Max(0, all.Count - 30)).ToList();
        while (region.Count > 0 && region[0].Trim().Length == 0) region.RemoveAt(0);
        while (region.Count > 0 && region[^1].Trim().Length == 0) region.RemoveAt(region.Count - 1);
        if (region.Count > 80) region = region.Skip(region.Count - 80).ToList();
        int indent = region.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        var lines = region.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()).ToList();

        var text = new List<string>();
        var options = new List<Option>();
        var hint = new List<string>();
        int? descIndent = null;
        var desc = new StringBuilder();
        bool afterOptions = false, gap = false;

        void Close()
        {
            if (options.Count > 0 && desc.Length > 0) options[^1] = options[^1] with { Description = desc.ToString() };
            desc.Clear();
        }

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            // a quoted question ("│ text") is never an option, even when it starts with "1."
            bool quoted = trimmed.StartsWith('│') || trimmed.StartsWith('┃');
            var m = quoted ? Match.Empty : OptionLine.Match(line);
            if (m.Success && (options.Count == 0 || int.Parse(m.Groups["n"].Value) == options[^1].Number + 1))
            {
                Close();
                options.Add(new Option(int.Parse(m.Groups["n"].Value), m.Groups["label"].Value.Trim(), "", m.Groups["mark"].Success));
                descIndent = null;
                afterOptions = true;
                gap = false;
                continue;
            }
            if (trimmed.Length == 0)
            {
                if (afterOptions) { Close(); gap = true; }
                else if (text.Count > 0 && text[^1].Length > 0) text.Add("");
                continue;
            }
            if (!afterOptions)
            {
                string t = quoted ? trimmed[1..].Trim() : trimmed;
                // terminal wrapping splits sentences; a blank line marks a real paragraph break
                if (text.Count > 0 && text[^1].Length > 0) text[^1] += " " + t;
                else text.Add(t);
                continue;
            }
            int lineIndent = line.Length - line.TrimStart().Length;
            if (!gap && (descIndent == null ? lineIndent > 0 : lineIndent >= descIndent))
            {
                descIndent ??= lineIndent;
                if (desc.Length > 0) desc.Append(' ');
                desc.Append(trimmed);
                continue;
            }
            Close();
            hint.Add(trimmed);
        }
        Close();
        // a lone "1." in prose isn't a menu
        if (options.Count < 2) { text.AddRange(options.Select(o => $"{o.Number}. {o.Label}")); options.Clear(); }
        while (text.Count > 0 && text[^1].Length == 0) text.RemoveAt(text.Count - 1);
        return new Dialog(lines, string.Join("\n", text).Trim(), options, hint.Count > 0 ? string.Join(" ", hint) : null);
    }

    static bool IsRule(string line)
    {
        string t = line.Trim();
        return t.Length >= 20 && t.Count(c => c is '─' or '━' or '═') >= t.Length * 0.7;
    }

    // Older Claude versions box their dialogs: keep what's inside "│ … │".
    static string StripBox(string line)
    {
        string t = line.TrimStart();
        if (t.Length >= 2 && t[0] == '│' && t[^1] == '│') return " " + t[1..^1].TrimEnd();
        if (t.Length >= 2 && t[0] is '╭' or '╰' && t[^1] is '╮' or '╯') return new string('─', t.Length);
        return line;
    }

    public static JsonObject ToJson(Dialog d, IEnumerable<JsonObject> media)
    {
        var o = new JsonObject
        {
            ["lines"] = new JsonArray(d.Lines.Select(l => (JsonNode)l).ToArray()),
            ["text"] = d.Text,
            ["options"] = new JsonArray(d.Options.Select(x => (JsonNode)new JsonObject
            {
                ["n"] = x.Number, ["label"] = x.Label, ["description"] = x.Description, ["selected"] = x.Selected,
            }).ToArray()),
            ["media"] = new JsonArray(media.Select(m => (JsonNode)m).ToArray()),
        };
        if (d.Hint != null) o["hint"] = d.Hint;
        return o;
    }
}
