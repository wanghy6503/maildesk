using System.Globalization;
using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>送出一個帳號的意圖之後，同步迴圈要怎麼繼續。</summary>
public enum CalendarSendStop
{
    /// <summary>所有能送的都處理完了（成功、列入需要處理或留到下一輪）。</summary>
    Completed,

    /// <summary>暫時的錯誤：意圖保留，帳號依退避重試。</summary>
    Transient,

    /// <summary>伺服器拒絕帳密或權杖。</summary>
    CredentialRejected,

    /// <summary>還原後的暫停：不送出。</summary>
    Held,
}

/// <summary>送出的結果。</summary>
/// <param name="Stop">迴圈要怎麼繼續。</param>
/// <param name="Sent">寫入成功的意圖數。</param>
/// <param name="Error">停下時的錯誤；沒有時為 <see langword="null"/>。</param>
/// <param name="RetryAfter">伺服器要求的等待時間；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarSendResult(CalendarSendStop Stop, int Sent, MailError? Error = null, TimeSpan? RetryAfter = null);

/// <summary>
/// 依建立的順序以條件寫入送出帳號的意圖，依種類明確分派：加入行事曆以 <c>If-None-Match: *</c> 建立新資源、寫回回覆狀態以 <c>If-Match</c> 修改副本；
/// 事件的建立、修改、刪除、分割與復原見另一部分。送出之前再確認還原後的暫停與行事曆仍是自己的、可寫入的；
/// 內容以原文的編輯器或事件編輯的引擎在伺服器最後確認的原文上產生。
/// </summary>
/// <remarks>
/// 版本衝突時讀回目前的版本、重新套用同一個意圖再送一次；仍然衝突時留到下一輪，連續 5 輪時列入需要處理。同一個資源有意圖留到下一輪時，
/// 它之後的意圖也留下（分割涉及的兩個資源都適用）。副本或行事曆已不存在、伺服器拒絕、內容無法安全地修改時放棄並列入需要處理，
/// 本機的顯示回到伺服器的版本。暫時的錯誤與帳密被拒停止這一輪（意圖保留），由同步迴圈退避或處理驗證。
/// </remarks>
public sealed partial class CalendarChangeSender
{
    /// <summary>連續衝突的輪數上限。</summary>
    public const int ConflictLimit = 5;

    private readonly CalendarStore _store;
    private readonly IRestoreHold? _hold;
    private readonly ICalendarInvitationPlanner? _planner;
    private readonly ILogger _logger;

    public CalendarChangeSender(CalendarStore store, ILogger<CalendarChangeSender> logger, IRestoreHold? hold = null, ICalendarInvitationPlanner? planner = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _logger = logger;
        _hold = hold;
        _planner = planner;
    }

    /// <summary>送出帳號所有待送出的意圖。</summary>
    /// <exception cref="DavException">網址不能送出、憑證不受信任，或伺服器的回應無法解讀。</exception>
    public async Task<CalendarSendResult> SendAsync(AccountId account, DavClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        int sent = 0;

        // 同一個資源有意圖留到下一輪時，它之後的意圖也留下：否則較新的修改先寫入，下一輪較舊的又把它蓋掉；分割的意圖涉及兩個資源
        var deferred = new HashSet<CalendarResourceId>();
        foreach (StoredChange change in await _store.GetPendingAsync(account, cancellationToken).ConfigureAwait(false))
        {
            if (_hold?.IsHeld == true)
            {
                return new CalendarSendResult(CalendarSendStop.Held, sent);
            }

            CalendarResourceId[] touched = [.. new[] { change.Resource, change.RelatedResource }.OfType<CalendarResourceId>()];
            if (touched.Any(deferred.Contains))
            {
                deferred.UnionWith(touched);
                continue;
            }

            Step step = await SendOneAsync(change, client, cancellationToken).ConfigureAwait(false);
            if (step.Deferred)
            {
                deferred.UnionWith(touched);
            }

            if (step.Result is { } failure)
            {
                if (failure.Outcome == DavResourceOutcome.CredentialRejected)
                {
                    return new CalendarSendResult(CalendarSendStop.CredentialRejected, sent, failure.Error);
                }

                await _store.RecordTransientAsync(new CalendarChangeId(change.Id), Detail(failure), cancellationToken).ConfigureAwait(false);
                return new CalendarSendResult(CalendarSendStop.Transient, sent, failure.Error, failure.RetryAfter);
            }

            sent += step.Sent ? 1 : 0;
        }

        return new CalendarSendResult(CalendarSendStop.Completed, sent);
    }

