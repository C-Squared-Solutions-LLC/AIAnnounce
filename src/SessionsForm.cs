using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIAnnounce;

// Start a new Claude, Codex or agy session in a project folder (an existing one or a new one), or
// find a past session by name and bring it back.
sealed class SessionsForm : Form
{
    readonly Func<string> root;
    readonly Func<List<(string Name, DateTime LastUsed)>> folders;
    readonly Func<string, List<CatalogEntry>> search;
    readonly Func<CatalogEntry, SessionView?> running;
    readonly Action<Cli, string, bool> start;
    readonly Action<CatalogEntry> resume;
    readonly Action<SessionView> focus;

    readonly RadioButton claude, codex, agy;
    readonly ComboBox folder;
    readonly Label rootLabel, folderNote, startNote, findNote;
    readonly Button startButton, openButton;
    readonly TextBox query;
    readonly ListView results;
    readonly System.Windows.Forms.Timer debounce = new() { Interval = 300 };
    List<(string Name, DateTime LastUsed)> known = new();
    int searchSeq;

    static readonly Color Back = Color.FromArgb(24, 24, 28), Field = Color.FromArgb(36, 36, 42), Dim = Color.FromArgb(170, 170, 182);

    public SessionsForm(Func<string> root, Action<string> setRoot, Func<List<(string, DateTime)>> folders,
        Func<string, List<CatalogEntry>> search, Func<CatalogEntry, SessionView?> running,
        Action<Cli, string, bool> start, Action<CatalogEntry> resume, Action<SessionView> focus)
    {
        this.root = root; this.folders = folders; this.search = search; this.running = running;
        this.start = start; this.resume = resume; this.focus = focus;

        Text = "Sessions · AI Announce";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = Color.FromArgb(230, 230, 236);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 640);
        MinimumSize = new Size(620, 520);
        KeyPreview = true;

        Label Heading(string text, int y) => new() { Text = text, Font = new Font("Segoe UI Semibold", 12f), Bounds = new Rectangle(20, y, 600, 26) };
        Button Flat(string text) => new() { Text = text, FlatStyle = FlatStyle.Flat, ForeColor = ForeColor, BackColor = Field };

        // ---- new session ----
        var newHeading = Heading("Start a new session", 14);
        rootLabel = new Label { Bounds = new Rectangle(20, 42, 560, 22), ForeColor = Dim, AutoEllipsis = true, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        var change = new LinkLabel { Text = "Change…", Bounds = new Rectangle(660, 42, 80, 22), LinkColor = Color.FromArgb(128, 201, 235), Anchor = AnchorStyles.Top | AnchorStyles.Right, TextAlign = ContentAlignment.TopRight };
        change.LinkClicked += (_, _) =>
        {
            using var pick = new FolderBrowserDialog { Description = "Where your project folders live", SelectedPath = root(), UseDescriptionForTitle = true };
            if (pick.ShowDialog(this) != DialogResult.OK) return;
            setRoot(pick.SelectedPath);
            LoadFolders();
        };

        claude = new RadioButton { Text = "Claude", Checked = true, Bounds = new Rectangle(20, 70, 90, 26) };
        codex = new RadioButton { Text = "Codex", Bounds = new Rectangle(114, 70, 90, 26) };
        agy = new RadioButton { Text = "Gemini (agy)", Bounds = new Rectangle(208, 70, 130, 26) };

        folder = new ComboBox
        {
            Bounds = new Rectangle(20, 104, 560, 28), DropDownStyle = ComboBoxStyle.DropDown, BackColor = Field, ForeColor = ForeColor,
            FlatStyle = FlatStyle.Flat, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, MaxDropDownItems = 20,
        };
        folder.TextChanged += (_, _) => UpdateFolderNote();
        startButton = Flat("Start");
        startButton.Bounds = new Rectangle(592, 103, 148, 30);
        startButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        startButton.Click += (_, _) => StartClicked();
        folderNote = new Label { Bounds = new Rectangle(20, 136, 720, 22), ForeColor = Dim, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        startNote = new Label { Bounds = new Rectangle(20, 158, 720, 22), ForeColor = Color.FromArgb(230, 160, 90), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

        // ---- find ----
        var findHeading = Heading("Find a session", 196);
        query = new TextBox
        {
            Bounds = new Rectangle(20, 228, 720, 28), BackColor = Field, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "Name, folder or what you asked it", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
        };
        query.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        query.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down && results!.Items.Count > 0) { results.Focus(); results.Items[0].Selected = true; e.Handled = true; }
            if (e.KeyCode == Keys.Enter) { OpenSelected(first: true); e.SuppressKeyPress = true; }
        };
        debounce.Tick += (_, _) => { debounce.Stop(); RunSearch(); };

        results = new ListView
        {
            Bounds = new Rectangle(20, 264, 720, 312), View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            BackColor = Field, ForeColor = ForeColor, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, ShowItemToolTips = true,
        };
        results.Columns.Add("Name", 330);
        results.Columns.Add("Folder", 150);
        results.Columns.Add("CLI", 90);
        results.Columns.Add("Last active", 130);
        results.DoubleClick += (_, _) => OpenSelected();
        results.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { OpenSelected(); e.SuppressKeyPress = true; } };
        results.SelectedIndexChanged += (_, _) => UpdateOpenButton();

