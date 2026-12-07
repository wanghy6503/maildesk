using System.Diagnostics;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Tests.Startup;

/// <summary>
/// 重新啟動時新的程序等待舊的程序結束：以測試啟動的子程序（只對本機回送位址送出回應要求的 ping）代替舊的程序。
/// </summary>
public sealed class RestartWaitTests
{
    private static readonly string Ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");

    [Fact]
    public void Waiting_returns_once_the_process_exits()
    {
        using Process process = StartPing(count: 2);
        DateTime startedBefore = DateTime.Now.AddSeconds(1);

        var stopwatch = Stopwatch.StartNew();
        bool exited = RestartWait.WaitForExit(process.Id, startedBefore, TimeSpan.FromSeconds(20));

        Assert.True(exited);
        Assert.True(process.HasExited);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void Waiting_gives_up_after_the_timeout_while_the_process_keeps_running()
    {
        using Process process = StartPing(count: 60);
        try
        {
            var stopwatch = Stopwatch.StartNew();
            bool exited = RestartWait.WaitForExit(process.Id, DateTime.Now.AddSeconds(1), TimeSpan.FromMilliseconds(300));

            Assert.False(exited);
            Assert.False(process.HasExited);
            Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(10));
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    [Fact]
    public void A_process_that_no_longer_exists_does_not_delay_the_start()
    {
        int processId;
        using (Process process = StartPing(count: 1))
        {
            processId = process.Id;
            process.WaitForExit();
        }

        Assert.True(RestartWait.WaitForExit(processId, DateTime.Now, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void A_process_started_after_the_new_one_is_a_reused_identifier_and_is_not_waited_for()
    {
        DateTime startedBefore = DateTime.Now.AddSeconds(-5);
        using Process process = StartPing(count: 60);
        try
        {
            var stopwatch = Stopwatch.StartNew();

            Assert.True(RestartWait.WaitForExit(process.Id, startedBefore, TimeSpan.FromSeconds(20)));
            Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
            Assert.False(process.HasExited);
        }
        finally
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    private static Process StartPing(int count)
    {
        var start = new ProcessStartInfo(Ping)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("-n");
        start.ArgumentList.Add(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        start.ArgumentList.Add("127.0.0.1");
        Process process = Process.Start(start) ?? throw new InvalidOperationException("The test process did not start.");

        // 讀走輸出，子程序不會因為管道緩衝區滿了而停住
        process.BeginOutputReadLine();
        return process;
    }
}
