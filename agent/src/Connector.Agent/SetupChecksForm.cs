using System.Text;
using Connector.Core.Setup;

namespace Connector.Agent;

/// <summary>Read-only report of setup checks with copyable fix commands. Interim UI until the M5 settings window.</summary>
internal sealed class SetupChecksForm : Form
{
    public SetupChecksForm(IReadOnlyList<CheckResult> results)
    {
        Text = "Connector — Setup checks";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(760, 560);
        MinimizeBox = false;
        MaximizeBox = false;
        Icon = AppIcon.Window;
        WindowChrome.Apply(this);

        var text = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 10f),
            BorderStyle = BorderStyle.None,
            Text = Render(results),
        };
        var copy = new Button { Text = "Copy fix commands", AutoSize = true };
        copy.Click += (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, results.Where(r => r.Fix is not null && r.Status != CheckStatus.Pass).Select(r => r.Fix)));
        copy.Enabled = results.Any(r => r.Fix is not null && r.Status != CheckStatus.Pass);
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);

        Controls.Add(new Panel { Dock = DockStyle.Fill, Padding = new Padding(16), Controls = { text } });
        Controls.Add(buttons);
        AcceptButton = close;
    }

    internal static string Render(IReadOnlyList<CheckResult> results)
    {
        var sb = new StringBuilder();
        var failing = results.Count(r => r.Status == CheckStatus.Fail);
        sb.AppendLine(failing == 0 ? "Everything is set up." : $"{failing} thing(s) to fix. Nothing is changed automatically.").AppendLine();
        foreach (var r in results)
        {
            var mark = r.Status switch { CheckStatus.Pass => "✔", CheckStatus.Fail => "✘", _ => "?" };
            sb.AppendLine($"{mark}  {r.Title}");
            sb.AppendLine($"     {r.Detail}");
            if (r.Status != CheckStatus.Pass && r.Fix is not null) sb.AppendLine($"     Fix: {r.Fix}");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
