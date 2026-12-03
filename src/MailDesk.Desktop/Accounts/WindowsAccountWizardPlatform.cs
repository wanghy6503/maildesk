using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Localization;
using Microsoft.Win32;

namespace MailDesk.Desktop.Accounts;

/// <summary>精靈在 Windows 上的原生能力：開啟檔案對話框讀取用戶端設定檔、剪貼簿、以系統瀏覽器開啟網頁。</summary>
internal sealed class WindowsAccountWizardPlatform : IAccountWizardPlatform
{
    // 用戶端設定檔只有幾百位元組；設上限讓誤選的大檔案不會被整個讀進記憶體
    private const long MaxClientFileBytes = 64 * 1024;

    private static readonly StringTable Text = StringTable.For<AccountWizardStrings>();

    public async Task<string?> PickClientFileAsync(CancellationToken cancellationToken)
    {
        var dialog = new OpenFileDialog
        {
            Title = Text["ClientFileDialogTitle"],
            Filter = Text["ClientFileFilter"],
            CheckFileExists = true,
            Multiselect = false,
        };

        // 對話框依附在主視窗上，不另外搶前景；使用者取消時不讀任何東西
        if (dialog.ShowDialog(Application.Current?.MainWindow) != true)
        {
            return null;
        }

        // 檔案留在原處：只讀取內容，不複製、不記住路徑
        var file = new FileInfo(dialog.FileName);
        if (file.Length > MaxClientFileBytes)
        {
            throw new IOException("The selected file is too large to be an OAuth client file.");
        }

        return await File.ReadAllTextAsync(file.FullName, cancellationToken);
    }

    public bool CopyText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            // 剪貼簿正被其他程式開啟；使用者可以再按一次
            return false;
        }
    }

    public bool OpenWebPage(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps)
        {
            // 殼層會執行任何登錄過的協定，只把 https 網址交給它
            throw new ArgumentException("Only https addresses are opened in the browser.", nameof(address));
        }

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
