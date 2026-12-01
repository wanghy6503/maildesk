using System.Windows;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

/// <summary>
/// 整個測試程序共用的 WPF 環境：一條 STA 執行緒、一個合併了設計系統入口字典的應用程式物件與一個主題服務。
/// 每個測試把整段動作放進一次 <see cref="Invoke{T}"/>，平行執行的測試因此不會在中途互相切換外觀設定。
/// </summary>
internal static class WpfThread
{
    private static readonly Lazy<(Dispatcher Dispatcher, ThemeService Theme)> Shared = new(Start);

    public static T Invoke<T>(Func<ThemeService, T> action)
    {
        (Dispatcher dispatcher, ThemeService theme) = Shared.Value;
        return dispatcher.Invoke(() => action(theme));
    }

    public static void Invoke(Action<ThemeService> action) => Invoke(theme =>
    {
        action(theme);
        return true;
    });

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
            Name = "WPF test thread",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }
}
