using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 事件編輯的意圖的送出：每一次都在伺服器最後確認的原文上以引擎重新套用，依三種結果處理——已套用時以條件寫入送出、
/// 早已套用時不送出直接確認（不遞增序號、不記錄邀請）、已分歧（或目標已不存在）時不送出並列入需要處理。
/// 所以同步先取回他人的修改時也不會靜默覆寫。412 時讀回目前的版本、更新保存的原文並重新套用一次。
/// </summary>
/// <remarks>
/// 建立以 <c>If-None-Match: *</c>（412 時讀回確認是不是同一個事件）；修改與截止以 <c>If-Match</c>；刪除資源以 <c>If-Match</c>，404 視為成功；
/// 分割先建立剩下的部分、成功後在同一個交易中記錄步驟，再截止原系列，所以原系列不會在剩下的部分建立之前截止；
/// 復原比較預期的內容，伺服器上沒有它時以原來的網址重新建立。403 與被拒絕的內容放棄並列入需要處理，本機回到伺服器的版本。
/// 確認寫入的交易中呼叫邀請的規劃者，早已套用的確認不呼叫。
/// </remarks>
public sealed partial class CalendarChangeSender
{
    private async Task<Step> SendCreateAsync(CalendarChangeId id, StoredChange change, CalendarCreateIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-resource", cancellationToken).ConfigureAwait(false);
        }

