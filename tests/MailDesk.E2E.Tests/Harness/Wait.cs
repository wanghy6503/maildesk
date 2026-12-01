using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;

namespace MailDesk.E2E.Tests.Harness;

internal static class Wait
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 反覆執行 <paramref name="probe"/> 直到取得結果、逾時，或 <paramref name="giveUp"/> 成立。
    /// 介面元素在建立與關閉期間會短暫無法存取，這類 UI Automation 例外視為「尚未出現」而繼續等待。
    /// </summary>
    public static T? Until<T>(Func<T?> probe, TimeSpan timeout, Func<bool>? giveUp = null)
        where T : class
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            T? result = TryProbe(probe);
            if (result is not null || giveUp?.Invoke() == true || stopwatch.Elapsed >= timeout)
            {
                return result;
            }

            Thread.Sleep(PollInterval);
        }
    }

    private static T? TryProbe<T>(Func<T?> probe)
        where T : class
    {
        try
        {
            return probe();
        }
        catch (Exception exception) when (exception is COMException or ElementNotAvailableException)
        {
            return null;
        }
    }
}
