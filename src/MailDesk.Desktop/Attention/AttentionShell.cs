using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Rules;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.Core.Sync;
using MailDesk.Core.Updates;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tray;
using MailDesk.Presentation.Updates;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Attention;

/// <summary>
/// 需要處理中心的其他來源：帳號、健康檢查、還原後的暫停、被停用的規則、失敗的智慧整理、延遲喚回的稍後處理、需要重建的全文索引、
/// 啟動時改用預設值的設定檔，以及通訊錄與行事曆的同步。寄送、待寄匣、提醒與活動明細的項目由它們自己登記，不在這裡。
/// 容器中沒有某個來源需要的服務時（例如以範例資料啟動）那個來源不建立。
/// </summary>
/// <remarks>主視窗接上外殼之後在介面執行緒上 <see cref="Start"/>，結束時釋放。</remarks>
internal sealed partial class AttentionShell : IDisposable
{
    private readonly List<(Action Start, IDisposable? Source)> _sources = [];
    private bool _started;
    private bool _disposed;

    private AttentionShell()
    {
    }

    /// <summary>開始所有來源。只呼叫一次。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        foreach ((Action start, _) in _sources)
        {
            start();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach ((_, IDisposable? source) in _sources)
        {
            source?.Dispose();
        }
    }

    /// <summary>
    /// 以容器中的服務建立。全文索引的來源要等容器中有 <see cref="ISearchIndexRebuildSignal"/> 才建立；
    /// 設定中心的深連結在按下時才取得 <see cref="ISettingsCenterLauncher"/>，還沒有設定中心時以短暫通知說明。
    /// </summary>
    public static AttentionShell Create(IServiceProvider provider)
    {
        AttentionService attention = provider.GetRequiredService<AttentionService>();
        TimeProvider time = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        SynchronizationContext ui = provider.GetRequiredService<SynchronizationContext>();
        ToastService toasts = provider.GetRequiredService<ToastService>();
        ILogger<AttentionShell> logger = provider.GetRequiredService<ILogger<AttentionShell>>();
        Action<Exception> failed = exception => SourceFailed(logger, exception);
        attention.ReportFailure ??= failed;

        void OpenSettings(string page, string? item)
        {
            if (provider.GetService<ISettingsCenterLauncher>() is { } launcher)
            {
                launcher.Open(page, item);
            }
            else
            {
                toasts.Show(new Toast(AttentionStrings.Get("SettingsCenter.Unavailable")));
            }
        }

        var shell = new AttentionShell();
        ISettingsStore settings = provider.GetRequiredService<ISettingsStore>();
        shell._sources.Add((() => SettingsRecoveryAttention.Publish(attention, settings, OpenSettings, time), null));

        IMailboxDirectory directory = provider.GetRequiredService<IMailboxDirectory>();
        if (provider.GetService<IMailSyncService>() is { } sync)
        {
            SyncStatusViewModel status = provider.GetRequiredService<SyncStatusViewModel>();
            shell.Add(new AccountAttentionSource(attention, sync, directory, status.Execute, time, ui, failed), source => source.Start);
        }

        if (provider.GetService<IHealthCheckResults>() is { } health)
        {
            shell.Add(new HealthAttentionSource(attention, health, OpenSettings, time, ui), source => source.Start);
        }

        if (provider.GetService<IRestoreHold>() is { } hold)
        {
            shell.Add(new RestoreHoldAttentionSource(attention, hold, OpenSettings, time, ui), source => source.Start);
        }

        if (provider.GetService<IMailRules>() is { } rules && provider.GetService<IRulesLauncher>() is { } rulesLauncher)
        {
            shell.Add(
                new RuleAttentionSource(
                    attention,
                    rules,
                    directory,
                    (account, rule) =>
                    {
                        rulesLauncher.Open(account, rule);
                        return Task.CompletedTask;
                    },
                    ui,
                    failed),
                source => source.Start);
        }

        if (provider.GetService<ISmartTriageResults>() is { } triage && provider.GetService<IAiSettingsLauncher>() is { } aiSettings)
        {
            shell.Add(
                new SmartTriageAttentionSource(attention, triage, directory, () => aiSettings.Open(AiSettingsPageIds.SmartTriage), time, ui, failed),
                source => source.Start);
        }

        // 延遲喚回的稍後處理：喚回的討論串回到收件匣，主要的動作切到統一收件匣並選取它
        if (provider.GetService<ISnoozeService>() is { } snooze)
        {
            var navigation = new ActivityNavigation(provider.GetRequiredService<WorkspaceContext>(), provider.GetRequiredService<ThreadListViewModel>());
            shell.Add(
                new LateSnoozeAttentionSource(
                    attention,
                    snooze,
                    thread => navigation.ShowAsync(new MailboxView(MailboxViewKind.UnifiedInbox), [thread], CancellationToken.None),
                    time,
                    ui,
                    failed),
                source => source.Start);
        }

        if (provider.GetService<ISearchIndexRebuildSignal>() is { } index)
        {
            shell.Add(new SearchIndexAttentionSource(attention, index, OpenSettings, time, ui), source => source.Start);
        }

        // 更新來源未設定的建置沒有這個來源：服務仍然在容器中，但不會檢查，也不會登記任何項目
        if (provider.GetService<IUpdateService>() is { IsAvailable: true } updates)
        {
            shell.Add(
                new UpdateNotice(attention, updates, provider.GetRequiredService<UpdatePreferences>(), provider.GetRequiredService<IApplicationShutdown>(), time, ui),
                source => source.Start);
        }

        // 通訊錄與行事曆同步的需要處理；需要重新登入時開啟帳號設定的重新登入（以範例資料啟動時沒有帳號頁，改以短暫通知說明）
        void OpenAccount(AccountId account)
        {
            if (provider.GetService<AccountSettingsLink>() is { } link)
            {
                link.Show(account, AccountSettingsFocus.SignIn);
            }
            else
            {
                toasts.Show(new Toast(AttentionStrings.Get("SettingsCenter.Unavailable")));
            }
        }

        if (provider.GetService<IContactSync>() is { } contactSync)
        {
            shell.Add(
                new ContactSyncAttentionSource(attention, contactSync, directory, OpenAccount, provider.GetRequiredService<ConfirmationService>, time, ui, failed),
                source => source.Start);
        }

        if (provider.GetService<ICalendarSync>() is { } calendarSync)
        {
            shell.Add(new CalendarSyncAttentionSource(attention, calendarSync, directory, OpenAccount, time, ui, failed), source => source.Start);
        }

        // 行事曆的寫入（加入行事曆、寫回回覆狀態、事件的建立、修改、刪除、分割與復原）被放棄、暫停或已分歧時：再試一次、放棄、
        // 以我的修改覆寫（已分歧時），或副本已刪除時以邀請郵件重新加入
        if (provider.GetService<ICalendarWrites>() is { } calendarWrites)
        {
            shell.Add(
                new CalendarWriteAttentionSource(
                    attention,
                    calendarWrites,
                    provider.GetService<IMessageInvites>(),
                    provider.GetRequiredService<ConfirmationService>(),
                    ui,
                    failed,
                    provider.GetService<ICalendarEditing>()),
                source => source.Start);
        }

        // MailDesk 代寄的邀請郵件沒有寄出時（例如沒有可以寄送的身分）：再試一次或不寄了
        if (provider.GetService<ICalendarInvitations>() is { } invitations)
        {
            shell.Add(
                new CalendarInvitationAttentionSource(attention, invitations, provider.GetRequiredService<ConfirmationService>(), ui, failed),
                source => source.Start);
        }

        return shell;
    }

    private void Add<T>(T source, Func<T, Action> start)
        where T : IDisposable => _sources.Add((start(source), source));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading a needs-attention source or running an item's action failed")]
    private static partial void SourceFailed(ILogger logger, Exception exception);
}
