using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.LocalArchive;
using Microsoft.Win32;

namespace MailDesk.Desktop.LocalArchive;

/// <summary>
/// 本機封存、匯入與匯出的對話框：系統的檔案對話框與上傳目的地的視窗。
/// 都依附在目前作用中的視窗（沒有時是主視窗）上，不另外搶前景。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
internal sealed class WpfLocalArchiveDialogs : ILocalArchiveDialogs
{
    private readonly ThemeService _theme;

    public WpfLocalArchiveDialogs(ThemeService theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        _theme = theme;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> ChooseEmlFiles(string title, bool multiple)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = LocalArchiveStrings.Get("Dialog.EmlFilter"),
            Multiselect = multiple,
            CheckFileExists = true,
        };
        return Show(dialog) ? dialog.FileNames : [];
    }

    /// <inheritdoc/>
    public string? ChooseSaveFile(string title, string suggestedName, bool mbox)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(suggestedName);
        var dialog = new SaveFileDialog
        {
            Title = title,
            FileName = suggestedName,
            Filter = LocalArchiveStrings.Get(mbox ? "Dialog.MboxFilter" : "Dialog.EmlFilter"),
            OverwritePrompt = true,
            AddExtension = false,
        };
        return Show(dialog) ? dialog.FileName : null;
    }

    /// <inheritdoc/>
    public string? ChooseFolder(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return Show(dialog) ? dialog.FolderName : null;
    }

    /// <inheritdoc/>
    public Task<UploadDestination?> ChooseUploadDestinationAsync(IReadOnlyList<UploadDestination> destinations)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        if (destinations.Count == 0)
        {
            return Task.FromResult<UploadDestination?>(null);
        }

        var picker = new UploadDestinationPickerViewModel(destinations);
        var window = new UploadDestinationWindow(picker, _theme);
        if (Owner() is { IsLoaded: true } owner)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.ShowDialog();
        return picker.Result;
    }

    /// <summary>目前作用中的視窗；沒有時是主視窗。對話框顯示在它上面。</summary>
    private static Window? Owner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;

    private static bool Show(CommonDialog dialog) =>
        dialog.ShowDialog(Owner() is { IsLoaded: true } owner ? owner : null) == true;
}
