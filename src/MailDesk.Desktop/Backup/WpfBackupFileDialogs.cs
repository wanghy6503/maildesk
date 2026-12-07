using System.IO;
using System.Windows;
using MailDesk.Core.Backup;
using MailDesk.Presentation.Backup;
using Microsoft.Win32;

namespace MailDesk.Desktop.Backup;

/// <summary>
/// <see cref="IBackupFileDialogs"/> 的桌面實作：系統的另存新檔、開啟檔案與選擇資料夾對話框，擁有者是目前作用中的視窗（設定中心）。
/// </summary>
internal sealed class WpfBackupFileDialogs : IBackupFileDialogs
{
    public string? ChooseBackupDestination(string suggestedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedFileName);
        var dialog = new SaveFileDialog
        {
            Title = BackupStrings.Get("Dialog.SaveTitle"),
            FileName = suggestedFileName,
            DefaultExt = BackupNames.Extension,
            Filter = BackupStrings.Get("Dialog.Filter"),
            AddExtension = true,
            OverwritePrompt = true,
        };
        return Show(dialog) ? dialog.FileName : null;
    }

    public string? ChooseBackupFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = BackupStrings.Get("Dialog.OpenTitle"),
            Filter = BackupStrings.Get("Dialog.Filter"),
            CheckFileExists = true,
            Multiselect = false,
        };
        return Show(dialog) ? dialog.FileName : null;
    }

    public string? ChooseRestoreFolder(string? initialFolder)
    {
        var dialog = new OpenFolderDialog
        {
            Title = BackupStrings.Get("Dialog.FolderTitle"),
            Multiselect = false,
        };

        // 預設的目標通常還不存在：從最近一個存在的上層資料夾開始
        for (string? folder = initialFolder; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (Directory.Exists(folder))
            {
                dialog.InitialDirectory = folder;
                break;
            }
        }

        return Show(dialog) ? dialog.FolderName : null;
    }

    private static bool Show(CommonDialog dialog)
    {
        Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        return (owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true;
    }
}
