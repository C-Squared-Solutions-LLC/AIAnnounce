using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using AIAnnounce.Chat;
using AIAnnounce.Remote;
using Microsoft.Web.WebView2.Core;

// The chat window against the demo PC: `--remote-demo <dir> <port> --chat <out>` opens it, clicks
// through tabs, folds, the viewer, the question card, queueing and closing, saves a screenshot per
// step and writes what happened (and any script error on the page) to <out>/chat-log.txt.
static class ChatWindowDemo
{
    public static void Run(RemoteHub hub, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var log = new List<string>();
        var errors = new List<string>();
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            using var form = new ChatForm(hub, new ChatHost(v => log.Add("terminal: " + v.Title), find => log.Add("sessions: find=" + find)))
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(1280, 900),
            };
            form.View.CoreWebView2InitializationCompleted += async (_, e) =>
            {
                if (!e.IsSuccess) { errors.Add("WebView2: " + e.InitializationException?.Message); return; }
                var core = form.View.CoreWebView2;
                await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
                core.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, a) => errors.Add("page: " + Clip(a.ParameterObjectAsJson));
                core.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled").DevToolsProtocolEventReceived += (_, a) =>
                {
                    if (a.ParameterObjectAsJson.Contains("\"type\":\"error\"")) errors.Add("console: " + Clip(a.ParameterObjectAsJson));
                };
            };
            form.Shown += async (_, _) =>
            {
                try { await Script(form, outDir, log); }
                catch (Exception ex) { errors.Add("script: " + ex.Message); }
                finally { form.Close(); }
            };
            Application.Run(form);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        File.WriteAllLines(Path.Combine(outDir, "chat-log.txt"), log.Concat(errors.Select(e => "ERROR " + e)));
    }

    static string Clip(string s) => s.Length > 600 ? s[..600] : s;

    static async Task Script(ChatForm form, string outDir, List<string> log)
    {
        var view = form.View;
        if (await Task.WhenAny(form.Ready.Task, Task.Delay(30000)) != form.Ready.Task) throw new TimeoutException("the page never said it was ready");
        async Task<string> Js(string code) => await view.ExecuteScriptAsync(code);
        async Task Shot(string name, int wait = 700)
        {
            await Task.Delay(wait);
            await using var file = File.Create(Path.Combine(outDir, name + ".png"));
            await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            log.Add("shot: " + name);
        }
        async Task Note(string what, string code) => log.Add($"{what}: {await Js(code)}");

        await Shot("1-question", 3000);
        // a session key past 2^53 must come back exactly, or every request is refused
        if (await Js("document.querySelector('.chat-error')?.textContent ?? ''") is var err && err != "\"\"") throw new InvalidOperationException("chat error: " + err);
        await Note("messages", "document.querySelectorAll('.msg').length");
        await Note("tabs", "[...document.querySelectorAll('.tab .title')].map(t => t.textContent).join(', ')");
        await Note("tables", "document.querySelectorAll('.md table').length");
        await Note("options", "document.querySelectorAll('.option').length");
        await Note("folds", "[...document.querySelectorAll('.steps-head')].map(h => h.textContent).join(' | ')");

        await Js("[...document.querySelectorAll('.steps-head')].pop().click()");
        await Shot("2-steps-open");

        await Js("document.querySelector('.thumb img').closest('.thumb').click()");
        await Shot("3-viewer", 1000);
        await Note("viewer", "document.querySelector('.viewer-bar').textContent");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }))");
        await Shot("4-viewer-next", 900);
        await Note("viewer after next", "document.querySelector('.viewer-bar').textContent");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))");

        if (await Js("!!document.querySelector('.thumb video')") == "true")
        {
            await Js("document.querySelector('.thumb video').closest('.thumb').click()");
            await Task.Delay(2500);
            await Note("video", "(() => { const v = document.querySelector('.viewer video'); return v ? `ready ${v.readyState}, ${v.duration.toFixed(1)} s, at ${v.currentTime.toFixed(1)} s` : 'none'; })()");
            await Shot("5-video", 200);
            await Js("document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))");
        }

        await Js("document.querySelectorAll('.tab')[1].click()");
        await Shot("6-working", 2000);
        await Note("composer", "document.querySelector('.composer textarea').placeholder + ' / ' + document.querySelector('.composer .btn').textContent");
        await Js("const t = document.querySelector('.composer textarea'); t.value = 'After this, run the tests'; t.dispatchEvent(new Event('input')); document.querySelector('.composer .btn').click();");
        await Shot("7-queued", 900);
        await Note("toast", "document.querySelector('#toast').textContent");

        await Js("document.querySelectorAll('.tab .x')[2].click()");
        await Shot("8-close-confirm");
        await Note("confirm", "document.querySelector('.dialog p').textContent");
        await Js("[...document.querySelectorAll('.dialog .btn')].pop().click()");
        await Shot("9-closed", 4500);
        await Note("tabs after close", "[...document.querySelectorAll('.tab .title')].map(t => t.textContent).join(', ')");

        await Js("document.querySelectorAll('.tab')[0].click()");
        await Task.Delay(2500);
        await Js("document.querySelectorAll('.option')[1].click()");
        await Shot("10-picked");
        await Note("send button", "document.querySelector('.send-pick')?.textContent");
        await Js("document.querySelector('.send-pick').click()");
        await Shot("11-answered", 1500);

        // model presets: Opus is lit (Opus 5.5 at max); Fable switches it once the question is answered
        await Note("presets", "[...document.querySelectorAll('.preset')].map(b => b.textContent + (b.classList.contains('on') ? '*' : '') + (b.disabled ? ' (off)' : '')).join(', ')");
        await Js("[...document.querySelectorAll('.preset')].find(b => b.textContent === 'Fable').click()");
        await Shot("12-fable", 1500);
        await Note("toast", "document.querySelector('#toast').textContent");
        await Note("presets after", "[...document.querySelectorAll('.preset')].map(b => b.textContent + (b.classList.contains('on') ? '*' : '')).join(', ') + ' / ' + document.querySelector('.head-sub').textContent");
        await Js("document.querySelectorAll('.tab')[1].click()");
        await Task.Delay(500);
        await Note("presets while working", "[...document.querySelectorAll('.preset')].map(b => b.textContent + (b.disabled ? ' (off)' : '')).join(', ') + ' / ' + document.querySelector('.preset').title.split('\\n')[0]");

        await Js("[...document.querySelectorAll('.head .btn')].find(b => b.textContent === 'Terminal').click()");
        await Js("document.querySelectorAll('.tab-tool')[0].click()");
        await Task.Delay(300);
        await Note("title", "document.title");
        log.Add("window title: " + form.Text);
    }
}
