using System.Diagnostics;
using System.Globalization;
using MailDesk.Desktop.Startup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 應用程式自己重新啟動：啟動新的程序之後一定要走共同的結束流程。關閉主視窗在「縮到系統匣」的設定下只是隱藏它，
/// 舊的程序不會結束，新的程序就永遠等不到單一執行個體。這裡不真的啟動程序，只記錄它會啟動什麼。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class ApplicationRestartTests : IDisposable
{
    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_profileDirectory))
        {
            Directory.Delete(_profileDirectory, recursive: true);
        }
    }

    [Fact]
    public void Restarting_starts_the_new_process_and_then_runs_the_shared_exit_flow()
    {
        List<ProcessStartInfo> started = [];
        var shutdown = new RecordingShutdown();

        Assert.True(Restart(shutdown, startInfo =>
        {
            started.Add(startInfo);
            return true;
        }));

        // 結束流程走過一次：舊的程序會結束，新的程序才取得單一執行個體
        Assert.Equal(1, shutdown.Exits);
        Assert.True(shutdown.IsExiting);

        ProcessStartInfo start = Assert.Single(started);
        Assert.Equal(Environment.ProcessPath, start.FileName);
        Assert.Contains("--restart-after=" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture), start.ArgumentList);
        Assert.Contains("--profile=" + _profileDirectory, start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void A_new_process_that_cannot_be_started_leaves_this_one_running()
    {
        var shutdown = new RecordingShutdown();

        Assert.False(Restart(shutdown, _ => false));

        Assert.Equal(0, shutdown.Exits);
        Assert.False(shutdown.IsExiting);
    }

    private bool Restart(IApplicationShutdown shutdown, Func<ProcessStartInfo, bool> start)
    {
        Directory.CreateDirectory(_profileDirectory);
        var restart = new ApplicationRestart(
            new StartupOptions { ProfileDirectory = _profileDirectory },
            ProfileLayout.Resolve(_profileDirectory),
            shutdown,
            NullLogger<ApplicationRestart>.Instance,
            start);
        return restart.Restart();
    }
}

/// <summary>記錄共同的結束流程被啟動的次數。</summary>
internal sealed class RecordingShutdown : IApplicationShutdown
{
    public bool IsExiting { get; private set; }

    public int Exits { get; private set; }

    public void BeginExit()
    {
        IsExiting = true;
        Exits++;
    }
}
