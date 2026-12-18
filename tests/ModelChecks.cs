using System.Text.Json;
using AIAnnounce;

// Model presets: the editor's text format, Claude's model names, which preset a session is on,
// and the model and effort read back from a conversation log.
static class ModelChecks
{
    public static void Run(Action<bool, string> check, string dir)
    {
        var defaults = ModelSwitch.Defaults();
        var (round, error) = ModelSwitch.Parse(ModelSwitch.Format(defaults));
        check(error == null && round.Count == 2 && round[0].Name == "Fable" && round[1].Commands.SequenceEqual(new[] { "/model opus", "/effort max" }),
            "presets: the default text reads back as the same presets");
        var (mine, e2) = ModelSwitch.Parse("# mine\n\n  Fast : /model sonnet ;/effort low; \r\nDeep: /model opus");
        check(e2 == null && mine.Count == 2 && mine[0].Name == "Fast" && mine[0].Commands.SequenceEqual(new[] { "/model sonnet", "/effort low" }),
            "presets: comments, blank lines, spaces and a trailing semicolon are fine");
        check(ModelSwitch.Parse("Fable /model fable").Error?.StartsWith("Line 1") == true, "presets: a line without a colon is refused");
        check(ModelSwitch.Parse("A: model fable").Error?.Contains("slash command") == true, "presets: a command without / is refused");
        check(ModelSwitch.Parse("A: /model a\na: /model b").Error?.Contains("already") == true, "presets: two presets can't share a name");
        check(ModelSwitch.Parse("A:  ; ").Error?.Contains("no commands") == true, "presets: a preset needs a command");

        check(ModelSwitch.DisplayName("claude-opus-5-5") == "Opus 5.5" && ModelSwitch.DisplayName("claude-fable-5-2") == "Fable 5.2"
              && ModelSwitch.DisplayName("claude-sonnet-4-5-20250929") == "Sonnet 4.5" && ModelSwitch.DisplayName("claude-3-5-haiku-20241022") == "Haiku 3.5"
              && ModelSwitch.DisplayName("claude-opus-5-5[1m]") == "Opus 5.5" && ModelSwitch.DisplayName("Fable 5.2") == "Fable 5.2"
              && ModelSwitch.DisplayName("<synthetic>") == null && ModelSwitch.DisplayName(null) == null,
            "presets: model ids read as names, dates and context tags dropped, placeholders skipped");

        check(ModelSwitch.Active(defaults, "Opus 5.5", null)?.Name == "Opus", "presets: an Opus session with unknown effort is on Opus");
        check(ModelSwitch.Active(defaults, "Fable 5.2", "high")?.Name == "Fable", "presets: Fable at high is on Fable");
        check(ModelSwitch.Active(defaults, "Opus 5.5", "high") == null, "presets: Opus at high matches neither preset");
        check(ModelSwitch.Active(defaults, "Sonnet 4.5", null) == null && ModelSwitch.Active(defaults, null, "max") == null,
            "presets: another model, or no model yet, lights nothing");
        var two = ModelSwitch.Parse("Opus fast: /model opus; /effort low\nOpus deep: /model claude-opus-5-5; /effort max").Presets;
        check(ModelSwitch.Active(two, "Opus 5.5", "max")?.Name == "Opus deep", "presets: effort picks between presets on the same model, and full ids match");

        // the log: replies carry the model; /model and /effort leave their output as a user line
        string cwd = Path.Combine(dir, "model-project");
        string projects = Path.Combine(dir, "model-projects");
        string slug = System.Text.RegularExpressions.Regex.Replace(cwd, "[^A-Za-z0-9]", "-");
        Directory.CreateDirectory(Path.Combine(projects, slug));
        string file = Path.Combine(projects, slug, "s-model.jsonl");
        static string Reply(string model, bool side = false) => JsonSerializer.Serialize(new
        {
            type = "assistant", isSidechain = side, timestamp = "2026-01-01T10:00:00Z",
            message = new { model, role = "assistant", content = new[] { new { type = "text", text = "ok" } } },
        });
        static string Said(string text) => JsonSerializer.Serialize(new { type = "user", timestamp = "2026-01-01T10:00:01Z", message = new { role = "user", content = text } });
        File.WriteAllLines(file, new[] { Reply("claude-fable-5-2"), Reply("claude-haiku-4-5", side: true) });
        var t = new TranscriptTracker(projects, "s-model", cwd);
        t.Update();
        check(t.Model == "Fable 5.2" && t.Effort == null, "presets: the model comes from the replies, not a subagent's");
        File.AppendAllLines(file, new[]
        {
            Said("<command-name>/model</command-name>\n<command-args>opus</command-args>"),
            Said("<local-command-stdout>Set model to `Opus 5.5` and saved as your default for new sessions</local-command-stdout>"),
            Said("<local-command-stdout>Set effort level to max (this session only): Maximum capability</local-command-stdout>"),
        });
        t.Update();
        check(t.Model == "Opus 5.5" && t.Effort == "max", "presets: /model and /effort show before the next reply");
        check(t.LastText == "ok", "presets: their output isn't taken for something Claude said");
    }
}
