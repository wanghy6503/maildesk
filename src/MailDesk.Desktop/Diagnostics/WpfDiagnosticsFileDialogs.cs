using System.Windows;
using MailDesk.Presentation.Diagnostics;
using Microsoft.Win32;

namespace MailDesk.Desktop.Diagnostics;

/// <summary><see cref="IDiagnosticsFileDialogs"/> 的桌面實作：系統的另存新檔對話框，擁有者是目前作用中的視窗（設定中心）。</summary>
internal sealed class WpfDiagnosticsFileDialogs : IDiagnosticsFileDialogs
{
    public string? ChooseExportDestination(string suggestedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFileName);
        var dialog = new SaveFileDialog
        {
            Title = DiagnosticsStrings.Get("Dialog.SaveTitle"),
            FileName = suggestedFileName,
            DefaultExt = ".zip",
            Filter = DiagnosticsStrings.Get("Dialog.Filter"),
            AddExtension = true,
            OverwritePrompt = true,
        };
        Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        bool? chosen = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return chosen == true ? dialog.FileName : null;
    }
}