    private async Task<Step> SendOneAsync(StoredChange change, DavClient client, CancellationToken cancellationToken)
    {
        var id = new CalendarChangeId(change.Id);
        StoredCalendar? calendar = change.Calendar is { } calendarId ? await _store.GetCalendarAsync(calendarId, cancellationToken).ConfigureAwait(false) : null;
        if (calendar is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.CalendarDeleted, null, cancellationToken).ConfigureAwait(false);
        }

        // 只寫入擁有者是自己、可寫入的行事曆：建立意圖之後行事曆的屬性可能已經改變
        if (!calendar.AcceptsWrites)
        {
            return await AbandonAsync(id, CalendarAttentionReason.NotWritable, null, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return change.Kind switch
            {
                CalendarIntentKinds.Add => await SendAddAsync(id, change, CalendarIntentPayload.Parse(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Answer => await SendAnswerAsync(id, change, CalendarIntentPayload.Parse(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Create => await SendCreateAsync(id, change, CalendarEditIntents.ReadCreate(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Edit => await SendEditAsync(id, change, CalendarEditIntents.ReadEdit(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Delete => await SendDeleteAsync(id, change, CalendarEditIntents.ReadDelete(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Split => await SendSplitAsync(id, change, CalendarEditIntents.ReadSplit(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Restore => await SendRestoreAsync(id, change, CalendarEditIntents.ReadRestore(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                CalendarIntentKinds.Cancel => await SendCancelAsync(id, change, CalendarEditIntents.ReadCancel(change.Payload), calendar, client, cancellationToken).ConfigureAwait(false),
                _ => await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "kind", cancellationToken).ConfigureAwait(false),
            };
        }
        catch (JsonException)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "payload", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 加入行事曆：新資源還沒有建立時以 <c>If-None-Match: *</c> 建立；同步之後才發現行事曆中已有相同 <c>UID</c> 的副本時改為寫回那份副本的回覆狀態。
    /// 新資源已經在伺服器上（建立成功而讀不回來，下一輪同步取得它）時在它上面寫回答案。
    /// </summary>
    private async Task<Step> SendAddAsync(CalendarChangeId id, StoredChange change, CalendarIntentPayload payload, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = change.Resource is { } resourceId ? await _store.GetResourceAsync(resourceId, cancellationToken).ConfigureAwait(false) : null;
        if (resource is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.CopyDeleted, null, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string> addresses = await _store.GetMyAddressesAsync(calendar.Account, cancellationToken).ConfigureAwait(false);
        if (resource.ETag is not null)
        {
            return await AnswerAsync(id, payload, resource, addresses, client, cancellationToken).ConfigureAwait(false);
        }

        StoredCopy? existing = (await _store.FindCopiesAsync(calendar.Account, payload.Uid, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(copy => copy.Calendar.Id == calendar.Id && copy.Resource != resource.Id);
        if (existing is not null && await _store.GetResourceAsync(existing.Resource, cancellationToken).ConfigureAwait(false) is { ETag: not null } found)
        {
            await _store.ConvertAddToAnswerAsync(id, resource.Id, found.Id, found.ETag, cancellationToken).ConfigureAwait(false);
            return await AnswerAsync(id, payload, found, addresses, client, cancellationToken).ConfigureAwait(false);
        }

        return await CreateAsync(id, payload, calendar, resource, addresses, client, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>寫回回覆狀態：只寫入伺服器上的副本。</summary>
    private async Task<Step> SendAnswerAsync(CalendarChangeId id, StoredChange change, CalendarIntentPayload payload, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = change.Resource is { } resourceId ? await _store.GetResourceAsync(resourceId, cancellationToken).ConfigureAwait(false) : null;
        if (resource is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.CopyDeleted, null, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string> addresses = await _store.GetMyAddressesAsync(calendar.Account, cancellationToken).ConfigureAwait(false);
        return await AnswerAsync(id, payload, resource, addresses, client, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Step> CreateAsync(
        CalendarChangeId id,
        CalendarIntentPayload payload,
        StoredCalendar calendar,
        StoredResource resource,
        IReadOnlyList<string> addresses,
        DavClient client,
        CancellationToken cancellationToken)
    {
        CalendarEditResult edit = CalendarIntentEdits.Add(payload.Invitation, addresses, payload.Answer);
        if (edit is not { Status: CalendarEditStatus.Edited, Text: { } text })
        {
            return await AbandonAsync(id, ReasonOf(edit.Status), null, cancellationToken).ConfigureAwait(false);
        }

        Uri href = resource.Href;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            DavResourceResult result = await client.CreateAsync(calendar.Href, NameOf(href), text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, text, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict:
                    // 同名的資源已存在：可能是上一次建立成功而回應遺失，讀回確認是不是同一個事件；不是時換一個名稱
                    DavResourceResult current = await client.GetAsync(result.Href, cancellationToken).ConfigureAwait(false);
                    if (current is { Outcome: DavResourceOutcome.Succeeded, ETag: { } etag, Content: { } content }
                        && CalendarResourceParser.Parse(content, addresses).Groups.Any(group => group.Uid == payload.Uid))
                    {
                        await _store.ConfirmAsync(id, resource.Id, result.Href, etag, content, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: true);
                    }

                    href = new Uri(DavHref.AsCollection(calendar.Href), DavResourceNames.Create(DavServiceKind.CalDav));
                    await _store.RenameUncreatedAsync(resource.Id, href, cancellationToken).ConfigureAwait(false);
                    continue;
                case DavResourceOutcome.Rejected when result.Condition == "no-uid-conflict":
                    // 伺服器上已有相同 UID 的資源：下一輪同步取得它之後改為寫回回覆狀態
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedAsync(id, result, null, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Step> AnswerAsync(
        CalendarChangeId id,
        CalendarIntentPayload payload,
        StoredResource copy,
        IReadOnlyList<string> addresses,
        DavClient client,
        CancellationToken cancellationToken)
    {
        string? content = copy.Content;
        string? etag = copy.ETag;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (content is null || etag is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarEditResult edit = CalendarIntentEdits.Answer(content, payload.Invitation, addresses, payload.Answer);
            if (edit is not { Status: CalendarEditStatus.Edited, Text: { } text })
            {
                return await AbandonAsync(id, ReasonOf(edit.Status), null, cancellationToken).ConfigureAwait(false);
            }

            DavResourceResult result = await client.UpdateAsync(copy.Href, etag, text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, copy.Id, result, text, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    // 其他用戶端先修改了副本：讀回目前的版本，在它上面重新套用同一個意圖再送一次
                    DavResourceResult current = await client.GetAsync(copy.Href, cancellationToken).ConfigureAwait(false);
                    if (current.Outcome != DavResourceOutcome.Succeeded || current.ETag is null || current.Content is null)
                    {
                        return await FailedAsync(id, current, copy.Id, cancellationToken).ConfigureAwait(false);
                    }

                    await _store.UpdateServerCopyAsync(copy.Id, current.ETag, current.Content, cancellationToken).ConfigureAwait(false);
                    (content, etag) = (current.Content, current.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedAsync(id, result, copy.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 寫入成功：以回應的版本與送出的內容更新資源，並在同一個交易中把寫入之前記的邀請改為待寄；
    /// 回應沒有可用的版本時讀回伺服器改寫後的內容。讀不回來時意圖保留（已送出寫入的標示也保留：下一輪同步取得伺服器的版本，
    /// 重新套用時是早已套用，寄出記錄的邀請）。
    /// </summary>
    private async Task<Step> ConfirmAsync(CalendarChangeId id, CalendarResourceId resource, DavResourceResult result, string sent, DavClient client, CancellationToken cancellationToken)
    {
        (string? etag, string? content, Step? stop) = await ConfirmedContentAsync(result, sent, client, cancellationToken).ConfigureAwait(false);
        if (stop is { } stopped)
        {
            return stopped;
        }

        await _store.ConfirmWrittenAsync(id, resource, result.Href, etag!, content!, written: true, cancellationToken).ConfigureAwait(false);
        IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
        return Step.Done(sent: true);
    }

    /// <summary>寫入成功之後伺服器確認的版本與內容；讀不回來時傳回停止的步驟。</summary>
    private static async Task<(string? ETag, string? Content, Step? Stop)> ConfirmedContentAsync(DavResourceResult result, string sent, DavClient client, CancellationToken cancellationToken)
    {
        if (!result.NeedsReadBack && result.ETag is { } etag)
        {
            return (etag, sent, null);
        }

        DavResourceResult readBack = await client.GetAsync(result.Href, cancellationToken).ConfigureAwait(false);
        if (readBack.Outcome != DavResourceOutcome.Succeeded || readBack.ETag is null || readBack.Content is null)
        {
            // 寫入已經成功，只是讀不回來：意圖保留，下一輪的同步會取得伺服器的版本，重新套用時內容不會改變。
            // 同一個資源之後的意圖也留到下一輪（它們要以伺服器的新版本為基準），但這不是衝突，不累計衝突的輪數
            return (null, null, readBack.Outcome is DavResourceOutcome.Transient or DavResourceOutcome.CredentialRejected
                ? Step.Stopped(readBack)
                : Step.Later());
        }

        return (readBack.ETag, readBack.Content, null);
    }

    private async Task<Step> FailedAsync(CalendarChangeId id, DavResourceResult result, CalendarResourceId? copy, CancellationToken cancellationToken)
    {
        switch (result.Outcome)
        {
            case DavResourceOutcome.Transient:
            case DavResourceOutcome.CredentialRejected:
                return Step.Stopped(result);
            case DavResourceOutcome.NotFound when copy is { } deleted:
                // 副本已在伺服器刪除：放棄寫回，在本機刪除它
                await _store.MarkAttentionAsync(id, CalendarAttentionReason.CopyDeleted, Detail(result), cancellationToken).ConfigureAwait(false);
                await _store.DeleteResourceAsync(deleted, cancellationToken).ConfigureAwait(false);
                return Step.Done(sent: false);
            case DavResourceOutcome.NotFound:
                return await AbandonAsync(id, CalendarAttentionReason.CalendarDeleted, Detail(result), cancellationToken).ConfigureAwait(false);
            default:
                return await AbandonAsync(id, CalendarAttentionReason.Rejected, Detail(result), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Step> ConflictAsync(CalendarChangeId id, CancellationToken cancellationToken)
    {
        bool attention = await _store.RecordConflictAsync(id, ConflictLimit, cancellationToken).ConfigureAwait(false);
        IntentConflicted(_logger, id.Value, attention);
        return attention ? Step.Done(sent: false) : Step.Later();
    }

    private async Task<Step> AbandonAsync(CalendarChangeId id, CalendarAttentionReason reason, string? detail, CancellationToken cancellationToken)
    {
        await _store.MarkAttentionAsync(id, reason, detail, cancellationToken).ConfigureAwait(false);
        return Step.Done(sent: false);
    }

    private static CalendarAttentionReason ReasonOf(CalendarEditStatus status) => status switch
    {
        CalendarEditStatus.NotAnAttendee => CalendarAttentionReason.NotAttendee,
        CalendarEditStatus.DifferentEvent => CalendarAttentionReason.DifferentEvent,
        _ => CalendarAttentionReason.UnsafeContent,
    };

    /// <summary>診斷用的狀態碼與條件，不含網址或內容。</summary>
    private static string Detail(DavResourceResult result) =>
        (result.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? result.Outcome.ToString()) + (result.Condition is { } condition ? " " + condition : string.Empty);

    private static string NameOf(Uri href) => Uri.UnescapeDataString(href.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1]);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} written (status {Status})")]
    private static partial void IntentWritten(ILogger logger, long changeId, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} hit a version conflict again; needs attention: {NeedsAttention}")]
    private static partial void IntentConflicted(ILogger logger, long changeId, bool needsAttention);

    /// <summary>一筆意圖的處理結果：完成（含放棄）、留到下一輪或停止這一輪。</summary>
    private readonly record struct Step(bool Sent, DavResourceResult? Result, bool Deferred = false)
    {
        public static Step Done(bool sent) => new(sent, null);

        /// <summary>留到下一輪（版本衝突）。</summary>
        public static Step Later() => new(false, null, Deferred: true);

        public static Step Stopped(DavResourceResult result) => new(false, result);
    }
}
