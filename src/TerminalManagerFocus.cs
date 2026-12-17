using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;

namespace AIAnnounce;

// Sessions inside Aalixer Terminal Manager. Its shells run under a ConPTY it drives itself, so the
// console window AttachConsole finds is a hidden stub with no owner, and its tabs are not UIA tab
// items. Instead each Terminal Manager window process serves a pipe named after its pid: we send
// the session's process and its ancestors, it shows the tab whose shell is among them.
//   focus <pid> ...  -> "ok <hwnd hex>" | "none"
//   active <pid> ... -> "yes" | "no"
static class TerminalManagerFocus
{
    const string Exe = "AalixerTerminalManager.exe";
    const string PipePrefix = "AalixerTerminalManager.Focus.";
    const int TimeoutMs = 400, ReplyTimeoutMs = 1500;

    // The Terminal Manager process hosting pid (an ancestor), and the chain from pid up to it.
    public static (int Host, List<int> Chain)? Find(int pid) => Find(pid, Processes.Snapshot());

    static (int Host, List<int> Chain)? Find(int pid, Dictionary<int, ProcEntry> procs)
    {
        var chain = new List<int>();
        for (int current = pid; procs.TryGetValue(current, out var p) && !chain.Contains(current); current = p.ParentPid)
        {
            if (string.Equals(p.Exe, Exe, StringComparison.OrdinalIgnoreCase))
                return chain.Count > 0 ? (current, chain) : null;
            chain.Add(current);
        }
        return null;
    }

    // Shows the session's tab; the window now showing it, or zero when Terminal Manager does not host
    // the session or did not answer (an older build without the pipe).
    public static IntPtr Focus(int pid)
    {
        if (Find(pid) is not { } found) return IntPtr.Zero;
        var (host, chain) = found;
        // It may get the foreground right from us; we push the window forward ourselves afterwards too.
        Native.AllowSetForegroundWindow((uint)host);
        string? reply = Send(host, "focus " + string.Join(' ', chain));
        Log.Write($"focus {pid}: terminal manager {host} replied {reply ?? "nothing"}");
        if (reply == null || !reply.StartsWith("ok ", StringComparison.Ordinal)) return IntPtr.Zero;
        return long.TryParse(reply[3..], System.Globalization.NumberStyles.HexNumber, null, out long hwnd)
            ? new IntPtr(hwnd) : IntPtr.Zero;
    }

    // Null when the foreground window is not a Terminal Manager hosting this session: the caller falls
    // back to its own test.
    public static bool? IsForeground(int pid)
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(fg, out uint fgPid);
        // One cheap image-name query first: a full process snapshot only when Terminal Manager has the foreground.
        if (!string.Equals(Path.GetFileName(Processes.ImagePath((int)fgPid)), Exe, StringComparison.OrdinalIgnoreCase))
            return null;
        var procs = Processes.Snapshot();
        if (Find(pid, procs) is not { } found || found.Host != fgPid) return null;
        var (host, chain) = found;
        string? reply = Send(host, "active " + string.Join(' ', chain));
        return reply == null ? null : reply == "yes";
    }

    static string? Send(int host, string line)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipePrefix + host, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(TimeoutMs);
            using var w = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            using var r = new StreamReader(client, leaveOpen: true);
            w.WriteLine(line);
            // Its UI thread does the work; a window stuck in a long operation must not stall ours.
            var read = r.ReadLineAsync();
            return read.Wait(ReplyTimeoutMs) ? read.Result : null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
                                       or InvalidOperationException or AggregateException)
        {
            return null;
        }
    }
}
