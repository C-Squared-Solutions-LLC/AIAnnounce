using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AIAnnounce;

// A named set of slash commands typed into an idle Claude session, one after another:
// Fable = /model fable, /effort high. Kept in settings.json, edited from the overlay.
sealed class ModelPreset
{
    public string Name { get; set; } = "";
    public List<string> Commands { get; set; } = new();
}

static class ModelSwitch
{
    public const int MaxPresets = 8;
    const int MaxName = 24, MaxCommand = 200;

    public static List<ModelPreset> Defaults() => new()
    {
        new() { Name = "Fable", Commands = { "/model fable", "/effort high" } },
        new() { Name = "Opus", Commands = { "/model opus", "/effort max" } },
    };

    // One preset per line: "Fable: /model fable; /effort high".
    public static string Format(IEnumerable<ModelPreset> presets) =>
        string.Join(Environment.NewLine, presets.Select(p => $"{p.Name}: {string.Join("; ", p.Commands)}"));

    // The editor's text back into presets. Blank lines and lines starting with # are skipped.
    public static (List<ModelPreset> Presets, string? Error) Parse(string text)
    {
        var list = new List<ModelPreset>();
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            string where = $"Line {i + 1}";
            int colon = line.IndexOf(':');
            if (colon <= 0) return (list, $"{where}: write it as  Name: /command; /command");
            string name = line[..colon].Trim();
            if (name.Length > MaxName) return (list, $"{where}: keep the name to {MaxName} characters.");
            if (list.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return (list, $"{where}: there's already a preset called {name}.");
            var commands = line[(colon + 1)..].Split(';').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
            if (commands.Count == 0) return (list, $"{where}: {name} has no commands.");
            foreach (string c in commands)
            {
                if (!c.StartsWith('/') || c.Length < 2) return (list, $"{where}: \"{c}\" isn't a slash command. Each one starts with /.");
                if (c.Length > MaxCommand || c.Any(char.IsControl)) return (list, $"{where}: \"{c}\" is too long.");
            }
            list.Add(new ModelPreset { Name = name, Commands = commands });
            if (list.Count > MaxPresets) return (list, $"Up to {MaxPresets} presets.");
        }
        return (list, null);
    }

    // claude-opus-5-5 -> Opus 5.5, claude-sonnet-4-5-20250929 -> Sonnet 4.5. A name Claude already
    // printed ("Fable 5.2") is kept. Placeholders such as "<synthetic>" give null.
    public static string? DisplayName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || model.StartsWith('<')) return null;
        model = model.Trim();
        if (!model.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)) return model;
        string id = model[7..];
        int bracket = id.IndexOf('[');
        if (bracket >= 0) id = id[..bracket];
        var words = new List<string>();
        var numbers = new List<string>();
        foreach (string part in id.Split('-', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.All(char.IsDigit)) { if (part.Length < 8) numbers.Add(part); }  // 8 digits is a date
            else words.Add(char.ToUpperInvariant(part[0]) + part[1..]);
        }
        if (words.Count == 0) return model;
        return numbers.Count == 0 ? string.Join(" ", words) : string.Join(" ", words) + " " + string.Join(".", numbers);
    }

    // The argument of the first command that starts with this one: Arg(p, "/model") -> "fable".
    public static string? Arg(ModelPreset p, string command)
    {
        foreach (string c in p.Commands)
        {
            var parts = c.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Equals(command, StringComparison.OrdinalIgnoreCase)) return parts[1];
        }
        return null;
    }

    // The preset a session is on: its /model argument names the session's model, and its /effort
    // matches when the session's effort is known (it's only logged when /effort runs).
    public static ModelPreset? Active(IEnumerable<ModelPreset> presets, string? model, string? effort)
    {
        if (model == null) return null;
        string have = Squash(model);
        foreach (var p in presets)
        {
            if (Arg(p, "/model") is not string want || Squash(want) is not { Length: > 0 } w || !have.Contains(w, StringComparison.Ordinal)) continue;
            if (Arg(p, "/effort") is string e && effort != null && !e.Equals(effort, StringComparison.OrdinalIgnoreCase)) continue;
            return p;
        }
        return null;
    }

    // Types each command the way a prompt goes in, with a beat between so Claude is done with one
    // before the next arrives. Null when every command went in, otherwise why not.
    public static async Task<string?> Type(SessionView s, Func<SessionView?> live, ModelPreset preset)
    {
        for (int i = 0; i < preset.Commands.Count; i++)
        {
            string command = preset.Commands[i];
            if (i > 0) await Task.Delay(1200);
            bool ok = await Task.Run(() => ConsoleInput.SendSession(s, live, SessionPause.Prompt(s.Source, command)));
            if (!ok) return i == 0 ? "Couldn't reach that terminal." : $"Stopped before {command}: couldn't reach the terminal.";
        }
        return null;
    }

    // letters and digits only, lower case, without a leading "claude": "Opus 5.5" -> "opus55"
    static string Squash(string s)
    {
        var b = new StringBuilder();
        foreach (char c in s) if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c));
        string r = b.ToString();
        return r.StartsWith("claude", StringComparison.Ordinal) ? r[6..] : r;
    }
}
