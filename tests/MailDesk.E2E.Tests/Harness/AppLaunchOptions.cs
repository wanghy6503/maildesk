namespace MailDesk.E2E.Tests.Harness;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>
/// 一次啟動的設定。設定檔目錄不在這裡：每次啟動都由測試工具建立全新的暫存目錄，測試無法指向使用者的實際資料。
/// </summary>
internal sealed class AppLaunchOptions
{
    public const string DefaultMainWindowAutomationId = "MailDesk.MainWindow";

    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>附加在固定參數之後；應用程式會拒絕無法辨識的參數，只放它支援的參數。</summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    public string MainWindowAutomationId { get; init; } = DefaultMainWindowAutomationId;

    /// <summary>冷啟動包含 .NET 與 WPF 載入，在忙碌的開發機上可能需要數秒。</summary>
    public TimeSpan MainWindowTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public IReadOnlyList<string> BuildArguments(string profileDirectory) =>
        ["--profile", profileDirectory, "--theme", ThemeArgument(Theme), .. ExtraArguments];

    private static string ThemeArgument(AppTheme theme) => theme switch
    {
        AppTheme.System => "system",
        AppTheme.Light => "light",
        AppTheme.Dark => "dark",
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "Unknown theme."),
    };
}