        // 新資源已經在伺服器上（建立成功而讀不回來，同步之後取得它）：早已套用
        if (resource.ETag is not null)
        {
            return await AlreadyAppliedAsync(id, resource.Id, cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        Uri href = resource.Href;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            DavResourceResult result = await client.CreateAsync(calendar.Href, NameOf(href), intent.Text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(
                        id,
                        resource.Id,
                        result,
                        intent.Text,
                        client,
                        content => Plan(calendar, context, CalendarWriteKind.Create, null, content, FieldComparison.All, null, null, intent.Uid),
                        cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict:
                    // 同名的資源已存在：上一次建立成功而回應遺失時是同一個事件（早已套用），否則換一個名稱
                    if (await CreatedEarlierAsync(result.Href, intent.Uid, client, cancellationToken).ConfigureAwait(false) is { } earlier)
                    {
                        await _store.ConfirmWrittenAsync(id, resource.Id, result.Href, earlier.ETag!, earlier.Content!, null, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: true);
                    }

                    href = new Uri(DavHref.AsCollection(calendar.Href), DavResourceNames.Create(DavServiceKind.CalDav));
                    await _store.RenameUncreatedAsync(resource.Id, href, cancellationToken).ConfigureAwait(false);
                    continue;
                default:
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Step> SendEditAsync(CalendarChangeId id, StoredChange change, CalendarEditIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, intent.Force);
        (string? current, string? etag) = (resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is null || current is null)
            {
                // 伺服器上已經沒有這個事件（他人刪除）：目標已不存在，比照已分歧
                return etag is null
                    ? await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false)
                    : await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.Update(current, intent.Update, engine);
            if (applied.Status != CalendarApplyStatus.Applied || applied.Text is not { } text)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            DavResourceResult result = await client.UpdateAsync(resource.Href, etag, text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(
                        id,
                        resource.Id,
                        result,
                        text,
                        client,
                        content => Plan(calendar, context, CalendarWriteKind.Edit, before, content, applied.ChangedFields, intent.Scope, intent.Occurrence, intent.Uid),
                        cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        // 讀回時已經不存在（他人刪除）：目標已不存在
                        return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                    }

                    if (refreshed.Stop is { } stop)
                    {
                        return stop;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    // 修改時副本已在伺服器刪除：伺服器上沒有它，目標已不存在
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Step> SendDeleteAsync(CalendarChangeId id, StoredChange change, CalendarDeleteIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await AlreadyAppliedAsync(id, null, cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, intent.Force);
        (string? current, string? etag) = (resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is null)
            {
                // 伺服器上已經沒有它：要刪除的已經不存在
                return await AlreadyAppliedAsync(id, resource.Id, cancellationToken).ConfigureAwait(false);
            }

            if (current is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.Delete(current, intent.Uid, intent.Occurrence, intent.Scope, intent.Seen, engine);
            if (applied.Status != CalendarApplyStatus.Applied)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            Func<string?, IReadOnlyList<CalendarInvitationPlan>> plan = content =>
                Plan(calendar, context, CalendarWriteKind.Delete, before, content, applied.ChangedFields, intent.Scope, intent.Occurrence, intent.Uid);
            DavResourceResult result = applied.DeletesResource
                ? await client.DeleteAsync(resource.Href, etag, cancellationToken).ConfigureAwait(false)
                : await client.UpdateAsync(resource.Href, etag, applied.Text!, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded when applied.DeletesResource:
                    await _store.ConfirmDeletedAsync(id, resource.Id, () => plan(null), cancellationToken).ConfigureAwait(false);
                    IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
                    return Step.Done(sent: true);
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, applied.Text!, client, content => plan(content), cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    // 伺服器上已經沒有它：刪除已經完成（不是這一次寫入的，不寄邀請）
                    await _store.ConfirmDeletedAsync(id, resource.Id, null, cancellationToken).ConfigureAwait(false);
                    return Step.Done(sent: false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        // 讀回時已經不存在：刪除已經完成
                        await _store.ConfirmDeletedAsync(id, resource.Id, null, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: false);
                    }

                    if (refreshed.Stop is { } stop)
                    {
                        return stop;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 分割：第一步（還沒有記錄步驟時）先以目前的原系列判斷，已分歧或目標已不存在時兩步都不做；可以套用時建立剩下的部分，
    /// 成功後記錄步驟。第二步截止原系列（同樣經過比較）。剩下的部分以伺服器目前的原系列重新計算，新的 <c>UID</c> 不變。
    /// </summary>
    private async Task<Step> SendSplitAsync(CalendarChangeId id, StoredChange change, CalendarSplitIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, intent.Force);
        if (change.Step == 0)
        {
            Step? first = await CreateRemainderAsync(id, change, intent, calendar, context, engine, resource, client, cancellationToken).ConfigureAwait(false);
            if (first is { } done)
            {
                return done;
            }

            resource = await ResourceAsync(change.Resource, cancellationToken).ConfigureAwait(false);
            if (resource is null)
            {
                return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
            }
        }

        (string? current, string? etag) = (resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is null || current is null)
            {
                return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
            }

            CalendarSplitResult split = CalendarEventEditor.Split(current, intent.Update, intent.NewUid, engine);
            if (split.Status != CalendarApplyStatus.Applied || split.Original is not { } truncated)
            {
                return await NotWrittenAsync(id, resource.Id, split.Status, split.DivergedFields, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            DavResourceResult result = await client.UpdateAsync(resource.Href, etag, truncated, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(
                        id,
                        resource.Id,
                        result,
                        truncated,
                        client,
                        content => Plan(calendar, context, CalendarWriteKind.Split, before, content, split.ChangedFields, CalendarEditScope.ThisAndFollowing, intent.Occurrence, intent.Uid),
                        cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                    }

                    if (refreshed.Stop is { } stop)
                    {
                        return stop;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 分割的第一步：建立剩下的部分並記錄步驟。完成時傳回 <see langword="null"/>（接著做第二步），否則是這一輪的結果。
    /// </summary>
    private async Task<Step?> CreateRemainderAsync(
        CalendarChangeId id,
        StoredChange change,
        CalendarSplitIntent intent,
        StoredCalendar calendar,
        CalendarIntentContext context,
        CalendarEditContext engine,
        StoredResource original,
        DavClient client,
        CancellationToken cancellationToken)
    {
        if (original.ETag is null || original.Content is not { } current)
        {
            return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
        }

        CalendarSplitResult split = CalendarEventEditor.Split(current, intent.Update, intent.NewUid, engine);
        if (split.Status == CalendarApplyStatus.AlreadyApplied)
        {
            // 剩下的部分還沒有建立，原系列卻已經截止在那一次之前：是他人截止的，那一次已不存在
            return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
        }

        if (split.Status != CalendarApplyStatus.Applied || split.Remainder is not { } text)
        {
            return await NotWrittenAsync(id, original.Id, split.Status, split.DivergedFields, cancellationToken).ConfigureAwait(false);
        }

        StoredResource? remainder = await ResourceAsync(change.RelatedResource, cancellationToken).ConfigureAwait(false);
        if (remainder is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-remainder", cancellationToken).ConfigureAwait(false);
        }

        if (remainder.ETag is { } existing && remainder.Content is { } stored)
        {
            // 上一次已經建立（記錄步驟之前中斷），同步取得了它
            await _store.RecordSplitCreatedAsync(id, remainder.Id, remainder.Href, existing, stored, null, cancellationToken).ConfigureAwait(false);
            return null;
        }

        Uri href = remainder.Href;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            DavResourceResult result = await client.CreateAsync(calendar.Href, NameOf(href), text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    (string? etag, string? content, Step? stop) = await ConfirmedContentAsync(result, text, client, cancellationToken).ConfigureAwait(false);
                    if (stop is { } stopped)
                    {
                        return stopped;
                    }

                    await _store.RecordSplitCreatedAsync(
                        id,
                        remainder.Id,
                        result.Href,
                        etag!,
                        content!,
                        () => Plan(calendar, context, CalendarWriteKind.Split, null, content, split.ChangedFields, CalendarEditScope.ThisAndFollowing, intent.Occurrence, intent.NewUid),
                        cancellationToken).ConfigureAwait(false);
                    return null;
                case DavResourceOutcome.VersionConflict:
                    if (await CreatedEarlierAsync(result.Href, intent.NewUid, client, cancellationToken).ConfigureAwait(false) is { } earlier)
                    {
                        await _store.RecordSplitCreatedAsync(id, remainder.Id, result.Href, earlier.ETag!, earlier.Content!, null, cancellationToken).ConfigureAwait(false);
                        return null;
                    }

                    href = new Uri(DavHref.AsCollection(calendar.Href), DavResourceNames.Create(DavServiceKind.CalDav));
                    await _store.RenameUncreatedAsync(remainder.Id, href, cancellationToken).ConfigureAwait(false);
                    continue;
                default:
                    // 第一步放棄：不做第二步，剩下的部分沒有建立（放棄時刪除）
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 復原：伺服器目前的內容等於預期的內容時寫入目標的內容（目標不存在時刪除資源；伺服器上沒有它時以原來的網址重新建立），
    /// 等於目標的內容時早已套用，其他情形已分歧。強制時不比較預期的內容。
    /// </summary>
    private async Task<Step> SendRestoreAsync(CalendarChangeId id, StoredChange change, CalendarRestoreIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-resource", cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, intent.Force);
        string uid = UidOf(intent.Target ?? intent.Expected) ?? string.Empty;
        (string? current, string? etag) = (resource.ETag is null ? null : resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is not null && current is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.Restore(current, intent.Force ? current : intent.Expected, intent.Target, engine);
            if (applied.Status != CalendarApplyStatus.Applied)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, cancellationToken).ConfigureAwait(false);
            }

            string? before = current;
            Func<string?, IReadOnlyList<CalendarInvitationPlan>> plan = content =>
                Plan(calendar, context, CalendarWriteKind.Restore, before, content, applied.ChangedFields, null, null, uid);
            DavResourceResult result;
            if (applied.DeletesResource)
            {
                if (etag is null)
                {
                    return await AlreadyAppliedAsync(id, resource.Id, cancellationToken).ConfigureAwait(false);
                }

                result = await client.DeleteAsync(resource.Href, etag, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                result = etag is null
                    ? await client.CreateAsync(calendar.Href, NameOf(resource.Href), applied.Text!, cancellationToken).ConfigureAwait(false)
                    : await client.UpdateAsync(resource.Href, etag, applied.Text!, cancellationToken).ConfigureAwait(false);
            }

            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded when applied.DeletesResource:
                    await _store.ConfirmDeletedAsync(id, resource.Id, () => plan(null), cancellationToken).ConfigureAwait(false);
                    IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
                    return Step.Done(sent: true);
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, applied.Text!, client, content => plan(content), cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound when applied.DeletesResource:
                    await _store.ConfirmDeletedAsync(id, resource.Id, null, cancellationToken).ConfigureAwait(false);
                    return Step.Done(sent: false);
                case DavResourceOutcome.NotFound when etag is not null:
                    // 伺服器上已經沒有它：以伺服器上沒有它重新判斷（預期的內容存在時已分歧）
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    (current, etag) = (null, null);
                    continue;
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        (current, etag) = (null, null);
                        continue;
                    }

                    if (refreshed.Stop is { } stop)
                    {
                        return stop;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 引擎沒有寫入：早已套用時直接確認；已分歧時列入需要處理並記下欄位；目標不存在時比照已分歧（沒有欄位，不能覆寫）；
    /// 角色、範圍、欄位或原文不允許時列入需要處理（內容無法安全地修改）。
    /// </summary>
    private async Task<Step> NotWrittenAsync(CalendarChangeId id, CalendarResourceId resource, CalendarApplyStatus status, IReadOnlyList<CalendarFieldKind> diverged, CancellationToken cancellationToken)
    {
        switch (status)
        {
            case CalendarApplyStatus.AlreadyApplied:
                return await AlreadyAppliedAsync(id, resource, cancellationToken).ConfigureAwait(false);
            case CalendarApplyStatus.Diverged:
                return await DivergedAsync(id, diverged, cancellationToken).ConfigureAwait(false);
            case CalendarApplyStatus.NotFound:
                return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
            default:
                EditRefused(_logger, id.Value, status);
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, status.ToString(), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Step> AlreadyAppliedAsync(CalendarChangeId id, CalendarResourceId? resource, CancellationToken cancellationToken)
    {
        await _store.ConfirmUnchangedAsync(id, resource, cancellationToken).ConfigureAwait(false);
        IntentAlreadyApplied(_logger, id.Value);
        return Step.Done(sent: false);
    }

    private async Task<Step> DivergedAsync(CalendarChangeId id, IReadOnlyList<CalendarFieldKind> fields, CancellationToken cancellationToken)
    {
        await _store.MarkDivergedAsync(id, fields, cancellationToken).ConfigureAwait(false);
        IntentDiverged(_logger, id.Value, fields.Count);
        return Step.Done(sent: false);
    }

    /// <summary>事件編輯的寫入失敗：暫時的錯誤與帳密被拒停止這一輪；404（集合已不存在）、403 與被拒絕的內容放棄並列入需要處理。</summary>
    private async Task<Step> FailedEditingAsync(CalendarChangeId id, DavResourceResult result, CancellationToken cancellationToken) => result.Outcome switch
    {
        DavResourceOutcome.Transient or DavResourceOutcome.CredentialRejected => Step.Stopped(result),
        DavResourceOutcome.NotFound => await AbandonAsync(id, CalendarAttentionReason.CalendarDeleted, Detail(result), cancellationToken).ConfigureAwait(false),
        _ => await AbandonAsync(id, CalendarAttentionReason.Rejected, Detail(result), cancellationToken).ConfigureAwait(false),
    };

    /// <summary>
    /// 版本衝突之後讀回伺服器目前的版本並保存（重新投影其他意圖）；資源已不存在時改為伺服器上沒有它並傳回 <see langword="null"/>，
    /// 讀取失敗時傳回帶有停止步驟的結果。
    /// </summary>
    private async Task<ReadBack?> ReadBackAsync(CalendarChangeId id, StoredResource resource, DavClient client, CancellationToken cancellationToken)
    {
        DavResourceResult current = await client.GetAsync(resource.Href, cancellationToken).ConfigureAwait(false);
        switch (current.Outcome)
        {
            case DavResourceOutcome.Succeeded when current.ETag is { } etag && current.Content is { } content:
                await _store.UpdateServerCopyAsync(resource.Id, etag, content, cancellationToken).ConfigureAwait(false);
                return new ReadBack(etag, content, null);
            case DavResourceOutcome.NotFound:
                await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                return null;
            case DavResourceOutcome.Transient or DavResourceOutcome.CredentialRejected:
                return new ReadBack(null, null, Step.Stopped(current));
            default:
                return new ReadBack(null, null, await AbandonAsync(id, CalendarAttentionReason.Rejected, Detail(current), cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>同名的資源已存在時讀回：是 <paramref name="uid"/> 的事件時是上一次建立成功的，傳回它；否則為 <see langword="null"/>。</summary>
    private static async Task<DavResourceResult?> CreatedEarlierAsync(Uri href, string uid, DavClient client, CancellationToken cancellationToken)
    {
        DavResourceResult current = await client.GetAsync(href, cancellationToken).ConfigureAwait(false);
        return current is { Outcome: DavResourceOutcome.Succeeded, ETag: not null, Content: { } content } && UidsOf(content).Contains(uid, StringComparer.Ordinal)
            ? current
            : null;
    }

    private async Task<StoredResource?> ResourceAsync(CalendarResourceId? resource, CancellationToken cancellationToken) =>
        resource is { } id ? await _store.GetResourceAsync(id, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// 意圖的資源。伺服器的版本已不是建立意圖時的版本時記錄（診斷用：之後的結果是在他人修改過的版本上判斷的）。
    /// </summary>
    private async Task<StoredResource?> TargetAsync(StoredChange change, CancellationToken cancellationToken)
    {
        StoredResource? resource = await ResourceAsync(change.Resource, cancellationToken).ConfigureAwait(false);
        if (resource is not null && change.BaseETag is { } queuedOn && !string.Equals(resource.ETag, queuedOn, StringComparison.Ordinal))
        {
            ServerVersionChanged(_logger, change.Id);
        }

        return resource;
    }

    /// <summary>
    /// 確認寫入的交易中決定要寄的邀請；沒有規劃者時不記錄。規劃者擲出例外時記錄並不寄（寫入已經在伺服器上完成，確認不能因此失敗）。
    /// </summary>
    private IReadOnlyList<CalendarInvitationPlan> Plan(
        StoredCalendar calendar,
        CalendarIntentContext context,
        CalendarWriteKind kind,
        string? before,
        string? after,
        IReadOnlyList<CalendarFieldKind> changed,
        CalendarEditScope? scope,
        CalendarTime? occurrence,
        string uid)
    {
        if (_planner is null)
        {
            return [];
        }

        try
        {
            return _planner.Plan(new CalendarInvitationInput(calendar.Account, calendar.Id, calendar.Capabilities, context.Editing.MyAddresses, kind, before, after, changed, scope, occurrence, uid));
        }
#pragma warning disable CA1031 // 寫入已經完成：規劃失敗只影響邀請，不能讓確認的交易失敗而重送
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            InvitationPlanFailed(_logger, calendar.Id.Value, kind, exception);
            return [];
        }
    }

    /// <summary>原文中每個事件的 <c>UID</c>；無法解讀時是空的。</summary>
    private static IEnumerable<string> UidsOf(string text) =>
        CalendarResourceParser.Parse(text, []) is { Status: CalendarResourceStatus.Readable } parsed ? parsed.Groups.Select(group => group.Uid) : [];

    private static string? UidOf(string? text) => text is null ? null : UidsOf(text).FirstOrDefault();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Calendar intent {ChangeId}: the server version changed since the intent was queued")]
    private static partial void ServerVersionChanged(ILogger logger, long changeId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} was already applied on the server; confirmed without writing")]
    private static partial void IntentAlreadyApplied(ILogger logger, long changeId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} diverged from the server ({Fields} fields); not written")]
    private static partial void IntentDiverged(ILogger logger, long changeId, int fields);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} cannot be applied to the server version ({Status})")]
    private static partial void EditRefused(ILogger logger, long changeId, CalendarApplyStatus status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Planning the invitations of a {Kind} write in calendar {CalendarId} failed; none recorded")]
    private static partial void InvitationPlanFailed(ILogger logger, long calendarId, CalendarWriteKind kind, Exception exception);

    /// <summary>讀回的結果：伺服器目前的版本與內容，或停止這一輪的步驟。</summary>
    private sealed record ReadBack(string? ETag, string? Content, Step? Stop);
}