        findNote = new Label { Bounds = new Rectangle(20, 588, 560, 40), ForeColor = Dim, Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
        openButton = Flat("Resume");
        openButton.Bounds = new Rectangle(592, 590, 148, 30);
        openButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        openButton.Enabled = false;
        openButton.Click += (_, _) => OpenSelected();

        Controls.AddRange(new Control[] { newHeading, rootLabel, change, claude, codex, agy, folder, startButton, folderNote, startNote,
            findHeading, query, results, findNote, openButton });
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Shown += (_, _) => { LoadFolders(); RunSearch(); };
        FormClosed += (_, _) => debounce.Dispose();
    }

    public void Focus(bool find)
    {
        if (find) { query.Focus(); query.SelectAll(); }
        else folder.Focus();
    }

    Cli Chosen => codex.Checked ? Cli.Codex : agy.Checked ? Cli.Agy : Cli.Claude;

    void LoadFolders()
    {
        rootLabel.Text = "In " + root();
        known = folders();
        string typed = folder.Text;
        folder.BeginUpdate();
        folder.Items.Clear();
        foreach (var f in known) folder.Items.Add(f.Name);
        folder.EndUpdate();
        folder.Text = typed;
        UpdateFolderNote();
    }

    bool Exists(string name) => known.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    void UpdateFolderNote()
    {
        string name = folder.Text.Trim();
        startNote.Text = "";
        if (name.Length == 0) { folderNote.Text = "Pick a folder, or type a new name to make one."; startButton.Text = "Start"; return; }
        if (Exists(name)) { folderNote.Text = $"Starts {Launcher.Product(Chosen)} in {name}."; startButton.Text = "Start"; return; }
        folderNote.Text = Launcher.CheckName(name) ?? $"Makes a new folder, {name}, and starts there.";
        startButton.Text = "Create and start";
    }

    void StartClicked()
    {
        string name = folder.Text.Trim();
        bool create = !Exists(name);
        try
        {
            start(Chosen, name, create);
            startNote.ForeColor = Color.FromArgb(118, 185, 0);
            startNote.Text = $"Started {Launcher.Product(Chosen)} in {name}. It shows up in the overlay once it's running.";
            if (create) LoadFolders();
        }
        catch (Exception ex) when (ex is LaunchRefusal or System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            startNote.ForeColor = Color.FromArgb(230, 160, 90);
            startNote.Text = ex.Message;
        }
    }

    void RunSearch()
    {
        int seq = ++searchSeq;
        string q = query.Text;
        findNote.Text = "Searching…";
        Task.Run(() => search(q)).ContinueWith(t =>
        {
            if (IsDisposed || seq != searchSeq) return;
            if (t.IsFaulted) { findNote.Text = "Couldn't search: " + t.Exception?.GetBaseException().Message; return; }
            Show(t.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Show(List<CatalogEntry> found)
    {
        results.BeginUpdate();
        results.Items.Clear();
        foreach (var e in found)
        {
            bool live = running(e) != null;
            var item = new ListViewItem(new[] { (live ? "● " : "") + e.Title, e.Project, Launcher.Product(e.Cli), Ago(e.LastActive) })
            {
                Tag = e, ToolTipText = e.Prompt ?? e.Title,
                ForeColor = live ? Color.FromArgb(128, 201, 235) : ForeColor,
            };
            results.Items.Add(item);
        }
        results.EndUpdate();
        findNote.Text = found.Count == 0
            ? (query.Text.Trim().Length == 0 ? "No past sessions found yet." : "Nothing matches.")
            : $"{found.Count} session{(found.Count == 1 ? "" : "s")}, newest first. ● is open now: Enter goes to its terminal.";
        UpdateOpenButton();
    }

    CatalogEntry? Selected => results.SelectedItems.Count > 0 ? results.SelectedItems[0].Tag as CatalogEntry : null;

    void UpdateOpenButton()
    {
        var e = Selected;
        openButton.Enabled = e != null;
        openButton.Text = e != null && running(e) != null ? "Go to terminal" : "Resume";
    }

    void OpenSelected(bool first = false)
    {
        var e = Selected ?? (first && results.Items.Count > 0 ? results.Items[0].Tag as CatalogEntry : null);
        if (e == null) return;
        if (running(e) is { } live) { focus(live); return; }
        try
        {
            resume(e);
            findNote.Text = $"Resuming {e.Title} in {e.Project}.";
        }
        catch (Exception ex) when (ex is LaunchRefusal or System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            findNote.Text = ex.Message;
        }
    }

    static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes}m ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours}h ago";
        if (span < TimeSpan.FromDays(30)) return $"{(int)span.TotalDays}d ago";
        return utc.ToLocalTime().ToString("MMM d, yyyy");
    }
}
