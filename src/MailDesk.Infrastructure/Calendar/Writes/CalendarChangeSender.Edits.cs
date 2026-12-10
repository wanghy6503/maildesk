using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Writes;

/// <summary>
/// 事件編輯的意圖的送出：每一次都在伺服器最後確認的原文上以引擎重新套用，依三種結果處理——已套用時以條件寫入送出、
/// 早已套用時不送出直接確認（不遞增序號）、已分歧（或目標已不存在）時不送出並列入需要處理。
/// 所以同步先取回他人的修改時也不會靜默覆寫。412 時讀回目前的版本、更新保存的原文並重新套用一次。
/// </summary>
/// <remarks>
/// <para>
/// 建立以 <c>If-None-Match: *</c>（412 時讀回確認是不是同一個事件）；修改與截止以 <c>If-Match</c>；刪除資源以 <c>If-Match</c>，404 視為成功；
/// 分割先建立剩下的部分、成功後在同一個交易中記錄步驟，再截止原系列，所以原系列不會在剩下的部分建立之前截止；
/// 兩個資源的復原同樣分兩步：建設性的那一個確認之後才送出破壞性的那一個；
/// 復原比較預期的內容，伺服器上沒有它時以原來的網址重新建立。403 與被拒絕的內容放棄並列入需要處理，本機回到伺服器的版本。
/// </para>
/// <para>
/// 要寄的邀請在每次寫入之前記錄（寫入前的記錄）：以這次要寫入的內容呼叫規劃者，記為等待寫入並標示這一步已送出寫入；
/// 確認時改為待寄。確定沒有到達伺服器的寫入（版本衝突、被拒、帳密被拒）把標示恢復為這一輪送出之前的值，暫時的錯誤保留它
/// （寫入可能已經完成）。之後是早已套用時，已送出寫入的寄出記錄的邀請，從未送出寫入的（其他地方做了相同的修改）不寄。
/// 移除被取消的事件不寄任何邀請。
/// </para>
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
            return await AlreadyAppliedAsync(id, resource.Id, change.Written, cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        Uri href = resource.Href;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!await PrepareAsync(id, 0, () => Plan(calendar, context, CalendarWriteKind.Create, null, intent.Text, FieldComparison.All, null, null, intent.Uid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = await client.CreateAsync(calendar.Href, NameOf(href), intent.Text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, intent.Text, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict:
                    // 同名的資源已存在：之前的一輪建立成功而回應遺失時是同一個事件（那一輪已送出寫入），否則換一個名稱
                    if (await CreatedEarlierAsync(result.Href, intent.Uid, client, cancellationToken).ConfigureAwait(false) is { } earlier)
                    {
                        await _store.ConfirmWrittenAsync(id, resource.Id, result.Href, earlier.ETag!, earlier.Content!, change.Written, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: true);
                    }

                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
                    href = new Uri(DavHref.AsCollection(calendar.Href), DavResourceNames.Create(DavServiceKind.CalDav));
                    await _store.RenameUncreatedAsync(resource.Id, href, cancellationToken).ConfigureAwait(false);
                    continue;
                default:
                    return await FailedEditingAsync(id, result, change.Written, cancellationToken).ConfigureAwait(false);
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
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, change.Written, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            if (!await PrepareAsync(id, 0, () => Plan(calendar, context, CalendarWriteKind.Edit, before, text, applied.ChangedFields, intent.Scope, intent.Occurrence, intent.Uid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = await client.UpdateAsync(resource.Href, etag, text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, text, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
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
                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    // 修改時副本已在伺服器刪除：伺服器上沒有它，目標已不存在
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, change.Written, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Step> SendDeleteAsync(CalendarChangeId id, StoredChange change, CalendarDeleteIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await AlreadyAppliedAsync(id, null, change.Written, cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, intent.Force);
        (string? current, string? etag) = (resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is null)
            {
                // 伺服器上已經沒有它：要刪除的已經不存在
                return await AlreadyAppliedAsync(id, resource.Id, change.Written, cancellationToken).ConfigureAwait(false);
            }

            if (current is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.Delete(current, intent.Uid, intent.Occurrence, intent.Scope, intent.Seen, engine);
            if (applied.Status != CalendarApplyStatus.Applied)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, change.Written, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            string? after = applied.DeletesResource ? null : applied.Text;
            if (!await PrepareAsync(id, 0, () => Plan(calendar, context, CalendarWriteKind.Delete, before, after, applied.ChangedFields, intent.Scope, intent.Occurrence, intent.Uid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = applied.DeletesResource
                ? await client.DeleteAsync(resource.Href, etag, cancellationToken).ConfigureAwait(false)
                : await client.UpdateAsync(resource.Href, etag, applied.Text!, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded when applied.DeletesResource:
                    await _store.ConfirmDeletedAsync(id, resource.Id, written: true, cancellationToken).ConfigureAwait(false);
                    IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
                    return Step.Done(sent: true);
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, applied.Text!, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    // 伺服器上已經沒有它：刪除已經完成，但不是這一次寫入的（之前的一輪已送出寫入時才寄出記錄的邀請）
                    await _store.ConfirmDeletedAsync(id, resource.Id, change.Written, cancellationToken).ConfigureAwait(false);
                    return Step.Done(sent: false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        // 讀回時已經不存在：刪除已經完成
                        await _store.ConfirmDeletedAsync(id, resource.Id, change.Written, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: false);
                    }

                    if (refreshed.Stop is { } stop)
                    {
                        return stop;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, change.Written, cancellationToken).ConfigureAwait(false);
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

        // 第二步的已送出寫入：剛完成第一步時是 0（記錄步驟時歸零）
        bool written = change.Step == 1 && change.Written;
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
                return await NotWrittenAsync(id, resource.Id, split.Status, split.DivergedFields, written, cancellationToken).ConfigureAwait(false);
            }

            string before = current;
            if (!await PrepareAsync(id, 1, () => Plan(calendar, context, CalendarWriteKind.Split, before, truncated, split.ChangedFields, CalendarEditScope.ThisAndFollowing, intent.Occurrence, intent.Uid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = await client.UpdateAsync(resource.Href, etag, truncated, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, truncated, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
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
                    await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, written, cancellationToken).ConfigureAwait(false);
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
            return await NotWrittenAsync(id, original.Id, split.Status, split.DivergedFields, change.Written, cancellationToken).ConfigureAwait(false);
        }

        StoredResource? remainder = await ResourceAsync(change.RelatedResource, cancellationToken).ConfigureAwait(false);
        if (remainder is null)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-remainder", cancellationToken).ConfigureAwait(false);
        }

        if (remainder.ETag is { } existing && remainder.Content is { } stored)
        {
            // 之前的一輪已經建立（記錄步驟之前中斷），同步取得了它
            await _store.RecordFirstStepAsync(id, remainder.Id, remainder.Href, existing, stored, change.Written, cancellationToken).ConfigureAwait(false);
            return null;
        }

        Uri href = remainder.Href;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!await PrepareAsync(id, 0, () => Plan(calendar, context, CalendarWriteKind.Split, null, text, split.ChangedFields, CalendarEditScope.ThisAndFollowing, intent.Occurrence, intent.NewUid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = await client.CreateAsync(calendar.Href, NameOf(href), text, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded:
                    (string? etag, string? content, Step? stop) = await ConfirmedContentAsync(result, text, client, cancellationToken).ConfigureAwait(false);
                    if (stop is { } stopped)
                    {
                        return stopped;
                    }

                    await _store.RecordFirstStepAsync(id, remainder.Id, result.Href, etag!, content!, written: true, cancellationToken).ConfigureAwait(false);
                    return null;
                case DavResourceOutcome.VersionConflict:
                    if (await CreatedEarlierAsync(result.Href, intent.NewUid, client, cancellationToken).ConfigureAwait(false) is { } earlier)
                    {
                        await _store.RecordFirstStepAsync(id, remainder.Id, result.Href, earlier.ETag!, earlier.Content!, change.Written, cancellationToken).ConfigureAwait(false);
                        return null;
                    }

                    await _store.RevertWriteAsync(id, change.Written, cancellationToken).ConfigureAwait(false);
                    href = new Uri(DavHref.AsCollection(calendar.Href), DavResourceNames.Create(DavServiceKind.CalDav));
                    await _store.RenameUncreatedAsync(remainder.Id, href, cancellationToken).ConfigureAwait(false);
                    continue;
                default:
                    // 第一步放棄：不做第二步，剩下的部分沒有建立（放棄時刪除）
                    return await FailedEditingAsync(id, result, change.Written, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 復原：伺服器目前的內容等於預期的內容時寫入目標的內容（目標不存在時刪除資源；伺服器上沒有它時以原來的網址重新建立），
    /// 等於目標的內容時早已套用，其他情形已分歧。強制時不比較預期的內容。兩個資源時分兩步：第一個（建設性的）確認之後才送出第二個，
    /// 第一個已分歧、被拒或放棄時第二個不送出。
    /// </summary>
    private async Task<Step> SendRestoreAsync(CalendarChangeId id, StoredChange change, CalendarRestoreIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        bool written = change.Written;
        if (change.Step == 0)
        {
            StoredResource? first = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
            if (first is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-resource", cancellationToken).ConfigureAwait(false);
            }

            CalendarEditContext forFirst = context.For(intent.Now, intent.Force);
            Step? done = await RestorePartAsync(id, intent, intent.First, first, 0, intent.Then is null, written, calendar, context, forFirst, client, cancellationToken).ConfigureAwait(false);
            if (done is { } result)
            {
                return result;
            }

            // 第一個已確認（記錄步驟時已送出寫入的標示歸零、覆寫只用於第一個），接著送出第二個
            (written, intent) = (false, intent with { Force = false });
        }

        CalendarEditContext engine = context.For(intent.Now, intent.Force);

        StoredResource? second = await ResourceAsync(change.RelatedResource, cancellationToken).ConfigureAwait(false);
        if (second is null || intent.Then is not { } then)
        {
            return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-resource", cancellationToken).ConfigureAwait(false);
        }

        return await RestorePartAsync(id, intent, then, second, 1, last: true, written, calendar, context, engine, client, cancellationToken).ConfigureAwait(false)
            ?? Step.Done(sent: true);
    }

    /// <summary>
    /// 復原的一個資源。最後一步確認時刪除意圖；不是最後一步時記錄進入下一步並傳回 <see langword="null"/>，其他情形傳回這一輪的結果。
    /// </summary>
    private async Task<Step?> RestorePartAsync(
        CalendarChangeId id,
        CalendarRestoreIntent intent,
        CalendarRestorePart part,
        StoredResource resource,
        int step,
        bool last,
        bool written,
        StoredCalendar calendar,
        CalendarIntentContext context,
        CalendarEditContext engine,
        DavClient client,
        CancellationToken cancellationToken)
    {
        string uid = UidOf(part.Target ?? part.Expected) ?? string.Empty;
        (string? current, string? etag) = (resource.ETag is null ? null : resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is not null && current is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.Restore(current, intent.Force ? current : part.Expected, part.Target, engine);
            if (applied.Status == CalendarApplyStatus.AlreadyApplied || (applied is { Status: CalendarApplyStatus.Applied, DeletesResource: true } && etag is null))
            {
                // 已經是目標的內容（或要刪除的已經不在伺服器上）
                if (last)
                {
                    return await AlreadyAppliedAsync(id, resource.Id, written, cancellationToken).ConfigureAwait(false);
                }

                await _store.RecordFirstStepAsync(id, resource.Id, resource.Href, etag, current, written, cancellationToken).ConfigureAwait(false);
                return null;
            }

            if (applied.Status != CalendarApplyStatus.Applied)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, applied.DivergedFields, written, cancellationToken).ConfigureAwait(false);
            }

            string? before = current;
            string? after = applied.DeletesResource ? null : applied.Text;
            if (!await PrepareAsync(id, step, () => Plan(calendar, context, CalendarWriteKind.Restore, before, after, applied.ChangedFields, null, null, uid), cancellationToken).ConfigureAwait(false))
            {
                return Step.Done(sent: false);
            }

            DavResourceResult result = applied.DeletesResource
                ? await client.DeleteAsync(resource.Href, etag!, cancellationToken).ConfigureAwait(false)
                : etag is null
                    ? await client.CreateAsync(calendar.Href, NameOf(resource.Href), applied.Text!, cancellationToken).ConfigureAwait(false)
                    : await client.UpdateAsync(resource.Href, etag, applied.Text!, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded when applied.DeletesResource:
                    IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
                    if (last)
                    {
                        await _store.ConfirmDeletedAsync(id, resource.Id, written: true, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: true);
                    }

                    await _store.RecordFirstStepAsync(id, resource.Id, resource.Href, null, null, written: true, cancellationToken).ConfigureAwait(false);
                    return null;
                case DavResourceOutcome.Succeeded when last:
                    return await ConfirmAsync(id, resource.Id, result, applied.Text!, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.Succeeded:
                    (string? confirmedETag, string? content, Step? stop) = await ConfirmedContentAsync(result, applied.Text!, client, cancellationToken).ConfigureAwait(false);
                    if (stop is { } stopped)
                    {
                        return stopped;
                    }

                    await _store.RecordFirstStepAsync(id, resource.Id, result.Href, confirmedETag, content, written: true, cancellationToken).ConfigureAwait(false);
                    return null;
                case DavResourceOutcome.NotFound when applied.DeletesResource:
                    // 要刪除的已經不在伺服器上：不是這一次寫入的
                    if (last)
                    {
                        await _store.ConfirmDeletedAsync(id, resource.Id, written, cancellationToken).ConfigureAwait(false);
                        return Step.Done(sent: false);
                    }

                    await _store.RecordFirstStepAsync(id, resource.Id, resource.Href, null, null, written, cancellationToken).ConfigureAwait(false);
                    return null;
                case DavResourceOutcome.NotFound when etag is not null:
                    // 伺服器上已經沒有它：以伺服器上沒有它重新判斷（預期的內容存在時已分歧）
                    await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
                    await _store.LeaveServerAsync(resource.Id, cancellationToken).ConfigureAwait(false);
                    (current, etag) = (null, null);
                    continue;
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        (current, etag) = (null, null);
                        continue;
                    }

                    if (refreshed.Stop is { } halted)
                    {
                        return halted;
                    }

                    (current, etag) = (refreshed.Content, refreshed.ETag);
                    continue;
                case DavResourceOutcome.VersionConflict:
                    await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
                    return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
                default:
                    return await FailedEditingAsync(id, result, written, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 移除被取消的事件（來賓的副本）：整個事件時刪除資源，某一次時寫入排除。不比較看到的值、不改序號與時間戳記、不寄邀請。
    /// </summary>
    private async Task<Step> SendCancelAsync(CalendarChangeId id, StoredChange change, CalendarCancelIntent intent, StoredCalendar calendar, DavClient client, CancellationToken cancellationToken)
    {
        StoredResource? resource = await TargetAsync(change, cancellationToken).ConfigureAwait(false);
        if (resource is null)
        {
            return await AlreadyAppliedAsync(id, null, written: false, cancellationToken).ConfigureAwait(false);
        }

        CalendarIntentContext context = await _store.GetIntentContextAsync(calendar.Id, cancellationToken).ConfigureAwait(false);
        CalendarEditContext engine = context.For(intent.Now, force: false);
        (string? current, string? etag) = (resource.Content, resource.ETag);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (etag is null)
            {
                return await AlreadyAppliedAsync(id, resource.Id, written: false, cancellationToken).ConfigureAwait(false);
            }

            if (current is null)
            {
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, "no-content", cancellationToken).ConfigureAwait(false);
            }

            CalendarApplyResult applied = CalendarEventEditor.ApplyCancellation(current, intent.Uid, intent.Occurrence, engine);
            if (applied.Status != CalendarApplyStatus.Applied)
            {
                return await NotWrittenAsync(id, resource.Id, applied.Status, [], written: false, cancellationToken).ConfigureAwait(false);
            }

            DavResourceResult result = applied.DeletesResource
                ? await client.DeleteAsync(resource.Href, etag, cancellationToken).ConfigureAwait(false)
                : await client.UpdateAsync(resource.Href, etag, applied.Text!, cancellationToken).ConfigureAwait(false);
            switch (result.Outcome)
            {
                case DavResourceOutcome.Succeeded when applied.DeletesResource:
                    await _store.ConfirmDeletedAsync(id, resource.Id, written: false, cancellationToken).ConfigureAwait(false);
                    IntentWritten(_logger, id.Value, result.StatusCode ?? 0);
                    return Step.Done(sent: true);
                case DavResourceOutcome.Succeeded:
                    return await ConfirmAsync(id, resource.Id, result, applied.Text!, client, cancellationToken).ConfigureAwait(false);
                case DavResourceOutcome.NotFound:
                    await _store.ConfirmDeletedAsync(id, resource.Id, written: false, cancellationToken).ConfigureAwait(false);
                    return Step.Done(sent: false);
                case DavResourceOutcome.VersionConflict when attempt == 0:
                    if (await ReadBackAsync(id, resource, client, cancellationToken).ConfigureAwait(false) is not { } refreshed)
                    {
                        await _store.ConfirmDeletedAsync(id, resource.Id, written: false, cancellationToken).ConfigureAwait(false);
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
                    return await FailedEditingAsync(id, result, written: false, cancellationToken).ConfigureAwait(false);
            }
        }

        return await ConflictAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 引擎沒有寫入：早已套用時直接確認（<paramref name="written"/> 時寄出寫入之前記的邀請）；已分歧時列入需要處理並記下欄位；
    /// 目標不存在時比照已分歧（沒有欄位，不能覆寫）；角色、範圍、欄位或原文不允許時列入需要處理（內容無法安全地修改）。
    /// </summary>
    private async Task<Step> NotWrittenAsync(
        CalendarChangeId id,
        CalendarResourceId resource,
        CalendarApplyStatus status,
        IReadOnlyList<CalendarFieldKind> diverged,
        bool written,
        CancellationToken cancellationToken)
    {
        switch (status)
        {
            case CalendarApplyStatus.AlreadyApplied:
                return await AlreadyAppliedAsync(id, resource, written, cancellationToken).ConfigureAwait(false);
            case CalendarApplyStatus.Diverged:
                return await DivergedAsync(id, diverged, cancellationToken).ConfigureAwait(false);
            case CalendarApplyStatus.NotFound:
                return await DivergedAsync(id, [], cancellationToken).ConfigureAwait(false);
            default:
                EditRefused(_logger, id.Value, status);
                return await AbandonAsync(id, CalendarAttentionReason.UnsafeContent, status.ToString(), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 早已套用：不寫入，直接確認。<paramref name="written"/> 是這筆意圖（這一步）在這一輪之前已送出寫入：寫入可能在伺服器上完成了，
    /// 寄出記錄的邀請；否則是其他地方做了相同的修改，不寄。
    /// </summary>
    private async Task<Step> AlreadyAppliedAsync(CalendarChangeId id, CalendarResourceId? resource, bool written, CancellationToken cancellationToken)
    {
        await _store.ConfirmUnchangedAsync(id, resource, written, cancellationToken).ConfigureAwait(false);
        IntentAlreadyApplied(_logger, id.Value, written);
        return Step.Done(sent: false);
    }

    private async Task<Step> DivergedAsync(CalendarChangeId id, IReadOnlyList<CalendarFieldKind> fields, CancellationToken cancellationToken)
    {
        await _store.MarkDivergedAsync(id, fields, cancellationToken).ConfigureAwait(false);
        IntentDiverged(_logger, id.Value, fields.Count);
        return Step.Done(sent: false);
    }

    /// <summary>
    /// 事件編輯的寫入失敗：暫時的錯誤停止這一輪（寫入可能已經到達伺服器，已送出寫入的標示保留）；帳密被拒停止這一輪
    /// （確定沒有寫入，標示恢復）；404（集合已不存在）、403 與被拒絕的內容放棄並列入需要處理。
    /// </summary>
    private async Task<Step> FailedEditingAsync(CalendarChangeId id, DavResourceResult result, bool written, CancellationToken cancellationToken)
    {
        switch (result.Outcome)
        {
            case DavResourceOutcome.Transient:
                return Step.Stopped(result);
            case DavResourceOutcome.CredentialRejected:
                await _store.RevertWriteAsync(id, written, cancellationToken).ConfigureAwait(false);
                return Step.Stopped(result);
            case DavResourceOutcome.NotFound:
                return await AbandonAsync(id, CalendarAttentionReason.CalendarDeleted, Detail(result), cancellationToken).ConfigureAwait(false);
            default:
                return await AbandonAsync(id, CalendarAttentionReason.Rejected, Detail(result), cancellationToken).ConfigureAwait(false);
        }
    }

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

    /// <summary>同名的資源已存在時讀回：是 <paramref name="uid"/> 的事件時是之前建立成功的，傳回它；否則為 <see langword="null"/>。</summary>
    private static async Task<DavResourceResult?> CreatedEarlierAsync(Uri href, string uid, DavClient client, CancellationToken cancellationToken)
    {
        DavResourceResult current = await client.GetAsync(href, cancellationToken).ConfigureAwait(false);
        return current is { Outcome: DavResourceOutcome.Succeeded, ETag: not null, Content: { } content } && UidsOf(content).Contains(uid, StringComparer.Ordinal)
            ? current
            : null;
    }

    /// <summary>送出寫入之前：以要寫入的內容規劃邀請並記為等待寫入、標示已送出寫入。意圖已不在待送出時傳回 <see langword="false"/>（不寫入）。</summary>
    private Task<bool> PrepareAsync(CalendarChangeId id, int step, Func<IReadOnlyList<CalendarInvitationPlan>> plan, CancellationToken cancellationToken) =>
        _store.PrepareWriteAsync(id, step, plan, cancellationToken);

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
    /// 寫入之前的交易中決定要寄的邀請；沒有規劃者時不記錄。規劃者擲出例外時記錄並不寄（不能因為邀請而讓寫入不送出）。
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
#pragma warning disable CA1031 // 規劃失敗只影響邀請，不能讓寫入因此不送出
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar intent {ChangeId} was already applied on the server; confirmed without writing (written before: {Written})")]
    private static partial void IntentAlreadyApplied(ILogger logger, long changeId, bool written);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} diverged from the server ({Fields} fields); not written")]
    private static partial void IntentDiverged(ILogger logger, long changeId, int fields);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar intent {ChangeId} cannot be applied to the server version ({Status})")]
    private static partial void EditRefused(ILogger logger, long changeId, CalendarApplyStatus status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Planning the invitations of a {Kind} write in calendar {CalendarId} failed; none recorded")]
    private static partial void InvitationPlanFailed(ILogger logger, long calendarId, CalendarWriteKind kind, Exception exception);

    /// <summary>讀回的結果：伺服器目前的版本與內容，或停止這一輪的步驟。</summary>
    private sealed record ReadBack(string? ETag, string? Content, Step? Stop);
}
