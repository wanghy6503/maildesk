using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Drafts;

/// <summary>一份衝突副本與它原本的草稿。</summary>
/// <param name="Original">原本的草稿。</param>
/// <param name="OriginalSubject">原本的草稿的主旨；原本的草稿已不存在時為 <see langword="null"/>。</param>
public sealed record DraftConflict(DraftId Original, string? OriginalSubject);

/// <summary>
/// 草稿在介面上的動作：開啟（經 <see cref="IComposeLauncher"/>）、採用伺服器上其他用戶端的草稿再開啟、
/// 捨棄並以短暫通知提供 10 秒的「復原」。閱讀區的草稿卡片使用它；撰寫檢視的「捨棄」也可以用
/// <see cref="DiscardAsync"/> 得到相同的通知與復原。
/// </summary>
/// <remarks>
/// 預期的失敗（草稿已不存在、需要連線才能採用）以短暫通知說明，方法傳回 <see langword="false"/>；
/// 其他例外（例如資料庫錯誤）交給建構時指定的 <c>onFailure</c>，方法同樣傳回 <see langword="false"/>，不往外擲出。
/// 取消照常擲出 <see cref="OperationCanceledException"/>。所有成員都必須在介面執行緒上呼叫。
/// </remarks>
public sealed class DraftActions
{
    /// <summary>捨棄之後可以復原的時間；與草稿服務保留已捨棄草稿的時間相同。</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(10);

    private readonly IDraftService _drafts;
    private readonly IComposeLauncher? _launcher;
    private readonly ToastService _toasts;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = DraftStrings.Table;

    /// <param name="drafts">草稿服務。</param>
    /// <param name="launcher">開啟撰寫檢視的入口；還沒有撰寫介面時為 <see langword="null"/>，「繼續編輯」不可用並說明原因。</param>
    /// <param name="toasts">捨棄、復原與失敗的短暫通知。</param>
    /// <param name="onFailure">預期之外的例外；呼叫端記錄並告知使用者。</param>
    public DraftActions(IDraftService drafts, IComposeLauncher? launcher, ToastService toasts, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(onFailure);
        _drafts = drafts;
        _launcher = launcher;
        _toasts = toasts;
        _onFailure = onFailure;
    }

    /// <summary>「繼續編輯」不可用的原因（還沒有撰寫介面）；可用時為 <see langword="null"/>。</summary>
    public string? OpenUnavailableReason => _launcher is null ? _text["ComposeUnavailable"] : null;

    /// <summary>開啟一份本機草稿。草稿已不存在或不是編輯中時說明並傳回 <see langword="false"/>。</summary>
    public Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken) =>
        GuardAsync(() => OpenCoreAsync(draft, cancellationToken));

    /// <summary>
    /// 繼續編輯伺服器上不屬於任何本機草稿的草稿郵件：先採用（下載它的內容、建立沿用它 Message-ID 的本機草稿），再開啟。
    /// 那封郵件已經屬於一份本機草稿時直接開啟那一份。需要連線而離線時說明並傳回 <see langword="false"/>。
    /// </summary>
    public Task<bool> ContinueServerDraftAsync(MessageId message, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            if (_launcher is null)
            {
                _toasts.Show(new Toast(_text["ComposeUnavailable"]));
                return false;
            }

            DraftAdoptResult result = await _drafts.AdoptAsync(message, cancellationToken);
            switch (result)
            {
                case { Status: DraftAdoptStatus.Created or DraftAdoptStatus.AlreadyLocal, Draft: { } draft }:
                    return await OpenCoreAsync(draft, cancellationToken);
                case { Status: DraftAdoptStatus.ContentUnavailable }:
                    _toasts.Show(new Toast(_text["AdoptNeedsConnection"]));
                    return false;
                default:
                    _toasts.Show(new Toast(_text["NotOpenable"]));
                    return false;
            }
        });

    /// <summary>
    /// 捨棄一份本機草稿：它立即從清單與閱讀區消失，短暫通知提供 10 秒的「復原」。
    /// 草稿已不是編輯中時說明並傳回 <see langword="false"/>。
    /// </summary>
    public Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            if (!await _drafts.DiscardAsync(draft, cancellationToken))
            {
                _toasts.Show(new Toast(_text["NotDiscardable"]));
                return false;
            }

            ShowUndo(draft);
            return true;
        });

    /// <summary>
    /// 捨棄伺服器上不屬於任何本機草稿的草稿郵件（建立一份記錄它的已捨棄草稿，由草稿同步刪除伺服器上的副本），
    /// 同樣提供 10 秒的「復原」。郵件已不存在或已經屬於本機草稿時說明並傳回 <see langword="false"/>。
    /// </summary>
    public Task<bool> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken) =>
        GuardAsync(async () =>
        {
            if (await _drafts.DiscardServerDraftAsync(message, cancellationToken) is not { } tombstone)
            {
                _toasts.Show(new Toast(_text["NotDiscardable"]));
                return false;
            }

            ShowUndo(tombstone);
            return true;
        });

    /// <summary>
    /// 一份草稿是不是衝突副本；是的時候傳回它原本的草稿與那份草稿的主旨。草稿不存在或不是衝突副本時為 <see langword="null"/>。
    /// </summary>
    public async Task<DraftConflict?> FindConflictAsync(DraftId draft, CancellationToken cancellationToken)
    {
        if (await _drafts.GetAsync(draft, cancellationToken) is not { ConflictOf: { } original })
        {
            return null;
        }

        DraftEditState? source = await _drafts.GetAsync(original, cancellationToken);
        return new DraftConflict(original, source?.Subject);
    }

    private async Task<bool> OpenCoreAsync(DraftId draft, CancellationToken cancellationToken)
    {
        if (_launcher is null)
        {
            _toasts.Show(new Toast(_text["ComposeUnavailable"]));
            return false;
        }

        if (!await _launcher.OpenDraftAsync(draft, cancellationToken))
        {
            _toasts.Show(new Toast(_text["NotOpenable"]));
            return false;
        }

        return true;
    }

    private void ShowUndo(DraftId draft) =>
        _toasts.Show(new Toast(
            _text["Discarded"],
            new FeedbackAction(_text["Undo"], () => UndoAsync(draft), _onFailure),
            UndoWindow));

    private async Task UndoAsync(DraftId draft)
    {
        bool restored = await _drafts.UndoDiscardAsync(draft, CancellationToken.None);
        _toasts.Show(new Toast(_text[restored ? "Restored" : "UndoExpired"]));
    }

    private async Task<bool> GuardAsync(Func<Task<bool>> work)
    {
        try
        {
            return await work();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // 介面動作不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
            return false;
        }
#pragma warning restore CA1031
    }
}
