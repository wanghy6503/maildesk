using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 一次真實的應用程式執行：以全新的暫存設定檔目錄啟動、透過 UI Automation 操作、截圖，最後關閉並清理。
/// 一律以 using 包住；不論測試成功、失敗或中途丟出例外，處置後都不會留下本次啟動的行程與設定檔目錄。
/// </summary>
internal sealed class AppSession : IDisposable
{
    public static readonly TimeSpan DefaultFindTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultCloseTimeout = TimeSpan.FromSeconds(10);

    // 強制結束後，系統釋放行程與檔案控制代碼所需的時間
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    private readonly UIA3Automation _automation;
    private readonly Process _process;
    private bool _disposed;
    private bool _ownsProfile = true;

    private AppSession(UIA3Automation automation, Process process, string profileDirectory, Window mainWindow, nint mainWindowHandle)
    {
        _automation = automation;
        _process = process;
        ProfileDirectory = profileDirectory;
        MainWindow = mainWindow;
        MainWindowHandle = mainWindowHandle;
    }

    public int ProcessId => _process.Id;

    public bool HasExited => _process.HasExited;

    public string ProfileDirectory { get; }

    public Window MainWindow { get; }

    public nint MainWindowHandle { get; }

    /// <summary>主視窗目前是不是顯示的；縮到系統匣或以背景啟動時為 <see langword="false"/>。</summary>
    public bool MainWindowIsVisible => NativeMethods.IsWindowVisible(MainWindowHandle);

    public static AppSession Launch(AppLaunchOptions? options = null)
    {
        options ??= new AppLaunchOptions();
        DpiAwareness.Ensure();

        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);
        try
        {
            options.PrepareProfile?.Invoke(profileDirectory);
        }
        catch
        {
            DeleteDirectory(profileDirectory);
            throw;
        }

