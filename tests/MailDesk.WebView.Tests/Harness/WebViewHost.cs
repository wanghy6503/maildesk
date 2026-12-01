using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 在專屬 STA 執行緒上承載一個離屏的 WebView2。
/// 父視窗是只處理訊息的視窗（不可見、不在工作列、無法取得前景或焦點），
/// 執行緒以 WPF Dispatcher 提供訊息迴圈；所有 CoreWebView2 呼叫都必須透過 Invoke 系列方法回到這個執行緒。
/// 這台桌面同時有人在使用，因此不呼叫 MoveFocus，也不使用任何真實的鍵盤或滑鼠輸入。
/// </summary>
public sealed class WebViewHost : IAsyncDisposable
{
    // 只處理訊息的視窗以這個特殊值作為父視窗建立
    private static readonly IntPtr MessageOnlyParent = new(-3);

    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;
    private readonly ConcurrentDictionary<int, DateTime> _processes = new();
    private readonly TaskCompletionSource _browserExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private HwndSource? _parentWindow;
    private CoreWebView2Environment? _environment;
    private CoreWebView2Controller? _controller;

    private WebViewHost(Thread thread, Dispatcher dispatcher, string userDataFolder)
    {
        _thread = thread;
        _dispatcher = dispatcher;
        UserDataFolder = userDataFolder;
    }

    public string UserDataFolder { get; }

    public CoreWebView2Environment Environment => _environment ?? throw new InvalidOperationException("The WebView2 environment has not been created.");

    public CoreWebView2 CoreWebView2 => (_controller ?? throw new InvalidOperationException("The WebView2 controller has not been created.")).CoreWebView2;

    /// <summary>這次測試執行中由本主機啟動、仍在執行的 WebView2 程序（以程序識別碼與啟動時間辨識，避免誤認重複使用的識別碼）。</summary>
    public IReadOnlyList<int> RunningTrackedProcesses()
    {
        var running = new List<int>();
        foreach ((int processId, DateTime startTime) in _processes)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (!process.HasExited && process.StartTime == startTime)
                {
                    running.Add(processId);
                }
            }
            catch (ArgumentException)
            {
                // 程序已不存在
            }
        }

        return running;
    }

    public static async Task<WebViewHost> StartAsync(string name, string userDataFolder, string browserArguments)
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = $"WebView2 host ({name})",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        var host = new WebViewHost(thread, await ready.Task, userDataFolder);
        await host.InvokeAsync(() => host.CreateAsync(name, browserArguments));
        return host;
    }

    public Task InvokeAsync(Func<Task> action) => _dispatcher.InvokeAsync(action).Task.Unwrap();

    public Task<T> InvokeAsync<T>(Func<Task<T>> action) => _dispatcher.InvokeAsync(action).Task.Unwrap();

    public Task<T> Invoke<T>(Func<T> action) => _dispatcher.InvokeAsync(action).Task;

    public Task Invoke(Action action) => _dispatcher.InvokeAsync(action).Task;

    public async ValueTask DisposeAsync()
    {
        await Invoke(() =>
        {
            TrackProcesses();
            _controller?.Close();
            _parentWindow?.Dispose();
        });

        // 所有控制項關閉後，整組 WebView2 程序會結束並釋放使用者資料夾；逾時才以記錄的程序識別碼強制結束自己啟動的程序
        try
        {
            await _browserExited.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            KillTrackedProcesses();
        }

        _dispatcher.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(10));
        await DeleteUserDataFolderAsync();
    }

    private async Task CreateAsync(string name, string browserArguments)
    {
        _parentWindow = new HwndSource(new HwndSourceParameters($"MailDesk WebView test host ({name})")
        {
            ParentWindow = MessageOnlyParent,
            WindowStyle = 0,
        });

        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = browserArguments,
            Language = "zh-TW",
            AreBrowserExtensionsEnabled = false,
        };
        _environment = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, UserDataFolder, options);
        _environment.BrowserProcessExited += (_, _) => _browserExited.TrySetResult();
        _environment.ProcessInfosChanged += (_, _) => TrackProcesses();

        _controller = await _environment.CreateCoreWebView2ControllerAsync(_parentWindow.Handle);
        _controller.Bounds = new Rectangle(0, 0, 1024, 768);
        _controller.IsVisible = true;
        TrackProcesses();

        CoreWebView2Settings settings = _controller.CoreWebView2.Settings;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        // SmartScreen 會把造訪的網址送到外部服務；郵件內容與編輯器都不應該觸發任何對外請求
        settings.IsReputationCheckingRequired = false;
    }

    private void TrackProcesses()
    {
        if (_environment is null)
        {
            return;
        }

        foreach (CoreWebView2ProcessInfo info in _environment.GetProcessInfos())
        {
            if (_processes.ContainsKey(info.ProcessId))
            {
                continue;
            }

            try
            {
                using var process = Process.GetProcessById(info.ProcessId);
                _processes.TryAdd(info.ProcessId, process.StartTime);
            }
            catch (ArgumentException)
            {
                // 程序在列舉後立即結束，不需要追蹤
            }
        }
    }

    private void KillTrackedProcesses()
    {
        foreach (int processId in RunningTrackedProcesses())
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                process.Kill();
                process.WaitForExit(TimeSpan.FromSeconds(10));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // 程序已自行結束
            }
        }
    }

    private async Task DeleteUserDataFolderAsync()
    {
        // 程序剛結束時檔案控制代碼可能還沒完全釋放，短暫重試
        for (int attempt = 0; Directory.Exists(UserDataFolder); attempt++)
        {
            try
            {
                Directory.Delete(UserDataFolder, recursive: true);
            }
            catch (Exception exception) when (attempt < 20 && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250);
            }
        }
    }
}
