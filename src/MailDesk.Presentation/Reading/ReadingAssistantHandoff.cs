using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Snooze;

namespace MailDesk.Presentation.Reading;

/// <summary>
/// 閱讀助手的結果交給閱讀區既有功能的使用者動作：把建議回覆放進回覆草稿、從待辦開啟稍後處理的時間選擇器。
/// 兩者都是使用者在面板上按下按鈕才發生，與使用者自己回覆並貼上文字、自己開啟稍後處理相同；不經過 AI 的提案。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class ReadingAssistantHandoff : IAiReadingHandoff
{
    /// <summary>稍後處理到期限時，期限當天的喚回時刻（與「明天」等選項的早上相同）。</summary>
    public static readonly TimeOnly WakeTime = new(8, 0);

    private readonly IDraftService? _drafts;
    private readonly IComposeLauncher? _compose;
    private readonly Func<DraftFormat> _format;
    private readonly ITextClipboard _clipboard;
    private readonly ToastService _toasts;
    private readonly SnoozePickerViewModel? _snoozePicker;
    private readonly TimeProvider _time;

    /// <param name="drafts">草稿服務；沒有時不能放進回覆草稿。</param>
    /// <param name="compose">撰寫的入口；沒有時不能放進回覆草稿。</param>
    /// <param name="format">新草稿的格式（撰寫的偏好）。</param>
    /// <param name="clipboard">剪貼簿：已有回覆草稿時把文字放在這裡。</param>
    /// <param name="toasts">短暫通知。</param>
    /// <param name="snoozePicker">稍後處理的時間選擇器（確認後經由稍後處理的命令執行）；沒有時不能稍後處理。</param>
    /// <param name="time">現在的時間與本機時區。</param>
    public ReadingAssistantHandoff(
        IDraftService? drafts,
        IComposeLauncher? compose,
        Func<DraftFormat> format,
        ITextClipboard clipboard,
        ToastService toasts,
        SnoozePickerViewModel? snoozePicker,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(time);
        _drafts = drafts;
        _compose = compose;
        _format = format;
        _clipboard = clipboard;
        _toasts = toasts;
        _snoozePicker = snoozePicker;
        _time = time;
    }

    public bool CanReply => _drafts is not null && _compose is not null;

    public bool CanSnooze => _snoozePicker is not null;

    public async Task ReplyWithTextAsync(MessageId message, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_drafts is not { } drafts || _compose is not { } compose)
        {
            return;
        }

        if (await drafts.FindReplyDraftAsync(message, cancellationToken).ConfigureAwait(true) is { } existing)
        {
            await OpenExistingAsync(compose, existing, text, cancellationToken).ConfigureAwait(true);
            return;
        }

        DraftCreateResult created = await drafts.CreateAsync(new DraftCreateRequest(DraftKind.Reply, _format()) { Source = message }, cancellationToken).ConfigureAwait(true);
        switch (created)
        {
            case { Status: DraftCreateStatus.Created, Draft: { } draft }:
                await WriteLeadAsync(drafts, draft, text, cancellationToken).ConfigureAwait(true);
                await compose.OpenDraftAsync(draft, new ComposeOpenOptions { SaveWhenLoaded = true }, cancellationToken).ConfigureAwait(true);
                break;
            case { Status: DraftCreateStatus.Reused, Draft: { } reused }:
                await OpenExistingAsync(compose, reused, text, cancellationToken).ConfigureAwait(true);
                break;
            default:
                _toasts.Show(new Toast(AiReadingStrings.Get("Handoff.ReplyFailed")));
                break;
        }
    }

    public void OpenSnoozePicker(ThreadId thread, DateOnly? due)
    {
        if (_snoozePicker is not { } picker)
        {
            return;
        }

        picker.Open([thread]);
        if (due is not { } day || !picker.IsOpen)
        {
            return;
        }

        // 只預先填入還沒有過去的時間；已經過去時保留選擇器的預設，由使用者選
        DateTime local = day.ToDateTime(WakeTime);
        if (SnoozeTimes.ToInstant(local, _time.LocalTimeZone) > _time.GetUtcNow())
        {
            picker.CustomDate = local.Date;
            picker.CustomTime = WakeTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>已有回覆草稿：不改動它，文字放到剪貼簿，開啟草稿並說明由使用者貼上。</summary>
    private async Task OpenExistingAsync(IComposeLauncher compose, DraftId draft, string text, CancellationToken cancellationToken)
    {
        bool copied = _clipboard.TrySetText(text);
        await compose.OpenDraftAsync(draft, cancellationToken).ConfigureAwait(true);
        _toasts.Show(new Toast(AiReadingStrings.Get(copied ? "Handoff.ReplyExists" : "Result.CopyFailed")));
    }

    /// <summary>
    /// 把文字放在新建立的回覆草稿的開頭（簽名與引文之前），不算使用者的修改；HTML 與純文字由撰寫檢視在編輯器載入之後保存一次而跟上。
    /// 文件不是新建立的形式時不寫入。
    /// </summary>
    private static async Task WriteLeadAsync(IDraftService drafts, DraftId draft, string text, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> lines = AiProposalDrafts.Lines(text);
        if (lines.Count == 0
            || await drafts.GetAsync(draft, cancellationToken).ConfigureAwait(true) is not { Document: { } document } state
            || AiProposalDrafts.WithLeadLines(document, lines) is not { } updated)
        {
            return;
        }

        await drafts.SaveAsync(
            new DraftSaveRequest(draft, state.Revision, state.Identity, state.Addresses, state.Subject, state.Format, updated, state.BodyHtml ?? string.Empty, state.BodyText ?? string.Empty, UserModified: false),
            cancellationToken).ConfigureAwait(true);
    }
}