        return Start(options, profileDirectory);
    }

    /// <summary>
    /// 以同一個設定檔目錄再啟動一次，用來驗證保存的設定在重新啟動後生效。
    /// 呼叫前這個執行個體的行程必須已經結束；設定檔目錄的清理轉交給新的執行個體。
    /// </summary>
    public AppSession Relaunch(AppLaunchOptions? options = null)
    {
        if (!_process.HasExited)
        {
            throw new InvalidOperationException("Close the running instance before relaunching with the same profile directory.");
        }

        _ownsProfile = false;
        return Start(options ?? new AppLaunchOptions(), ProfileDirectory);
    }

    private static AppSession Start(AppLaunchOptions options, string profileDirectory)
    {
        DpiAwareness.Ensure();
        if (options.CloseMainWindowExits)
        {
            ProfileSettings.EnsureCloseExits(profileDirectory);
        }

        string executable = BuildOutput.ExecutablePath;
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("The MailDesk executable was not found; build the test project so that it builds the application.", executable);
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        foreach (string argument in options.BuildArguments(profileDirectory))
        {
            startInfo.ArgumentList.Add(argument);
        }

        var automation = new UIA3Automation();
        Process? process = null;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Process.Start returned no process for {executable}.");

            var stopwatch = Stopwatch.StartNew();
            Process started = process;
            Window? mainWindow = Wait.Until(
                () => FindTopLevelWindows(automation, started.Id)
                    .FirstOrDefault(window => window.Properties.AutomationId.ValueOrDefault == options.MainWindowAutomationId),
                options.MainWindowTimeout,
                giveUp: () => started.HasExited);

            if (mainWindow is null)
            {
                string reason = process.HasExited
                    ? $"the process exited with code {process.ExitCode} after {stopwatch.Elapsed.TotalSeconds:0.0}s"
                    : $"it did not appear within {stopwatch.Elapsed.TotalSeconds:0.0}s (timeout {options.MainWindowTimeout.TotalSeconds:0.0}s); "
                      + $"top-level windows of the process: {DescribeTopLevelWindows(automation, process.Id)}";
                throw new AppLaunchException(
                    $"MailDesk (pid {process.Id}) did not show a window with automation id '{options.MainWindowAutomationId}': {reason}. "
                    + $"Command line: \"{executable}\" {string.Join(' ', startInfo.ArgumentList)}",
                    process.Id,
                    profileDirectory);
            }

            return new AppSession(automation, process, profileDirectory, mainWindow, mainWindow.Properties.NativeWindowHandle.Value);
        }
        catch
        {
            if (process is not null)
            {
                KillProcessTree(process);
                process.Dispose();
            }

            automation.Dispose();
            DeleteDirectory(profileDirectory);
            throw;
        }
    }

    /// <summary>
    /// 以指定的參數啟動應用程式並等它自己結束，回傳結束代碼與標準錯誤的內容。
    /// 用於不會開啟視窗的啟動：參數被拒絕，或同一個設定檔已有執行個體時把參數轉交後就結束。
    /// 呼叫端自行決定設定檔目錄，而且必須是暫存位置；時限內沒有結束時，強制結束整個行程樹並丟出例外。
    /// 自動化旗標一律放在最前面，應用程式因此不會顯示等待使用者的錯誤視窗。
    /// </summary>
    public static (int ExitCode, string StandardError) RunToExit(IReadOnlyList<string> arguments, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? DefaultCloseTimeout + DefaultCloseTimeout;
        string executable = BuildOutput.ExecutablePath;
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            RedirectStandardError = true,
        };
        string[] unattendedArguments = ["--unattended", .. arguments];
        foreach (string argument in unattendedArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Process.Start returned no process for {executable}.");
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(limit))
        {
            KillProcessTree(process);
            throw new TimeoutException(
                $"MailDesk (pid {process.Id}) was expected to exit on its own but was still running after {limit.TotalSeconds:0.0}s; the process tree was killed. "
                + $"Arguments: {string.Join(' ', arguments)}");
        }

        process.WaitForExit();
        return (process.ExitCode, standardError.GetAwaiter().GetResult());
    }

    /// <summary>
    /// 依自動化識別碼尋找元素：搜尋本行程所有最上層視窗（主視窗、對話方塊、其他視窗）本身與其子孫。
    /// </summary>
    public AutomationElement FindElement(string automationId, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? DefaultFindTimeout;
        return TryFindElement(automationId, limit) ?? throw new TimeoutException(
            $"No element with automation id '{automationId}' was found in any top-level window of MailDesk (pid {_process.Id}) within {limit.TotalSeconds:0.0}s"
            + (_process.HasExited ? $"; the process exited with code {_process.ExitCode}." : "."));
    }

    /// <summary>目前擁有鍵盤焦點的元素；桌面上沒有任何元素擁有焦點時為 <see langword="null"/>。</summary>
    public AutomationElement? FocusedElement()
    {
        try
        {
            return _automation.FocusedElement();
        }
        catch (Exception exception) when (exception is COMException or ElementNotAvailableException)
        {
            return null;
        }
    }

    /// <summary>從一個元素往上走到最上層視窗的所有祖先，由近而遠。</summary>
    public IEnumerable<AutomationElement> AncestorsOf(AutomationElement element)
    {
        ITreeWalker walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement desktop = _automation.GetDesktop();
        for (AutomationElement? node = element; node is not null && !node.Equals(desktop); node = walker.GetParent(node))
        {
            yield return node;
        }
    }

    /// <summary>同 <see cref="FindElement"/>，但找不到時回傳 <see langword="null"/>，用於「不應該存在」的檢查。</summary>
    public AutomationElement? TryFindElement(string automationId, TimeSpan? timeout = null) =>
        Wait.Until(
            () => FindTopLevelWindows(_automation, _process.Id)
                .Select(window => window.Properties.AutomationId.ValueOrDefault == automationId
                    ? window
                    : window.FindFirstDescendant(condition => condition.ByAutomationId(automationId)))
                .FirstOrDefault(found => found is not null),
            timeout ?? DefaultFindTimeout,
            giveUp: () => _process.HasExited);

    /// <summary>
    /// 擷取主視窗，或擷取 <paramref name="element"/> 所在的最上層視窗中屬於該元素的區域，
    /// 寫入 artifacts 下以測試類別分組的截圖目錄；同名檔案會被覆寫。回傳檔案路徑。
    /// </summary>
    public string CaptureScreenshot(string name, AutomationElement? element = null)
    {
        string path = GetScreenshotPath(name);
        if (element is null)
        {
            ScreenCapture.CaptureWindow(MainWindowHandle, path);
        }
        else
        {
            ScreenCapture.CaptureWindow(GetHostWindowHandle(element), path, element.BoundingRectangle);
        }

        return path;
    }

    /// <summary>
    /// 給測試在失敗路徑呼叫：盡力擷取主視窗，本身絕不丟出例外，以免蓋掉原本的失敗原因。
    /// 成功時回傳檔案路徑。
    /// </summary>
    public string? TryCaptureDiagnosticScreenshot(string name)
    {
        try
        {
            return _process.HasExited ? null : CaptureScreenshot(name + ".failure");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// 像使用者按下標題列的關閉按鈕一樣關閉主視窗，但不等待行程結束。
    /// 驗證「縮到系統匣」的測試用它：關閉之後行程應該還在執行。
    /// </summary>
    public void CloseMainWindow()
    {
        if (!_process.HasExited)
        {
            NativeMethods.PostMessage(MainWindowHandle, NativeMethods.WmSysCommand, NativeMethods.ScClose, 0);
        }
    }

    /// <summary>等待行程結束；時限內結束時為 <see langword="true"/>，仍在執行時為 <see langword="false"/>。</summary>
    public bool WaitForExit(TimeSpan timeout) => _process.WaitForExit(timeout);

    /// <summary>
    /// 像使用者按下標題列的關閉按鈕一樣關閉主視窗，等待行程結束並回傳結束代碼。
    /// 時限內沒有結束時，強制結束整個行程樹並丟出例外。
    /// </summary>
    public int Close(TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? DefaultCloseTimeout;
        if (!_process.HasExited)
        {
            // 視窗可能在這之間自行關閉，送出失敗不代表關閉失敗，以行程是否結束為準
            NativeMethods.PostMessage(MainWindowHandle, NativeMethods.WmSysCommand, NativeMethods.ScClose, 0);
        }

        if (!_process.WaitForExit(limit))
        {
            KillProcessTree(_process);
            throw new TimeoutException(
                $"MailDesk (pid {_process.Id}) did not exit within {limit.TotalSeconds:0.0}s after its main window was asked to close; the process tree was killed.");
        }

        // 無參數的等待會確保結束代碼與輸出都已就緒
        _process.WaitForExit();
        return _process.ExitCode;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        KillProcessTree(_process);
        _process.Dispose();
        _automation.Dispose();
        if (_ownsProfile)
        {
            DeleteDirectory(ProfileDirectory);
        }
    }

    private static string GetScreenshotPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"Screenshot name '{name}' is not a valid file name.", nameof(name));
        }

        string testClass = TestContext.Current.TestClass?.TestClassSimpleName ?? "Unknown";
        return Path.Combine(BuildOutput.ScreenshotDirectory, testClass, name + ".png");
    }

    private static Window[] FindTopLevelWindows(UIA3Automation automation, int processId) =>
        [.. automation.GetDesktop()
            .FindAllChildren(condition => condition.ByProcessId(processId))
            .Select(element => element.AsWindow())];

    private static string DescribeTopLevelWindows(UIA3Automation automation, int processId)
    {
        try
        {
            Window[] windows = FindTopLevelWindows(automation, processId);
            return windows.Length == 0
                ? "none"
                : string.Join(", ", windows.Select(window =>
                    $"'{window.Properties.AutomationId.ValueOrDefault}' titled '{window.Properties.Name.ValueOrDefault}'"));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $"unavailable ({exception.GetType().Name})";
        }
    }

    /// <summary>
    /// 繪製這個元素的視窗。飛出面板與選單有自己的視窗，但在自動化的樹中仍然掛在主視窗底下，
    /// 因此取最近的、自己就是一個視窗的祖先，而不是最上層的那一個。
    /// </summary>
    private nint GetHostWindowHandle(AutomationElement element)
    {
        var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
        AutomationElement desktop = _automation.GetDesktop();
        for (AutomationElement? node = element; node is not null && !node.Equals(desktop); node = walker.GetParent(node))
        {
            if (node.Properties.NativeWindowHandle.ValueOrDefault is { } handle && handle != 0)
            {
                return handle;
            }
        }

        return MainWindowHandle;
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.WaitForExit(KillTimeout);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // 行程已在檢查與強制結束之間自行結束
        }
    }

    private static void DeleteDirectory(string path)
    {
        // 行程剛結束時，系統可能還沒釋放它開啟的檔案（網頁區的子行程在負載高時要幾秒才結束），短暫重試
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 25)
            {
                Thread.Sleep(200);
            }
        }
    }
}
