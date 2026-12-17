using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using QRCoder;

namespace AIAnnounce.Remote;

// Shows the one-time pairing QR code. It carries where to reach this PC, the certificate's pin and a
// code that works once, for ten minutes, while this window is open.
sealed class PairForm : Form
{
    readonly RemoteDevices devices;
    readonly int pairedBefore;
    readonly Label status;
    readonly System.Windows.Forms.Timer poll = new() { Interval = 500 };
    readonly DateTime until = DateTime.UtcNow.AddMinutes(10);

    public PairForm(string link, RemoteDevices devices, IReadOnlyList<string> hosts, int port, string? publicHost = null)
    {
        this.devices = devices;
        pairedBefore = devices.List.Count;
        Text = "Pair a phone · AI Announce";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 24, 28);
        ForeColor = Color.FromArgb(230, 230, 236);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 640);
        TopMost = true;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 }, true);
        var qr = new PictureBox
        {
            Image = Image.FromStream(new MemoryStream(png)),
            SizeMode = PictureBoxSizeMode.Zoom,
            Bounds = new Rectangle(40, 64, 360, 360),
            BackColor = Color.White,
        };
        var heading = new Label
        {
            Text = "Scan this with the AI Announce phone app",
            Font = new Font("Segoe UI Semibold", 12f),
            Bounds = new Rectangle(20, 18, 400, 30),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        string where = hosts.Count == 0 ? "No network address found." :
            string.Join("\n", hosts.Select(h => (h == publicHost ? "Internet  " : h.StartsWith("100.", StringComparison.Ordinal) ? "Tailscale  " : "Local network  ") + h + ":" + port));
        var info = new Label
        {
            Text = "The phone reaches this PC at:\n" + where +
                   (publicHost != null
                       ? "\n\nPair now, on this network. After that the phone also connects from anywhere through your port forward."
                       : "\n\nFrom outside your home, both need Tailscale (free) signed in to the same account, or set up Internet access (port forwarding)."),
            Bounds = new Rectangle(20, 436, 400, 130),
            ForeColor = Color.FromArgb(170, 170, 182),
        };
        status = new Label { Bounds = new Rectangle(20, 566, 400, 24), ForeColor = Color.FromArgb(120, 200, 140) };
        var copy = new Button
        {
            Text = "Copy pairing link",
            Bounds = new Rectangle(20, 596, 190, 32),
            FlatStyle = FlatStyle.Flat,
            ForeColor = ForeColor,
        };
        copy.Click += (_, _) =>
        {
            Clipboard.SetText(link);
            status.Text = "Copied. Paste it in the app under Pair → Paste link.";
        };
        var close = new Button
        {
            Text = "Close",
            Bounds = new Rectangle(230, 596, 190, 32),
            FlatStyle = FlatStyle.Flat,
            ForeColor = ForeColor,
            DialogResult = DialogResult.Cancel,
        };
        CancelButton = close;
        Controls.AddRange(new Control[] { heading, qr, info, status, copy, close });
        poll.Tick += (_, _) => Poll();
        poll.Start();
    }

    void Poll()
    {
        if (devices.List.Count > pairedBefore)
        {
            poll.Stop();
            status.Text = $"Paired {devices.List.Last().Name}.";
            var closeSoon = new System.Windows.Forms.Timer { Interval = 1500 };
            closeSoon.Tick += (_, _) => { closeSoon.Dispose(); Close(); };
            closeSoon.Start();
            return;
        }
        var left = until - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            poll.Stop();
            status.ForeColor = Color.FromArgb(230, 160, 90);
            status.Text = "This code expired. Close and pair again.";
            return;
        }
        if (status.Text.Length == 0 || status.Text.StartsWith("Code expires", StringComparison.Ordinal))
            status.Text = $"Code expires in {(int)left.TotalMinutes}:{left.Seconds:00}. It works once.";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        poll.Dispose();
        base.OnFormClosed(e);
    }
}
