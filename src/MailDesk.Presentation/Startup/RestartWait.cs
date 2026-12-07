using System.ComponentModel;
using System.Diagnostics;

namespace MailDesk.Presentation.Startup;

/// <summary>
/// 重新啟動時，新的程序在取得單一執行個體之前等待舊的程序結束；否則新的程序會被當成「第二次啟動」而把參數轉送回即將結束的舊程序。
/// </summary>
public static class RestartWait
{
    /// <summary>新的程序最多等待舊的程序結束的時間；逾時以「既有的執行個體沒有回應」結束。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 等待程序結束。
    /// </summary>
    /// <param name="processId">舊程序的識別碼。</param>
    /// <param name="startedBefore">
    /// 舊程序一定在這個時間之前啟動（新程序自己的啟動時間）。同一個識別碼的程序在這之後才啟動，表示舊程序已經結束、識別碼被重新分配，
    /// 不等待它。
    /// </param>
    /// <param name="timeout">最多等待的時間。</param>
    /// <returns>
    /// 程序已結束（或識別碼已不存在、已被重新分配、無法取得它的狀態）時為 <see langword="true"/>；時限內沒有結束時為 <see langword="false"/>。
    /// </returns>
    public static bool WaitForExit(int processId, DateTime startedBefore, TimeSpan timeout)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return true;
        }

        using (process)
        {
            try
            {
                if (process.StartTime > startedBefore)
                {
                    return true;
                }

                return process.WaitForExit(timeout);
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // 程序在查詢之間結束，或屬於其他使用者而無法開啟：都不是這位使用者正在結束的 MailDesk
                return true;
            }
        }
    }
}
