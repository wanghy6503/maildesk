using MailDesk.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Core.Tests.Updates;

/// <summary>
/// 更新的狀態機：檢查、下載與套用的順序，以及失敗時的行為。實際的動作由假的後端取代，
/// 因此不需要安裝過的應用程式，也不會對外連線。
/// </summary>
public sealed class UpdateServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public async Task An_update_source_that_is_not_configured_leaves_the_service_unavailable_and_does_nothing()
    {
        FakeBackend backend = new() { IsAvailable = false, NextVersion = "2.0.0" };
        UpdateService service = Create(backend);

        await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.False(service.IsAvailable);
        Assert.Equal(0, backend.Checks);
        Assert.Equal(UpdateState.Idle, service.Status.State);
        Assert.Null(service.Status.LastCheckedAt);
    }

    [Fact]
    public async Task Checking_when_a_newer_version_exists_reports_it_and_records_the_time()
    {
        FakeBackend backend = new() { NextVersion = "2.0.0" };
        UpdateService service = Create(backend);
        int changes = 0;
        service.StatusChanged += (_, _) => changes++;

        await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.UpdateAvailable, service.Status.State);
        Assert.Equal("2.0.0", service.Status.AvailableVersion);
        Assert.Equal(Now, service.Status.LastCheckedAt);

        // 進入檢查中與回報結果各通知一次
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Checking_when_there_is_nothing_newer_reports_up_to_date()
    {
        UpdateService service = Create(new FakeBackend { NextVersion = null });

        await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.UpToDate, service.Status.State);
        Assert.Null(service.Status.AvailableVersion);
        Assert.Equal(Now, service.Status.LastCheckedAt);
    }

    [Fact]
    public async Task A_failed_check_does_not_throw_and_can_be_tried_again()
    {
        FakeBackend backend = new() { CheckFailure = new HttpRequestException("unreachable") };
        UpdateService service = Create(backend);

        await service.CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateState.Failed, service.Status.State);

        backend.CheckFailure = null;
        backend.NextVersion = "2.0.0";
        await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.UpdateAvailable, service.Status.State);
    }

    [Fact]
    public async Task Downloading_reports_progress_and_ends_ready_to_apply()
    {
        FakeBackend backend = new() { NextVersion = "2.0.0", ProgressSteps = [10, 60, 100] };
        UpdateService service = Create(backend);
        List<int> seen = [];
        service.StatusChanged += (_, _) =>
        {
            if (service.Status.State == UpdateState.Downloading)
            {
                seen.Add(service.Status.DownloadPercent);
            }
        };

        await service.CheckAsync(TestContext.Current.CancellationToken);
        await service.DownloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal([0, 10, 60, 100], seen);
        Assert.Equal(UpdateState.ReadyToApply, service.Status.State);
        Assert.Equal("2.0.0", service.Status.AvailableVersion);
    }

    [Fact]
    public async Task Downloading_before_a_version_was_found_does_nothing()
    {
        FakeBackend backend = new();
        UpdateService service = Create(backend);

        await service.DownloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, backend.Downloads);
        Assert.Equal(UpdateState.Idle, service.Status.State);
    }

    [Fact]
    public async Task A_failed_download_keeps_the_version_so_that_it_can_be_tried_again()
    {
        FakeBackend backend = new() { NextVersion = "2.0.0", DownloadFailure = new IOException("disk full") };
        UpdateService service = Create(backend);

        await service.CheckAsync(TestContext.Current.CancellationToken);
        await service.DownloadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateState.Failed, service.Status.State);
        Assert.Equal("2.0.0", service.Status.AvailableVersion);
    }

    [Fact]
    public async Task Checking_again_while_a_download_is_waiting_to_be_applied_is_ignored()
    {
        FakeBackend backend = new() { NextVersion = "2.0.0" };
        UpdateService service = Create(backend);

        await service.CheckAsync(TestContext.Current.CancellationToken);
        await service.DownloadAsync(TestContext.Current.CancellationToken);
        await service.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, backend.Checks);
        Assert.Equal(UpdateState.ReadyToApply, service.Status.State);
    }

    [Fact]
    public async Task Applying_is_only_possible_after_a_download_and_does_not_exit_the_process_itself()
    {
        FakeBackend backend = new() { NextVersion = "2.0.0" };
        UpdateService service = Create(backend);

        Assert.False(service.ApplyAndRestart());

        await service.CheckAsync(TestContext.Current.CancellationToken);
        Assert.False(service.ApplyAndRestart());

        await service.DownloadAsync(TestContext.Current.CancellationToken);
        Assert.True(service.ApplyAndRestart());
        Assert.Equal(1, backend.Applies);
    }

    private static UpdateService Create(FakeBackend backend) =>
        new(backend, new FixedTime(Now), NullLogger<UpdateService>.Instance);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeBackend : IUpdateBackend
    {
        public bool IsAvailable { get; set; } = true;

        public string CurrentVersion => "1.0.0";

        public string? NextVersion { get; set; }

        public Exception? CheckFailure { get; set; }

        public Exception? DownloadFailure { get; set; }

        public IReadOnlyList<int> ProgressSteps { get; set; } = [];

        public int Checks { get; private set; }

        public int Downloads { get; private set; }

        public int Applies { get; private set; }

        public Task<string?> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            return CheckFailure is null ? Task.FromResult(NextVersion) : Task.FromException<string?>(CheckFailure);
        }

        public Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken)
        {
            Downloads++;
            if (DownloadFailure is not null)
            {
                return Task.FromException(DownloadFailure);
            }

            foreach (int percent in ProgressSteps)
            {
                progress.Report(percent);
            }

            return Task.CompletedTask;
        }

        public void ApplyAfterExit() => Applies++;
    }
}
