using MailDesk.Core.Diagnostics;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Diagnostics;

/// <summary>健康檢查的替身：最近的結果由測試設定；手動的檢查在測試呼叫 <see cref="Finish"/> 或 <see cref="Fail"/> 之前不會結束。</summary>
internal sealed class FakeHealth : IHealthCheckService
{
    private TaskCompletionSource<HealthCheckReport>? _pending;

    public event EventHandler? Changed;

    public HealthCheckReport? Latest { get; set; }

    public List<HealthCheckDepth> Runs { get; } = [];

    public async Task<HealthCheckReport> RunAsync(HealthCheckDepth depth, CancellationToken cancellationToken = default)
    {
        Runs.Add(depth);
        _pending = new TaskCompletionSource<HealthCheckReport>();
        return await _pending.Task.WaitAsync(cancellationToken);
    }

    public void Finish(HealthCheckReport report)
    {
        Latest = report;
        _pending!.SetResult(report);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Fail(Exception exception) => _pending!.SetException(exception);

    /// <summary>模擬背景完成的檢查。</summary>
    public void Publish(HealthCheckReport report)
    {
        Latest = report;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeExport : IDiagnosticsExportService
{
    private TaskCompletionSource<DiagnosticsExportResult>? _pending;

    public DiagnosticsExportPlan Plan { get; set; } = new(
        [DiagnosticsExportPart.Environment, DiagnosticsExportPart.HealthCheck, DiagnosticsExportPart.Logs, DiagnosticsExportPart.Settings, DiagnosticsExportPart.DatabaseStatistics],
        3);

    public List<string> Exported { get; } = [];

    public string SuggestFileName() => "MailDesk-diagnostics-20261224-1530.zip";

    public Task<DiagnosticsExportPlan> PlanAsync(CancellationToken cancellationToken = default) => Task.FromResult(Plan);

    public async Task<DiagnosticsExportResult> ExportAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        Exported.Add(destinationPath);
        _pending = new TaskCompletionSource<DiagnosticsExportResult>();
        return await _pending.Task.WaitAsync(cancellationToken);
    }

    public void Finish(DiagnosticsExportResult result) => _pending!.SetResult(result);

    public void Fail(Exception exception) => _pending!.SetException(exception);
}

/// <summary>詳細記錄的替身：開啟持續 30 分鐘，以測試的時間計算；可以讓保存失敗。</summary>
internal sealed class FakeVerbose(TimeProvider time) : IVerboseLogging
{
    public event EventHandler? Changed;

    public DateTimeOffset? ActiveUntil { get; private set; }

    public bool FailSaving { get; set; }

    public void Enable()
    {
        if (FailSaving)
        {
            throw new IOException("settings locked");
        }

        ActiveUntil = time.GetUtcNow() + VerboseLoggingPeriod.Duration;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Disable()
    {
        ActiveUntil = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>模擬時間到自動關閉。</summary>
    public void Expire() => Disable();
}

internal sealed class FakeDiagnosticsDialogs : IDiagnosticsFileDialogs
{
    public string? Destination { get; set; } = @"D:\Support\MailDesk-diagnostics-20261224-1530.zip";

    public List<string> Calls { get; } = [];

    public string? ChooseExportDestination(string suggestedFileName)
    {
        Calls.Add(suggestedFileName);
        return Destination;
    }
}

/// <summary>「診斷」頁的測試環境：服務都是替身，介面執行緒的通知立即執行，介面文字是台灣繁體中文，當地時區是 UTC+8。</summary>
internal sealed class DiagnosticsHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public DiagnosticsHarness()
    {
        Verbose = new FakeVerbose(Time);
        Context = new SettingsCenterPageContext(() => null, (page, item) => Shown.Add((page, item)), Lifetime.Token);
        Services = new DiagnosticsPageServices(Health, Export, Verbose, Dialogs, Time, new InlineSynchronizationContext())
        {
            Accounts = new FakeDirectory(),
            ReportFailure = Failures.Add,
        };
    }

    public FakeHealth Health { get; } = new();

    public FakeExport Export { get; } = new();

    public FakeVerbose Verbose { get; }

    public FakeDiagnosticsDialogs Dialogs { get; } = new();

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public CancellationTokenSource Lifetime { get; } = new();

    public SettingsCenterPageContext Context { get; }

    public DiagnosticsPageServices Services { get; }

    public List<(string Page, string? Item)> Shown { get; } = [];

    public List<Exception> Failures { get; } = [];

    public DiagnosticsPageViewModel Create() => new(Services, Context);

    public void Dispose()
    {
        Lifetime.Dispose();
        _culture.Dispose();
    }
}
