using AIAnnounce.Chat;

// The chat window's parts that don't need a window: the page inside the exe, and the byte ranges
// video seeking asks for. (`--remote-demo <dir> <port> --chat <out>` drives the window itself.)
static class ChatChecks
{
    public static void Run(Action<bool, string> check)
    {
        var exe = typeof(ChatForm).Assembly;
        foreach (string name in new[] { "index.html", "app.js", "app.css", "markdown.js" })
        {
            using var stream = exe.GetManifestResourceStream("chat/" + name);
            check(stream is { Length: > 100 }, $"chat window: {name} is inside the exe");
        }
        using (var page = new StreamReader(exe.GetManifestResourceStream("chat/index.html")!))
        {
            string html = page.ReadToEnd();
            check(!html.Contains("<script>") && !html.Contains("http:") && !html.Contains("https:"), "chat window: the page has no inline script and loads nothing from the web");
        }

        const long MB = 1 << 20;
        check(ChatForm.Range("bytes=0-99", 1000) == (0, 99), "chat range: a closed range");
        check(ChatForm.Range("bytes=500-", 1000) == (500, 999), "chat range: an open end runs to the end of a small file");
        check(ChatForm.Range("bytes=0-", 100 * MB) == (0, 8 * MB - 1), "chat range: an open end on a big file is answered 8 MB at a time");
        check(ChatForm.Range("bytes=-100", 1000) == (900, 999), "chat range: the last n bytes");
        check(ChatForm.Range("bytes=0-5000", 1000) == (0, 999), "chat range: an end past the file is clipped");
        check(ChatForm.Range("bytes=1000-", 1000) == null && ChatForm.Range("bytes=50-10", 1000) == null && ChatForm.Range("items=0-1", 1000) == null
              && ChatForm.Range("bytes=x-", 1000) == null && ChatForm.Range("bytes=0-1", 0) == null,
            "chat range: ranges past the end, backwards, in other units or malformed are refused");
    }
}
