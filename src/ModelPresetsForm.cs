using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AIAnnounce;

// Edits the model presets as text, one per line. Saving refuses a line it can't read and says which.
sealed class ModelPresetsForm : Form
{
    static readonly Color Back = Color.FromArgb(24, 24, 28), Field = Color.FromArgb(36, 36, 42), Dim = Color.FromArgb(170, 170, 182);

    public List<ModelPreset>? Result { get; private set; }

    public ModelPresetsForm(IEnumerable<ModelPreset> current)
    {
        Text = "Model presets · AI Announce";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = Color.FromArgb(230, 230, 236);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(620, 400);
        MinimumSize = new Size(480, 340);
        MinimizeBox = MaximizeBox = false;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception ex) when (ex is ArgumentException or IOException) { }
        HandleCreated += (_, _) =>
        {
            int dark = 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        };

        var help = new Label
        {
            Bounds = new Rectangle(16, 12, 588, 96), ForeColor = Dim, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text = "One preset per line: a name, a colon, then the commands to type, separated by semicolons.\n" +
                   "Picking a preset types each command into an idle Claude session, in order.\n" +
                   "The overlay, the chat window and the phone show these as buttons. The one whose /model " +
                   "(and /effort, once known) matches the session is highlighted.",
        };
        var box = new TextBox
        {
            Bounds = new Rectangle(16, 112, 588, 200), Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
            Font = new Font("Cascadia Mono", 10.5f), BackColor = Field, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Text = ModelSwitch.Format(current),
        };
        var error = new Label
        {
            Bounds = new Rectangle(16, 318, 588, 24), ForeColor = Color.FromArgb(240, 110, 100), AutoEllipsis = true,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
        };
        Button Flat(string text, int x, AnchorStyles anchor) => new()
        {
            Text = text, FlatStyle = FlatStyle.Flat, ForeColor = ForeColor, BackColor = Field, Bounds = new Rectangle(x, 352, 100, 32), Anchor = anchor,
        };
        var defaults = Flat("Defaults", 16, AnchorStyles.Bottom | AnchorStyles.Left);
        var save = Flat("Save", 398, AnchorStyles.Bottom | AnchorStyles.Right);
        var cancel = Flat("Cancel", 504, AnchorStyles.Bottom | AnchorStyles.Right);
        defaults.Click += (_, _) => { box.Text = ModelSwitch.Format(ModelSwitch.Defaults()); error.Text = ""; };
        save.Click += (_, _) =>
        {
            var (presets, problem) = ModelSwitch.Parse(box.Text);
            if (problem != null) { error.Text = problem; return; }
            Result = presets;
            DialogResult = DialogResult.OK;
        };
        cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { help, box, error, defaults, save, cancel });
    }
}
