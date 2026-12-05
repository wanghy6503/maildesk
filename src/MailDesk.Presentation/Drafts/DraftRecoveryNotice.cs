using MailDesk.Core.Compose.Drafts;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Drafts;

/// <summary>
/// 當機後啟動時的草稿復原：請草稿服務清除上次執行仍是開啟中的草稿（未修改的直接刪除），
/// 其餘以通知列出，提供「開啟」（開啟每一份）與「略過」。內容是最後一次保存的修訂。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class DraftRecoveryNotice
{
    /// <summary>通知的識別碼。</summary>
    public const string NotificationId = "drafts.recovered";

    /// <summary>通知的說明中最多列出幾份草稿的主旨，其餘以總數表示。</summary>
    internal const int ListedSubjects = 3;

    private readonly IDraftService _drafts;
    private readonly IComposeLauncher? _launcher;
    private readonly NotificationBarService _notifications;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = DraftStrings.Table;

    /// <param name="drafts">草稿服務。</param>
    /// <param name="launcher">開啟撰寫檢視的入口；還沒有撰寫介面時為 <see langword="null"/>，通知只有「略過」。</param>
    /// <param name="notifications">內容區頂端的通知列。</param>
    /// <param name="onFailure">開啟草稿時預期之外的例外。</param>
    public DraftRecoveryNotice(IDraftService drafts, IComposeLauncher? launcher, NotificationBarService notifications, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(onFailure);
        _drafts = drafts;
        _launcher = launcher;
        _notifications = notifications;
        _onFailure = onFailure;
    }

    /// <summary>
    /// 應用程式啟動時呼叫一次（主視窗出現之前或之後都可以，通知列在主視窗上）。
    /// 傳回列在通知中的草稿；沒有時不發布通知。
    /// </summary>
    public async Task<IReadOnlyList<RecoveredDraft>> CheckAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RecoveredDraft> recovered = await _drafts.RecoverAfterCrashAsync(cancellationToken);
        if (recovered.Count == 0)
        {
            return recovered;
        }

        var actions = new List<FeedbackAction>(2);
        if (_launcher is { } launcher)
        {
            actions.Add(new FeedbackAction(_text["RecoveredOpen"], () => OpenAllAsync(launcher, recovered), _onFailure));
        }

        actions.Add(new FeedbackAction(_text["RecoveredSkip"], Skip, _onFailure));
        _notifications.Publish(new Notification(
            NotificationId,
            NotificationSeverity.Info,
            recovered.Count == 1 ? _text["RecoveredTitleOne"] : _text.Format("RecoveredTitleMany", recovered.Count),
            _text.Format("RecoveredMessage", Subjects(recovered)))
        {
            Actions = actions,
            ShowAgainAfterDismissed = true,
        });
        return recovered;
    }

    private string Subjects(IReadOnlyList<RecoveredDraft> recovered)
    {
        string listed = string.Join(
            _text["SubjectSeparator"],
            recovered.Take(ListedSubjects).Select(draft => _text.Format("QuotedSubject", draft.Subject.Length > 0 ? draft.Subject : _text["NoSubject"])));
        return recovered.Count <= ListedSubjects ? listed : _text.Format("RecoveredMore", listed, recovered.Count);
    }

    private async Task OpenAllAsync(IComposeLauncher launcher, IReadOnlyList<RecoveredDraft> recovered)
    {
        _notifications.Remove(NotificationId);
        foreach (RecoveredDraft draft in recovered)
        {
            await launcher.OpenDraftAsync(draft.Draft, CancellationToken.None);
        }
    }

    private Task Skip()
    {
        _notifications.Remove(NotificationId);
        return Task.CompletedTask;
    }
}
