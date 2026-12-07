using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.RawMessage;

/// <summary>
/// 以 WPF 視窗顯示原始郵件：每次都是新的視窗（同一封可以同時開著好幾個），顯示之後才開始載入內容。
/// 所有原始郵件的視窗共用一組位置，同時開著多個時錯開；主視窗關閉時一併關閉。
/// </summary>
internal sealed partial class WpfRawMessageWindows : IRawMessageWindows
{
    private readonly ThemeService _theme;
    private readonly SecondaryWindows _windows;
    private readonly ILogger<WpfRawMessageWindows> _logger;

    public WpfRawMessageWindows(ThemeService theme, SecondaryWindows windows, ILogger<WpfRawMessageWindows> logger)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(logger);
        _theme = theme;
        _windows = windows;
        _logger = logger;
    }

    /// <inheritdoc/>
    public void Show(RawMessageViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var window = new RawMessageWindow(viewModel, _theme);
        _windows.Attach(window, WindowKinds.RawMessage);
        window.Show();
        _ = LoadAsync(window);
    }

    private async Task LoadAsync(RawMessageWindow window)
    {
        try
        {
            await window.LoadAsync();
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 載入失敗不得讓應用程式結束；記錄後由使用者重新開啟
        catch (Exception exception)
        {
            LoadFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the raw content of a message failed")]
    private static partial void LoadFailed(ILogger logger, Exception exception);
}
