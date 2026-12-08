using System.Globalization;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 一次量測用的啟動：以隔離的暫存設定檔目錄啟動真正的執行檔，開啟介面停頓監測與量測控制通道
/// （兩者都由環境變數開啟，子程序繼承父程序的環境；本測試行程設定完就還原）。
/// 操作一律使用 UI Automation 的叫用與設值，不送出作業系統層級的輸入，也不把視窗帶到前景。
/// </summary>
internal sealed class PerfLaunch : IDisposable
{
    private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(30);

    private readonly PerfControl? _control;
    private bool _disposed;

    private PerfLaunch(AppSession session, PerfControl? control)
    {
        Session = session;
        Shell = new Shell(session);
        _control = control;
    }

    public AppSession Session { get; }

    public Shell Shell { get; }

    public PerfControl Control => _control
        ?? throw new InvalidOperationException("This launch was started without the measurement control channel.");

    public string ProfileDirectory => Session.ProfileDirectory;

    /// <summary>
    /// 啟動並連上控制通道。<paramref name="prepareProfile"/> 預設放入量測的資料集；
    /// <paramref name="stallThresholdMilliseconds"/> 為 <see langword="null"/> 時不開啟停頓監測。
    /// </summary>
    public static PerfLaunch Start(
        Action<string>? prepareProfile = null,
        int? stallThresholdMilliseconds = 100,
        bool control = true,
        IReadOnlyList<string>? extraArguments = null)
    {
        string? pipe = control ? PerfControl.NewPipeName() : null;
        using (Environment(stallThresholdMilliseconds, pipe))
        {
            var options = new AppLaunchOptions
            {
                Theme = AppTheme.Light,
                PrepareProfile = prepareProfile ?? PerfCorpus.Prepare,
                ExtraArguments = extraArguments ?? [],
                MainWindowTimeout = TimeSpan.FromSeconds(90),
            };
            AppSession session = AppSession.Launch(options);
            try
            {
                return new PerfLaunch(session, pipe is null ? null : PerfControl.Connect(pipe, ControlTimeout));
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }
    }

    /// <summary>把量測的開關放進本行程的環境變數，離開範圍時還原；啟動的子程序繼承它們。</summary>
    public static IDisposable Environment(int? stallThresholdMilliseconds, string? controlPipeName) =>
        new EnvironmentScope(
            (PerfEnvironment.StallVariable, stallThresholdMilliseconds?.ToString(CultureInfo.InvariantCulture)),
            (PerfEnvironment.ControlVariable, controlPipeName));

    /// <summary>應用程式至今寫下的日誌（所有檔案）。</summary>
    public string ReadLog() => ReadLog(ProfileDirectory);

    public static string ReadLog(string profileDirectory)
    {
        string logs = Path.Combine(profileDirectory, "logs");
        if (!Directory.Exists(logs))
        {
            return string.Empty;
        }

        var text = new System.Text.StringBuilder();
        foreach (string file in Directory.GetFiles(logs, "*.log").Order(StringComparer.Ordinal))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            text.Append(reader.ReadToEnd());
        }

        return text.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _control?.Dispose();
        Session.Dispose();
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly (string Name, string? Previous)[] _previous;

        public EnvironmentScope(params (string Name, string? Value)[] values)
        {
            _previous = [.. values.Select(pair => (pair.Name, System.Environment.GetEnvironmentVariable(pair.Name)))];
            foreach ((string name, string? value) in values)
            {
                System.Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach ((string name, string? previous) in _previous)
            {
                System.Environment.SetEnvironmentVariable(name, previous);
            }
        }
    }
}

/// <summary>量測開關的環境變數名稱；與產品中的定義相同，測試不引用應用程式的組件。</summary>
internal static class PerfEnvironment
{
    public const string StallVariable = "MAILDESK_PERF_UI_STALL_MS";

    public const string ControlVariable = "MAILDESK_PERF_CONTROL_PIPE";

    /// <summary>停頓監測開啟時寫下的那一行；測試以它判斷監測有沒有在執行。</summary>
    public const string StallMonitoringStarted = "UI stall monitoring is on";

    /// <summary>一次停頓的記錄。</summary>
    public const string StallEntry = "UI stall of";
}
