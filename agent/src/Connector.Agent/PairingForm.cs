using Connector.Core.Audit;
using Connector.Core.Auth;
using Connector.Core.Security;
using QRCoder;

namespace Connector.Agent;

/// <summary>
/// Shows the pairing QR (token in the URL fragment, never sent to the server in a URL), asks the owner to confirm the
/// device that scanned it, and tracks the 5-minute window. Closing the window cancels an unfinished pairing.
/// </summary>
internal sealed class PairingForm : Form
{
    private readonly PairingService _pairing;
    private readonly AuditLog _audit;
    private readonly string _token;
    private readonly DateTimeOffset _expires;
    private readonly Label _status;
    private readonly System.Windows.Forms.Timer _timer;

    public PairingForm(PairingService pairing, TrustIdentity trust, AuditLog audit)
    {
        _pairing = pairing;
        _audit = audit;
        _token = pairing.Begin();
        _expires = DateTimeOffset.UtcNow + PairingService.Lifetime;
        var url = $"{trust.Origin}/pair#{_token}";

        Text = "Connector — Pair your phone";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(440, 560);
        Icon = AppIcon.Window;
        WindowChrome.Apply(this);
        Font = new Font("Segoe UI", 10f);

        var title = new Label { Text = "Scan with your phone camera", Font = new Font("Segoe UI Semibold", 14f), AutoSize = false, Height = 36, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter };
        var hint = new Label
        {
            Text = "Your phone (iPhone or Android) must be connected to Tailscale. You'll be asked here to confirm the device before it can pair.",
            AutoSize = false, Height = 48, Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText,
        };
        var qr = new PictureBox { Image = RenderQr(url), SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill, Padding = new Padding(24) };
        _status = new Label { AutoSize = false, Height = 48, Dock = DockStyle.Bottom, TextAlign = ContentAlignment.MiddleCenter };

        Controls.Add(qr);
        Controls.Add(_status);
        Controls.Add(hint);
        Controls.Add(title);

        _pairing.ConfirmationRequested += OnConfirmationRequested;
        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
        _audit.Write("pairing.begin", null, "ok");
    }

    private static Bitmap RenderQr(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        using var stream = new MemoryStream(png);
        return new Bitmap(stream);
    }

    private void OnConfirmationRequested(PairingRequest request)
    {
        if (request.Token != _token) return;
        BeginInvoke(() =>
        {
            var answer = MessageBox.Show(this,
                $"Pair this device with Connector?\n\n{request.DeviceLabel}\n\nOnly continue if this is your phone and you just scanned the code.",
                "Confirm pairing", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            var confirmed = answer == DialogResult.Yes && _pairing.Confirm(_token);
            if (!confirmed) _pairing.Deny(_token);
            _audit.Write(confirmed ? "pairing.confirm" : "pairing.deny", request.DeviceLabel, "ok");
            Refresh();
        });
    }

    public override void Refresh()
    {
        base.Refresh();
        var state = _pairing.State(_token);
        var remaining = _expires - DateTimeOffset.UtcNow;
        (string text, Color color) = state switch
        {
            PairingState.WaitingForPhone => ($"Waiting for your phone… ({Math.Max(0, (int)remaining.TotalSeconds) / 60}:{Math.Max(0, (int)remaining.TotalSeconds) % 60:00} left)", SystemColors.ControlText),
            PairingState.AwaitingConfirmation => ("Confirm the device in the dialog.", SystemColors.ControlText),
            PairingState.Confirmed => ("Confirmed. Finish on your phone with Face ID or fingerprint.", Color.FromArgb(31, 157, 85)),
            PairingState.Denied => ("Pairing refused.", Color.FromArgb(214, 69, 69)),
            PairingState.Completed => ("Paired ✓  On your phone: Share → Add to Home Screen.", Color.FromArgb(31, 157, 85)),
            _ => ("This code has expired. Close and start again.", SystemColors.GrayText),
        };
        if (state is PairingState.Completed or PairingState.Expired or PairingState.Denied) _timer.Stop();
        _status.Text = text;
        _status.ForeColor = color;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _pairing.ConfirmationRequested -= OnConfirmationRequested;
        if (_pairing.State(_token) is not (PairingState.Expired or PairingState.Completed)) _pairing.Cancel();
        base.OnFormClosed(e);
    }
}
