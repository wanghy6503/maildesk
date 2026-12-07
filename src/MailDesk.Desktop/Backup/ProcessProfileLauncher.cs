using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using MailDesk.Presentation.Backup;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Backup;

/// <summary>
/// <see cref="IProfileLauncher"/> 的桌面實作：以 <c>--profile</c> 啟動同一個執行檔（不經過命令列殼層，參數各自傳遞）。
/// 不同的設定檔各自有一個執行個體，新的程序不會被當成目前這個設定檔的第二次啟動。
/// </summary>
internal sealed partial class ProcessProfileLauncher(ILogger<ProcessProfileLauncher> logger) : IProfileLauncher
{
    public bool Open(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        if (Environment.ProcessPath is not { } executable)
        {
            return false;
        }

        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--profile");
        start.ArgumentList.Add(profileDirectory);
        try
        {
            using Process? process = Process.Start(start);
            return process is not null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            LaunchFailed(logger, exception.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Another MailDesk instance for the restored profile could not be started ({ErrorKind})")]
    private static partial void LaunchFailed(ILogger logger, string errorKind);
}
