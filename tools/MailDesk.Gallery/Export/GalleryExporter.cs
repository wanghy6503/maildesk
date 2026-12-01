using System.IO;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.Gallery.Export;

/// <summary>
/// 把每個頁面在每一組外觀設定下輸出成 PNG。每個頁面只建立一次，再逐一切換外觀設定後截圖，
/// 所以截圖同時驗證了頁面會隨設定即時更新。任何頁面失敗都會被記錄並繼續輸出其餘頁面。
/// </summary>
internal sealed class GalleryExporter(MainWindow window, ThemeService theme, IReadOnlyList<GalleryPage> pages)
{
    private Exception? _dispatcherError;

    /// <returns>全部成功時為 0，有任何頁面失敗時為 1。</returns>
    public async Task<int> RunAsync(ExportOptions options)
    {
        Directory.CreateDirectory(options.Directory);
        GalleryPage[] selected = options.PageIds is null ? [.. pages] : [.. options.PageIds.Select(id =>
            pages.FirstOrDefault(page => page.Id == id) ?? throw new ArgumentException($"There is no gallery page with the id '{id}'."))];
        AppearanceSettings[] combinations =
        [
            .. from themePreference in options.Themes
               from accent in options.Accents
               from density in options.Densities
               from fontScale in options.FontScales
               select new AppearanceSettings(themePreference, accent, density, fontScale),
        ];

        List<string> failures = [];
        int written = 0;
        window.Dispatcher.UnhandledException += OnDispatcherError;
        try
        {
            foreach (GalleryPage page in selected)
            {
                try
                {
                    window.Display(page);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    failures.Add($"{page.Id}: the page could not be created: {exception.Message}");
                    continue;
                }

                // 有些頁面在載入之後才開啟要展示的內容（例如對話框），而且帶有進場的轉場。
                // 等它們完成，第一張截圖才不會拍到開啟之前或轉場到一半的畫面
                await Settle(waitForComposition: true);

                IGalleryExportStates? stateful = window.PageHost.Child as IGalleryExportStates;
                string?[] states = stateful is null ? [null] : [.. stateful.ExportStates];
                foreach ((AppearanceSettings settings, string? state) in combinations.SelectMany(settings => states.Select(state => (settings, state))))
                {
                    string file = Path.Combine(options.Directory, ExportOptions.FileName(page.Id, settings, state == states[0] ? null : state));
                    try
                    {
                        theme.Apply(settings);
                        if (stateful is not null && state is not null)
                        {
                            await stateful.ShowExportStateAsync(state);
                        }

                        await Settle(page.Attribute.CaptureFromWindow);
                        if (_dispatcherError is { } error)
                        {
                            _dispatcherError = null;
                            throw error;
                        }

                        if (page.Attribute.CaptureFromWindow)
                        {
                            Capture.SaveWindow(window, file);
                        }
                        else
                        {
                            Capture.SaveElement(window.PageHost, file);
                        }

                        written++;
                        Console.WriteLine(file);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        failures.Add($"{page.Id} ({Path.GetFileName(file)}): {exception.Message}");
                    }
                }
            }
        }
        finally
        {
            window.Dispatcher.UnhandledException -= OnDispatcherError;
        }

        Console.WriteLine($"{written} screenshot(s) written to {options.Directory}.");
        foreach (string failure in failures)
        {
            Console.Error.WriteLine("FAILED " + failure);
        }

        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>等版面與繪製完成；擷取視窗或頁面剛載入時，再多等轉場結束與系統合成器畫出新的畫面。</summary>
    private static async Task Settle(bool waitForComposition)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (waitForComposition)
        {
            await Task.Delay(400);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _dispatcherError ??= e.Exception;
        e.Handled = true;
    }
}
