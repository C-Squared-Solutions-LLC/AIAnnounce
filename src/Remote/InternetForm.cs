using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIAnnounce.Remote;

// Port forwarding: lets paired phones in from the internet through a port your router forwards.
// Pairing itself still only works on the local network or Tailscale.
sealed class InternetForm : Form
{
    readonly CheckBox allow;
    readonly TextBox host;
    readonly Label problem;

    public bool Allow => allow.Checked;
    public string? PublicHost => string.IsNullOrWhiteSpace(host.Text) ? null : host.Text.Trim().ToLowerInvariant();

    public InternetForm(bool allowNow, string? publicHost, int port, IReadOnlyList<string> lan)
    {
        Text = "Internet access · AI Announce";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 24, 28);
        ForeColor = Color.FromArgb(230, 230, 236);
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 470);
        TopMost = true;
        var dim = Color.FromArgb(170, 170, 182);

        var heading = new Label { Text = "Reach this PC through your router", Font = new Font("Segoe UI Semibold", 12f), Bounds = new Rectangle(20, 16, 480, 28) };
        string target = lan.Count > 0 ? lan[0] : "this PC's address";
        var steps = new Label
        {
            Text = $"1. On your router or firewall, forward TCP port {port} to {target}, port {port}. Keep the outside port the same.\n" +
                   "2. Type the address phones should use from outside: a dynamic DNS name, or your public IP if it never changes.\n" +
                   "3. Turn this on, then pair (or pair again) while the phone is on this network.",
            Bounds = new Rectangle(20, 50, 480, 112),
            ForeColor = dim,
        };
        allow = new CheckBox { Text = "Allow paired phones to connect from the internet", Checked = allowNow, Bounds = new Rectangle(20, 168, 480, 28) };
        var hostLabel = new Label { Text = "Public address", Bounds = new Rectangle(20, 204, 480, 22) };
        host = new TextBox
        {
            Text = publicHost ?? "",
            Bounds = new Rectangle(20, 228, 300, 28),
            BackColor = Color.FromArgb(36, 36, 42),
            ForeColor = ForeColor,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "home.example.net",
        };
        var lookup = new Button { Text = "Look up my public IP", Bounds = new Rectangle(330, 226, 170, 30), FlatStyle = FlatStyle.Flat, ForeColor = ForeColor };
        problem = new Label { Bounds = new Rectangle(20, 260, 480, 40), ForeColor = Color.FromArgb(230, 160, 90) };
        lookup.Click += async (_, _) =>
        {
            // only when you click: asks api.ipify.org, which sees this PC's public IP and nothing else
            lookup.Enabled = false;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                string ip = (await http.GetStringAsync("https://api.ipify.org")).Trim();
                if (OverlayForm.ValidHost(ip)) { host.Text = ip; problem.Text = "If your ISP changes this address, use a dynamic DNS name instead."; }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { problem.Text = "Couldn't look it up: " + ex.Message; }
            finally { lookup.Enabled = true; }
        };
        var security = new Label
        {
            Text = "What stays protected: the phone only trusts this PC's own certificate, and the PC only accepts a token it issued " +
                   "when you paired. Pairing never works from the internet. Ten bad attempts block an address for 10 minutes, " +
                   "and anything outside your network is dropped before TLS starts while this is off.",
            Bounds = new Rectangle(20, 300, 480, 110),
            ForeColor = dim,
        };
        var ok = new Button { Text = "Save", Bounds = new Rectangle(210, 422, 140, 32), FlatStyle = FlatStyle.Flat, ForeColor = ForeColor };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(360, 422, 140, 32), FlatStyle = FlatStyle.Flat, ForeColor = ForeColor, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            if (PublicHost != null && !OverlayForm.ValidHost(PublicHost)) { problem.Text = "Use a DNS name or IPv4 address only, without http:// or a port."; return; }
            if (allow.Checked && PublicHost == null) { problem.Text = "Add the public address, so the pairing code can tell the phone where to go."; return; }
            DialogResult = DialogResult.OK;
            Close();
        };
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { heading, steps, allow, hostLabel, host, lookup, problem, security, ok, cancel });
    }
}
