using System.Windows;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 網頁區測試共用的 WPF 環境：一條 STA 執行緒、一個合併了設計系統入口字典的應用程式物件與一個主題服務，
/// 與應用程式啟動時的設定相同。這個測試專案的測試依序執行，所以切換外觀設定不會影響其他測試。
/// </summary>
internal static class RegionApp
{
    private static readonly Lazy<(Dispatcher Dispatcher, ThemeService Theme)> Shared = new(Start);

    public static Task<T> InvokeAsync<T>(Func<ThemeService, Task<T>> action)
    {
        (Dispatcher dispatcher, ThemeService theme) = Shared.Value;
        return dispatcher.InvokeAsync(() => action(theme)).Task.Unwrap();
    }

    public static Task InvokeAsync(Func<ThemeService, Task> action)
    {
        (Dispatcher dispatcher, ThemeService theme) = Shared.Value;
        return dispatcher.InvokeAsync(() => action(theme)).Task.Unwrap();
    }

    public static Task<T> Invoke<T>(Func<ThemeService, T> action)
    {
        (Dispatcher dispatcher, ThemeService theme) = Shared.Value;
        return dispatcher.InvokeAsync(() => action(theme)).Task;
    }

    private static (Dispatcher, ThemeService) Start()
    {
        var ready = new TaskCompletionSource<(Dispatcher, ThemeService)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                application.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(ThemeService.EntryDictionaryUri) });
                ready.SetResult((Dispatcher.CurrentDispatcher, new ThemeService(application)));
            }
            catch (Exception exception)
            {
                ready.SetException(exception);
                return;
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "Web region test thread",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
}
