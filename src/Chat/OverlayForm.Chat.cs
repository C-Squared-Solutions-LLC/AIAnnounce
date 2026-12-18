using System.Threading;
using System.Windows.Forms;
using AIAnnounce.Chat;

namespace AIAnnounce;

// The chat window: the phone's conversation view on the PC, one tab per live session.
sealed partial class OverlayForm
{
    ChatForm? chatForm;
    RegisteredWaitHandle? chatWait;

    // `AIAnnounce.exe --chat` opens the window: in this instance at start, or later from another launch.
    public void ListenForChat(EventWaitHandle signal, bool openNow)
    {
        chatWait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => Post(() => ShowChat()), null, -1, false);
        if (openNow) Shown += (_, _) => BeginInvoke(() => ShowChat());
        FormClosed += (_, _) => chatWait?.Unregister(null);
    }

    void ShowChat(SessionView? s = null)
    {
        if (remoteHub == null) return;
        if (chatForm is not { IsDisposed: false })
        {
            chatForm = new ChatForm(remoteHub, new ChatHost(
                Terminal: v => TerminalFocus.Focus(v.Pid, v.TabTitles),
                Sessions: find => ShowSessions(find)));
            chatForm.FormClosed += (_, _) => chatForm = null;
            chatForm.Show();
        }
        if (s != null) chatForm.Select(s);
        if (chatForm.WindowState == FormWindowState.Minimized) chatForm.WindowState = FormWindowState.Normal;
        chatForm.Activate();
    }
}
