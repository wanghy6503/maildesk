namespace MailDesk.E2E.Tests.Harness;

public enum AppTheme
{
    System,
    Light,
    Dark,
    HighContrast,
}

/// <summary>
/// 一次啟動的設定。設定檔目錄不在這裡：每次啟動都由測試工具建立全新的暫存目錄，測試無法指向使用者的實際資料。
/// </summary>
internal sealed class AppLaunchOptions
{
    public const string DefaultMainWindowAutomationId = "MailDesk.MainWindow";

    /// <summary>以命令列指定的外觀模式；<see langword="null"/> 表示不指定，由已保存的偏好決定。</summary>
    public AppTheme? Theme { get; init; } = AppTheme.System;

    /// <summary>
    /// 表明這是自動化執行，應用程式不會顯示等待使用者回應的錯誤視窗。
    /// 預設開啟：沒有人會去關閉的視窗只會讓測試卡到逾時。
    /// </summary>
    public bool Unattended { get; init; } = true;

    /// <summary>在設定檔目錄建立之後、應用程式啟動之前呼叫，參數是設定檔目錄；用來預先放入設定檔等內容。</summary>
    public Action<string>? PrepareProfile { get; init; }

    /// <summary>
    /// 把設定檔的「關閉主視窗時」設為結束 MailDesk。預設開啟：產品的預設是縮到系統匣，關閉主視窗之後行程會留著，
    /// 以關閉主視窗結束的測試就停不下來。驗證縮到系統匣的測試關掉它。
    /// </summary>
    public bool CloseMainWindowExits { get; init; } = true;

    /// <summary>附加在固定參數之後；應用程式會拒絕無法辨識的參數，只放它支援的參數。</summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    public string MainWindowAutomationId { get; init; } = DefaultMainWindowAutomationId;

    /// <summary>冷啟動包含 .NET 與 WPF 載入，在忙碌的開發機上可能需要數秒。</summary>
    public TimeSpan MainWindowTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public IReadOnlyList<string> BuildArguments(string profileDirectory) =>
    [
        "--profile", profileDirectory,
        .. Theme is { } theme ? ["--theme", ThemeArgument(theme)] : Array.Empty<string>(),
        .. Unattended ? ["--unattended"] : Array.Empty<string>(),
        .. ExtraArguments,
    ];

    private static string ThemeArgument(AppTheme theme) => theme switch
    {
        AppTheme.System => "system",
        AppTheme.Light => "light",
        AppTheme.Dark => "dark",
        AppTheme.HighContrast => "highcontrast",
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "Unknown theme."),
    };
}
