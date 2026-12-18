using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;
using AIAnnounce.Remote;

namespace AIAnnounce;

// Starting sessions: a new one in a project folder, or a past one found by name and resumed.
// The same calls serve the Sessions window here and the phone.
partial class OverlayForm
{
    readonly SessionCatalog catalog = new(UserPaths.Home, Settings.Dir);
    SessionsForm? sessionsForm;

    string ProjectsRoot => Launcher.Root(settings.ProjectsDir, catalog.Cached);

    SessionView? Running(CatalogEntry e) =>
        snapshot.Sessions.FirstOrDefault(s => s.Source == e.Cli && s.SessionId.Equals(e.Id, StringComparison.OrdinalIgnoreCase));

    // The first scan reads the ends of every log; do it in the background soon after startup so
    // the first search is quick.
    void WarmCatalog() => Task.Run(async () =>
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        try { catalog.Refresh(); }
        catch (Exception ex) { Log.Write("session catalog: " + ex.Message); }
    });

    void AddLaunchItems(ToolStripItemCollection items)
    {
        items.Add("New session…", null, (_, _) => ShowSessions(false));
        items.Add("Find a session…", null, (_, _) => ShowSessions(true));
    }

    void ShowSessions(bool find)
    {
        if (sessionsForm is { IsDisposed: false })
        {
            sessionsForm.Focus(find);
            sessionsForm.Activate();
            return;
        }
        sessionsForm = new SessionsForm(
            root: () => ProjectsRoot,
            setRoot: dir => { settings.ProjectsDir = dir; settings.Save(); },
            folders: () => Launcher.Folders(ProjectsRoot, catalog.Cached),
            search: q => catalog.Search(q),
            running: Running,
            start: (cli, folder, create) => StartNew(cli, folder, create, "here"),
            resume: e => Resume(e, "here"),
            focus: s => TerminalFocus.Focus(s.Pid, s.TabTitles));
        sessionsForm.FormClosed += (_, _) => sessionsForm = null;
        sessionsForm.Show();
        sessionsForm.Focus(find);
    }

    void StartNew(Cli cli, string folder, bool create, string who)
    {
        string path = Launcher.Folder(ProjectsRoot, folder, create);
        Launcher.Start(cli, path, null, folder);
        Log.Write($"{who}: started {Launcher.Product(cli)} in {path}{(create ? " (new folder)" : "")}");
    }

    void Resume(CatalogEntry e, string who)
    {
        if (Running(e) != null) throw new LaunchRefusal($"{e.Title} is already running.");
        Launcher.Start(e.Cli, e.Cwd, e.Id, e.Title);
        Log.Write($"{who}: resumed {Launcher.Product(e.Cli)} {e.Id} in {e.Cwd}");
    }

    // ---- closing -----------------------------------------------------------------------------

    readonly HashSet<int> closing = new();

    void ConfirmClose(SessionView s)
    {
        string what = s.IsWorking ? "It's working: the turn is stopped first. " : s.NeedsUser ? "It's waiting on you: that's dismissed first. " : "";
        var answer = MessageBox.Show(this,
            $"Close {s.Title}?\n\n{what}{s.Product} quits and its terminal tab closes, freeing " +
            (s.Usage is { } u ? ResourceMeter.Bytes(u.MemoryBytes) : "what it holds") + ". You can resume it later from Find a session.",
            "Close session · AI Announce", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.OK) _ = CloseSession(s, "here");
    }

    // Runs the close off the UI thread; the row shows "Closing…" in its menu meanwhile.
    async Task<string> CloseSession(SessionView s, string who)
    {
        if (!closing.Add(s.Pid)) return "It's already closing.";
        Log.Write($"{who}: closing {s.Title} (pid {s.Pid})");
        try
        {
            return await SessionControl.Close(s, () => monitor?.Latest.Sessions.FirstOrDefault(x => SessionPause.Same(x, s)));
        }
        finally { closing.Remove(s.Pid); }
    }

    // ---- phone -------------------------------------------------------------------------------

    static T Launching<T>(Func<T> act)
    {
        try { return act(); }
        catch (LaunchRefusal ex) { throw new RemoteRefusal(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            throw new RemoteRefusal("Couldn't start it: " + ex.Message);
        }
    }

    async Task<JsonNode?> RemoteProjects()
    {
        // the folder list leans on the catalog for when each was last used
        await Task.Run(() => catalog.Refresh());
        string root = ProjectsRoot;
        var folders = new JsonArray();
        foreach (var (name, last) in Launcher.Folders(root, catalog.Cached))
            folders.Add(new JsonObject { ["name"] = name, ["lastUsed"] = last.ToString("o") });
        return new JsonObject { ["root"] = root, ["folders"] = folders };
    }

    async Task<JsonNode?> RemoteFind(JsonElement args)
    {
        string query = Json.Str(args, "query") ?? "";
        if (query.Length > 200) throw new RemoteRefusal("That search is too long.");
        var found = await Task.Run(() => catalog.Search(query));
        var list = new JsonArray();
        foreach (var e in found)
        {
            var live = Running(e);
            list.Add(new JsonObject
            {
                ["cli"] = e.Cli.ToString().ToLowerInvariant(), ["product"] = Launcher.Product(e.Cli),
                ["id"] = e.Id, ["title"] = e.Title, ["prompt"] = e.Prompt, ["project"] = e.Project,
                ["lastActive"] = e.LastActive.ToString("o"), ["running"] = live != null,
                ["key"] = live != null ? KeyJson(live) : null,
            });
        }
        return new JsonObject { ["sessions"] = list };
    }

    async Task<JsonNode?> RemoteLaunch(JsonElement args, string who)
    {
        var cli = Launcher.ParseCli(Json.Str(args, "cli")) ?? throw new RemoteRefusal("Pick Claude, Codex or Gemini.");
        string folder = Json.Str(args, "folder") ?? "";
        bool create = Json.Bool(args, "create");
        await Task.Run(() => Launching(() => { StartNew(cli, folder, create, $"remote ({who})"); return 0; }));
        return new JsonObject { ["started"] = true };
    }

    async Task<JsonNode?> RemoteResume(JsonElement args, string who)
    {
        var cli = Launcher.ParseCli(Json.Str(args, "cli")) ?? throw new RemoteRefusal("Pick Claude, Codex or Gemini.");
        string id = Json.Str(args, "id") ?? "";
        var entry = await Task.Run(() => catalog.Find(cli, id)) ?? throw new RemoteRefusal("That session isn't on this PC anymore.");
        await Task.Run(() => Launching(() => { Resume(entry, $"remote ({who})"); return 0; }));
        return new JsonObject { ["started"] = true };
    }
}
