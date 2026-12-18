using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AIAnnounce.Remote;

namespace AIAnnounce;

// Model presets: type a preset's slash commands (/model fable, /effort high) into an idle Claude session.
sealed partial class OverlayForm
{
    readonly System.Collections.Generic.HashSet<int> switching = new();

    // Why a preset can't go into this session right now, or null when it can.
    string? CantSwitch(SessionView s) =>
        s.Source != Cli.Claude ? "Model presets are for Claude sessions."
        : IsPaused(s) ? "Press Play first; this session is paused."
        : closing.Contains(s.Pid) || restarting.Contains(s.Pid) ? "It's closing or restarting."
        : switching.Contains(s.Pid) ? "It's already switching."
        : s.State == SessionState.Waiting ? "It's waiting on a prompt in the terminal. Answer that first."
        : !s.TakesPrompt ? "It's working. Switch once it's idle, or stop it first."
        : null;

    // Throws RemoteRefusal with the reason it didn't go in.
    async Task SwitchModel(SessionView s, ModelPreset preset, string who)
    {
        if (CantSwitch(s) is string why) throw new RemoteRefusal(why);
        switching.Add(s.Pid);
        PublishRemote();
        try
        {
            SessionView? Live() => monitor?.Latest.Sessions.FirstOrDefault(x => SessionPause.Same(x, s));
            if (await ModelSwitch.Type(s, Live, preset) is string failed) throw new RemoteRefusal(failed);
            Log.Write($"{who}: {preset.Name} on {s.Title}");
        }
        finally
        {
            switching.Remove(s.Pid);
            PublishRemote();
        }
    }

    async void SwitchModelHere(SessionView s, ModelPreset preset)
    {
        try { await SwitchModel(s, preset, "here"); }
        catch (RemoteRefusal ex) { tray?.ShowBalloonTip(5000, $"Couldn't switch {s.Title} to {preset.Name}", ex.Message, ToolTipIcon.None); }
    }

    // "Model: Opus 5.5 · max" with a check on the active preset; greyed out with the reason while it can't switch.
    ToolStripMenuItem ModelMenu(SessionView s)
    {
        var presets = settings.Presets();
        string now = s.Model == null ? "" : ": " + s.Model + (s.Effort != null ? " · " + s.Effort : "");
        var menu = new ToolStripMenuItem("Model" + now);
        var active = ModelSwitch.Active(presets, s.Model, s.Effort);
        string? why = CantSwitch(s);
        foreach (var p in presets)
        {
            var preset = p;
            menu.DropDownItems.Add(new ToolStripMenuItem(p.Name, null, (_, _) => SwitchModelHere(s, preset))
            {
                Checked = ReferenceEquals(p, active), Enabled = why == null, ToolTipText = why ?? string.Join("\n", p.Commands),
            });
        }
        if (presets.Count > 0) menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add("Edit presets…", null, (_, _) => EditPresets());
        return menu;
    }

    void EditPresets()
    {
        using var form = new ModelPresetsForm(settings.Presets());
        if (form.ShowDialog() != DialogResult.OK || form.Result == null) return;
        settings.ModelPresets = form.Result;
        settings.Save();
        Log.Write($"model presets: {string.Join(", ", form.Result.Select(p => p.Name))}");
        PublishRemote();
    }
}
