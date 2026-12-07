using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog.Core;
using Serilog.Events;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

/// <summary>詳細記錄：開啟後是偵錯層級、時間到恢復、在時限內重新啟動仍是偵錯，過了時限才啟動就不再開啟。</summary>
public sealed class VerboseLoggingServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 7, 2, 0, 0, TimeSpan.Zero);

    private readonly MemorySettings _settings = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly LoggingLevelSwitch _level = new(LogEventLevel.Information);

    [Fact]
    public async Task Enabling_switches_to_debug_for_thirty_minutes_and_saves_the_end_time()
    {
        using VerboseLoggingService service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        int changes = 0;
        service.Changed += (_, _) => changes++;

        service.Enable();

        Assert.Equal(LogEventLevel.Debug, _level.MinimumLevel);
        Assert.Equal(Start.AddMinutes(30), service.ActiveUntil);
        Assert.Equal(Start.AddMinutes(30), _settings.Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task The_level_returns_to_information_when_the_time_is_up()
    {
        using VerboseLoggingService service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        service.Enable();
        int changes = 0;
        service.Changed += (_, _) => changes++;

        _time.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(LogEventLevel.Debug, _level.MinimumLevel);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(LogEventLevel.Information, _level.MinimumLevel);
        Assert.Null(service.ActiveUntil);
        Assert.Null(_settings.Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_restart_within_the_time_limit_keeps_debug_until_the_original_end()
    {
        using (VerboseLoggingService before = Create())
        {
            await before.StartAsync(TestContext.Current.CancellationToken);
            before.Enable();
            _time.Advance(TimeSpan.FromMinutes(10));
            await before.StopAsync(TestContext.Current.CancellationToken);
        }

        // 新的程序：層級開關重新從資訊開始
        _level.MinimumLevel = LogEventLevel.Information;
        using VerboseLoggingService after = Create();
        await after.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LogEventLevel.Debug, _level.MinimumLevel);
        Assert.Equal(Start.AddMinutes(30), after.ActiveUntil);
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(LogEventLevel.Information, _level.MinimumLevel);
        Assert.Null(after.ActiveUntil);
    }

    [Fact]
    public async Task A_restart_after_the_time_limit_stays_at_information_and_clears_the_saved_time()
    {
        _settings.Write(DiagnosticsSettings.SectionName, new DiagnosticsSettings { VerboseUntil = Start.AddMinutes(-1) });
        using VerboseLoggingService service = Create();

        await service.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LogEventLevel.Information, _level.MinimumLevel);
        Assert.Null(service.ActiveUntil);
        Assert.Null(_settings.Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil);
    }

    [Fact]
    public async Task Disabling_restores_information_at_once_and_a_later_timer_does_nothing()
    {
        using VerboseLoggingService service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        service.Enable();

        service.Disable();
        int changes = 0;
        service.Changed += (_, _) => changes++;
        _time.Advance(TimeSpan.FromMinutes(31));

        Assert.Equal(LogEventLevel.Information, _level.MinimumLevel);
        Assert.Null(_settings.Read<DiagnosticsSettings?>(DiagnosticsSettings.SectionName, null)?.VerboseUntil);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task Enabling_again_starts_a_new_thirty_minutes()
    {
        using VerboseLoggingService service = Create();
        await service.StartAsync(TestContext.Current.CancellationToken);
        service.Enable();
        _time.Advance(TimeSpan.FromMinutes(20));

        service.Enable();
        _time.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(LogEventLevel.Debug, _level.MinimumLevel);
        Assert.Equal(Start.AddMinutes(50), service.ActiveUntil);
        _time.Advance(TimeSpan.FromMinutes(15));
        Assert.Equal(LogEventLevel.Information, _level.MinimumLevel);
    }

    [Fact]
    public void Debug_events_reach_the_log_file_only_while_the_switch_is_at_debug()
    {
        ProfileLayout profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", "verbose-" + Guid.NewGuid().ToString("N")));
        profile.EnsureCreated();
        try
        {
            using (Logger logger = FileLogging.Create(profile, _level))
            {
                logger.Debug("before enabling");
                _level.MinimumLevel = LogEventLevel.Debug;
                logger.Debug("while verbose for {Address}", "lin.private@example.com");
                _level.MinimumLevel = LogEventLevel.Information;
                logger.Debug("after the time is up");
            }

            string content = File.ReadAllText(Assert.Single(Directory.GetFiles(profile.LogsDirectory)));
            Assert.DoesNotContain("before enabling", content, StringComparison.Ordinal);
            Assert.Contains("[DBG]", content, StringComparison.Ordinal);
            Assert.Contains("while verbose for ***@example.com", content, StringComparison.Ordinal);
            Assert.DoesNotContain("lin.private", content, StringComparison.Ordinal);
            Assert.DoesNotContain("after the time is up", content, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(profile.Root, recursive: true);
        }
    }

    private VerboseLoggingService Create() => new(_level, _settings, _time, NullLogger<VerboseLoggingService>.Instance);
}
