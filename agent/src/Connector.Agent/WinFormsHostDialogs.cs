using Connector.Core.Settings;

namespace Connector.Agent;

/// <summary>Native dialogs for the settings bridge, owned by the settings window.</summary>
internal sealed class WinFormsHostDialogs(Func<IWin32Window?> owner, Action showPairing) : IHostDialogs
{
    public Task<string?> PickExecutableAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose an app to allow",
            Filter = "Applications (*.exe)|*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            CheckFileExists = true,
        };
        return Task.FromResult(dialog.ShowDialog(owner()) == DialogResult.OK ? dialog.FileName : null);
    }

    public Task<string?> PickFolderAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a folder your phone may access",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };
        return Task.FromResult(dialog.ShowDialog(owner()) == DialogResult.OK ? dialog.SelectedPath : null);
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(owner(), message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    public void ShowPairing() => showPairing();
}
