using System.IO;
using System.Windows;
using MailDesk.Presentation.Contacts;
using Microsoft.Win32;

namespace MailDesk.Desktop.Contacts;

/// <summary>以系統的檔案對話框選擇 vCard 檔案，並讀寫檔案。對話框依附在主視窗上，不另外搶前景。</summary>
internal sealed class WpfContactFiles : IContactFiles
{
    public string? ChooseImportFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = ContactsStrings.Get("Dialog.ImportTitle"),
            Filter = ContactsStrings.Get("Dialog.Filter"),
            CheckFileExists = true,
            Multiselect = false,
        };
        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public string? ChooseExportFile(string suggestedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedName);
        var dialog = new SaveFileDialog
        {
            Title = ContactsStrings.Get("Dialog.ExportTitle"),
            Filter = ContactsStrings.Get("Dialog.Filter"),
            FileName = suggestedName,
            DefaultExt = ".vcf",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(Application.Current?.MainWindow) == true ? dialog.FileName : null;
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken) => File.ReadAllBytesAsync(path, cancellationToken);

    /// <summary>先寫到同一個資料夾中的暫存檔，完整之後才取代目的檔案，中途失敗不留下寫到一半的檔案。</summary>
    public async Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        string partial = path + ".partial";
        try
        {
            await File.WriteAllBytesAsync(partial, content, cancellationToken).ConfigureAwait(true);
            File.Move(partial, path, overwrite: true);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 留下的暫存檔不影響匯出的結果；使用者看到的是寫入失敗的說明
        }
    }
}
