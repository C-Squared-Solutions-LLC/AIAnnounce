using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;
using AIAnnounce.Remote;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIAnnounce.Chat;

// The chat window's end of the hub. It asks and is told exactly what a phone is, minus the network.
sealed class LocalClient(Action<string> post)
    : HubClient(new RemoteDevices.Device("local", "this PC", "", DateTime.UtcNow, DateTime.UtcNow))
{
    public override bool IsPhone => false;
    public override void Send(string json) => post(json);
    public override void Close() { }
}

// What the window needs from the overlay beyond the hub's own actions.
sealed record ChatHost(Action<SessionView> Terminal, Action<bool> Sessions);

// Every live session as a tab, each showing its conversation the way the phone does: Markdown,
// folded tool steps, pictures and video, the question card and a message box. The page is plain
// HTML and script inside the exe, served on a private host name; nothing in it reaches the network.
sealed class ChatForm : Form
{
    public const string Host = "app.aiannounce";
    static readonly string Origin = $"https://{Host}/";
    // the page's own files only: no inline script, no remote anything; media comes from /media/
    const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; media-src 'self'; connect-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    static readonly Color Back = Color.FromArgb(22, 22, 26);

    readonly RemoteHub hub;
    readonly ChatHost host;
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Back };
    LocalClient? client;
    string? pendingSelect;

    public ChatForm(RemoteHub hub, ChatHost host)
    {
        this.hub = hub;
        this.host = host;
        Text = "AI Announce";
        BackColor = Back;
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
        Size = new Size(Math.Min(1180, area.Width - 80), Math.Min(900, area.Height - 60));
        MinimumSize = new Size(560, 420);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception ex) when (ex is ArgumentException or IOException) { }
        Controls.Add(web);
        HandleCreated += (_, _) =>
        {
            int dark = 1;  // DWMWA_USE_IMMERSIVE_DARK_MODE: a dark title bar to match
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        };
        Load += async (_, _) => await Start();
        FormClosed += (_, _) =>
        {
            if (client != null) hub.Remove(client);
            client = null;
        };
    }

    internal WebView2 View => web;
    // set by the page once its script runs; tests wait on it
    internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Brings a session's tab to the front, now or as soon as the page is up.
    public void Select(SessionView s)
    {
        string json = new JsonObject { ["t"] = "select", ["key"] = Key(s) }.ToJsonString();
        if (client == null) pendingSelect = json;
        else Post(json);
    }

    static JsonObject Key(SessionView s) => new() { ["pid"] = s.Pid, ["procStart"] = s.ProcStart, ["id"] = s.SessionId };

    async Task Start()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings.Dir, "webview"));
            await web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or UnauthorizedAccessException)
        {
            Log.Write("chat window: WebView2 couldn't start: " + ex.Message);
            Controls.Remove(web);
            Controls.Add(new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Gainsboro,
                Text = "The chat window needs the Microsoft Edge WebView2 Runtime.\nIt comes with Windows 11; on Windows 10 install it from microsoft.com/edge/webview2.\n\n" + ex.Message,
            });
            return;
        }
        var core = web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;  // no F5 reload, Ctrl+P or find bar; copy and paste still work
        s.IsStatusBarEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("AIANNOUNCE_DEVTOOLS") == "1";
        s.IsWebMessageEnabled = true;
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Serve;
        // the page never leaves its own host; links go to the browser through "open"
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.Ordinal)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += Received;
        core.Navigate(Origin + "index.html");
    }

    void Post(string json)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => Post(json)); } catch (InvalidOperationException) { }
            return;
        }
        try { web.CoreWebView2?.PostWebMessageAsString(json); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException) { }
    }

    void Received(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        string text;
        try { text = e.TryGetWebMessageAsString(); } catch (ArgumentException) { return; }
        JsonElement root;
        try { root = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { return; }
        string? local = Json.Str(root, "local");
        if (local == null)
        {
            if (client != null) _ = hub.HandleAsync(client, text);
            return;
        }
        switch (local)
        {
            case "ready":
                if (client == null)
                {
                    client = new LocalClient(Post);
                    hub.Add(client);
                }
                if (pendingSelect != null) { Post(pendingSelect); pendingSelect = null; }
                Ready.TrySetResult();
                break;
            case "terminal":
                if (Find(root) is { } s) host.Terminal(s);
                break;
            case "sessions":
                host.Sessions(Json.Bool(root, "find"));
                break;
            case "title":
                string title = Json.Str(root, "text") ?? "";
                Text = title.Length > 0 ? $"{(title.Length > 80 ? title[..80] : title)} · AI Announce" : "AI Announce";
                break;
            case "open":
                // a link in a reply: only web pages, and only to the browser
                if (Uri.TryCreate(Json.Str(root, "url"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Write("chat window: couldn't open a link: " + ex.Message); }
                break;
        }
    }

    SessionView? Find(JsonElement root) =>
        SessionKey.From(root) is { } key ? hub.FindSession?.Invoke(key) : null;

    // ---- serving the page and media ------------------------------------------------------------

    static readonly Dictionary<string, string> Types = new()
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
    };

    void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = web.CoreWebView2.Environment;
        string path = new Uri(e.Request.Uri).AbsolutePath;
        try
        {
            if (path.StartsWith("/media/", StringComparison.Ordinal))
            {
                e.Response = Media(env, path["/media/".Length..], e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null);
                return;
            }
            string name = path.TrimStart('/');
            if (Types.TryGetValue(Path.GetExtension(name), out string? type) && Page(name) is { } stream)
            {
                e.Response = env.CreateWebResourceResponse(stream, 200, "OK",
                    $"Content-Type: {type}\r\nContent-Security-Policy: {Policy}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            Log.Write($"chat window: {path}: {ex.Message}");
        }
        e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
    }

    static Stream? Page(string name) =>
        name.Length > 0 && !name.Contains('/') ? Assembly.GetExecutingAssembly().GetManifestResourceStream("chat/" + name) : null;

    // A picture or video the conversation names, by the id the chat reader gave it. Video seeks with
    // Range requests, answered a slice at a time.
    CoreWebView2WebResourceResponse Media(CoreWebView2Environment env, string id, string? range)
    {
        var media = hub.Media.Open(Uri.UnescapeDataString(id));
        if (media == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var (stream, mime) = media.Value;
        string common = $"Content-Type: {mime}\r\nAccept-Ranges: bytes\r\nX-Content-Type-Options: nosniff\r\nCache-Control: private, max-age=3600";
        if (range == null || !stream.CanSeek || Range(range, stream.Length) is not var (from, to))
            return env.CreateWebResourceResponse(stream, 200, "OK", stream.CanSeek ? $"{common}\r\nContent-Length: {stream.Length}" : common);
        stream.Position = from;
        long count = to - from + 1;
        return env.CreateWebResourceResponse(new Slice(stream, count), 206, "Partial Content",
            $"{common}\r\nContent-Range: bytes {from}-{to}/{stream.Length}\r\nContent-Length: {count}");
    }

    // "bytes=a-b", "bytes=a-" or "bytes=-n"; an open end is capped at 8 MB per answer
    internal static (long From, long To)? Range(string header, long length)
    {
        const long Chunk = 8 << 20;
        if (length <= 0 || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        string spec = header[6..].Split(',')[0].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0) return null;
        string a = spec[..dash].Trim(), b = spec[(dash + 1)..].Trim();
        long from, to;
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out long tail) || tail <= 0) return null;
            from = Math.Max(0, length - tail);
            to = length - 1;
        }
        else
        {
            if (!long.TryParse(a, out from) || from >= length) return null;
            to = b.Length > 0 && long.TryParse(b, out long end) ? Math.Min(end, length - 1) : Math.Min(from + Chunk - 1, length - 1);
            if (to < from) return null;
        }
        return (from, to);
    }

    // The next count bytes of a stream, and it closes the stream when it's done with.
    sealed class Slice(Stream inner, long count) : Stream
    {
        long left = count;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => count;
        public override long Position { get => count - left; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int size)
        {
            if (left <= 0) return 0;
            int n = inner.Read(buffer, offset, (int)Math.Min(size, left));
            left -= n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int size) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
