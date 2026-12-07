using System.ComponentModel;
using System.Diagnostics;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// <see cref="IApplicationRestart"/> 的實作：以目前的執行檔、原本的設定檔、外觀與假語系，加上 <c>--restart-after</c> 與目前的程序識別碼
/// 啟動新的程序，再走共同的結束流程（撰寫中的草稿先保存、所有視窗關閉、背景工作停止、儲存釋放）。新的程序等這個程序結束之後才取得單一執行個體。
/// </summary>
/// <remarks>
/// 一定要走共同的結束流程：關閉主視窗在「縮到系統匣」的設定下只是把它隱藏，舊的程序不會結束，新的程序就會一直等不到單一執行個體。
/// </remarks>
/// <param name="options">這次啟動的參數；新的程序沿用它。</param>
/// <param name="profile">目前的設定檔；新的程序開啟同一個設定檔。</param>
/// <param name="shutdown">共同的結束流程；新的程序啟動之後走它結束這一個。</param>
/// <param name="logger">記錄重新啟動與失敗。</param>
/// <param name="start">啟動新程序的方式；測試改為記錄而不真的啟動程序。</param>
public sealed partial class ApplicationRestart(
    StartupOptions options,
    ProfileLayout profile,
    IApplicationShutdown shutdown,
    ILogger<ApplicationRestart> logger,
    Func<ProcessStartInfo, bool>? start = null) : IApplicationRestart
{
    private readonly Func<ProcessStartInfo, bool> _start = start ?? (startInfo => StartProcess(startInfo, logger));

    public bool Restart()
    {
        if (Environment.ProcessPath is not { } executable)
        {
            LogRestartFailed(logger, null);
            return false;
        }

        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (string argument in StartupArguments.ForRestart(options, profile.Root, Environment.ProcessId))
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!_start(startInfo))
        {
            return false;
        }

        LogRestarting(logger);
        shutdown.BeginExit();
        return true;
    }

    private static bool StartProcess(ProcessStartInfo startInfo, ILogger logger)
    {
        try
        {
            using Process? process = Process.Start(startInfo);
            if (process is not null)
            {
                return true;
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            LogRestartFailed(logger, exception);
            return false;
        }

        LogRestartFailed(logger, null);
        return false;
    }

    /// <summary>
    /// 新的程序在取得單一執行個體之前呼叫：等待舊的程序結束（最多 <see cref="RestartWait.Timeout"/>）。
    /// 這時還沒有日誌與設定檔目錄，逾時只寫到標準錯誤。
    /// </summary>
    /// <returns>舊的程序已結束時為 <see langword="true"/>；逾時為 <see langword="false"/>，呼叫端以「既有的執行個體沒有回應」結束。</returns>
    public static bool WaitForPreviousProcess(int processId)
    {
        using Process current = Process.GetCurrentProcess();
        if (RestartWait.WaitForExit(processId, current.StartTime, RestartWait.Timeout))
        {
            return true;
        }

        Console.Error.WriteLine($"MailDesk: the previous process {processId} did not exit within {RestartWait.Timeout.TotalSeconds} seconds.");
        return false;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Restarting: a new process was started and this one is closing")]
    private static partial void LogRestarting(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The application could not start a new process to restart; it keeps running")]
    private static partial void LogRestartFailed(ILogger logger, Exception? exception);
}
