using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.Gallery.Export;

namespace MailDesk.Gallery;

/// <summary>
/// 設計系統的 Gallery。不帶參數時開啟互動式視窗；帶 <c>--export 目錄</c> 時把頁面批次輸出成 PNG 後結束，
/// 其餘選項見 <see cref="ExportOptions"/>。輸出時視窗不取得焦點，截圖只取 Gallery 自己的畫面。
/// </summary>
public partial class App : Application
{
    // 與應用程式物件同生命週期，在結束時釋放
    private static ThemeService? _theme;

    /// <summary>Gallery 的主題服務；頁面以它取得目前的實際色值並訂閱變更。</summary>
    public static ThemeService Theme => _theme ?? throw new InvalidOperationException("The gallery has not started.");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ExportOptions? options;
        try
        {
            options = ExportOptions.Parse(e.Args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Shutdown(2);
            return;
        }

        _theme = new ThemeService(this);
        IReadOnlyList<GalleryPage> pages = PageCatalog.Discover(typeof(App).Assembly);
        var window = new MainWindow(pages, _theme);
        _theme.Attach(window);
        MainWindow = window;

        if (options is null)
        {
            window.Show();
            return;
        }

        // 使用者同時在用這台電腦：視窗出現但不取得焦點、不設為最上層，也不送出任何輸入
        window.ShowActivated = false;
        window.Show();
        _ = ExportAsync(window, pages, options);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _theme?.Dispose();
        base.OnExit(e);
    }

    private async Task ExportAsync(MainWindow window, IReadOnlyList<GalleryPage> pages, ExportOptions options)
    {
        int exitCode;
        try
        {
            exitCode = await new GalleryExporter(window, _theme!, pages).RunAsync(options);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            exitCode = 2;
        }

        Shutdown(exitCode);
    }
}
