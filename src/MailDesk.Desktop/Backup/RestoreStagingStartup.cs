using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Backup;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.Hosting;
using Serilog.Extensions.Logging;

namespace MailDesk.Desktop.Backup;

/// <summary>
/// 啟動時換入還原的暫存區：<c>Program</c> 在取得單一執行個體、開啟日誌之後，讀取設定檔與移轉郵件資料庫之前呼叫 <see cref="Apply"/>。
/// 結果保存在 <see cref="Outcome"/>，主視窗出現之後以通知列告訴使用者。
/// </summary>
internal static class RestoreStagingStartup
{
    /// <summary>這次啟動換入的結果；在建立主機之前設定一次，之後只讀取。</summary>
    public static RestoreSwapOutcome Outcome { get; private set; } = RestoreSwapOutcome.None;

    /// <summary>
    /// 換入等待中的暫存區（沒有時不做任何事）。以範例資料啟動時不讀寫郵件資料，不換入。換入失敗而且無法恢復原有的檔案時擲出例外，
    /// 由啟動流程記錄並結束，不在換到一半的資料上啟動。
    /// </summary>
    public static void Apply(ProfileLayout profile, StartupOptions options, Serilog.ILogger fileLogger)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(fileLogger);
        if (options.SampleData)
        {
            return;
        }

        using var loggers = new SerilogLoggerFactory(fileLogger);
        Outcome = RestoreStaging.ApplyPending(profile, TimeProvider.System, loggers.CreateLogger(typeof(RestoreStaging).FullName!));
    }
}

/// <summary>主機啟動時把換入的結果排到介面執行緒，在通知列說明（換入成功時原有的檔案在哪裡；失敗時要再還原一次）。</summary>
internal sealed class RestoreSwapNoticeService(RestoreSwapOutcome outcome, NotificationBarService notifications, SynchronizationContext ui) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (RestoreSwapNotices.Create(outcome) is { } notification)
        {
            // 主機在訊息迴圈開始之前啟動：排到介面執行緒，主視窗出現之後才發布
            ui.Post(_ => notifications.Publish(notification), null);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
