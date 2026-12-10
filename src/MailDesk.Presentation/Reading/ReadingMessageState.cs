using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Presentation.Reading;

/// <summary>一封郵件的內文處在哪一個階段。</summary>
internal enum BodyPhase
{
    /// <summary>還沒有展開過，也還沒有讀過。</summary>
    Idle,

    /// <summary>正在請求下載或讀取。</summary>
    Loading,

    /// <summary>已產生框架內容。</summary>
    Ready,

    /// <summary>無法顯示，原因記在 <see cref="ReadingMessageState.Outcome"/>。</summary>
    Unavailable,
}

/// <summary>一個附件的下載狀態。</summary>
internal sealed class AttachmentState
{
    public ReadingAttachmentState State { get; set; }

    public double? Progress { get; set; }

    /// <summary>下載中時可以取消。</summary>
    public CancellationTokenSource? Download { get; set; }
}

/// <summary>閱讀區為討論串中的一封郵件保留的狀態；卡片由它產生。</summary>
internal sealed class ReadingMessageState(ThreadMessage message)
{
    public ThreadMessage Message { get; set; } = message;

    public MessageId Id => Message.Id;

    /// <summary>所有副本都在垃圾郵件或垃圾桶（或在這兩個檢視中反過來），依 5.3 的規則不顯示。</summary>
    public bool Hidden { get; set; }

    public bool Expanded { get; set; }

    /// <summary>使用者自己展開或摺疊過；重新讀取時保留他的選擇。</summary>
    public bool ChosenByUser { get; set; }

    public BodyPhase Phase { get; set; }

    /// <summary>內文無法顯示的原因；可以顯示時為 <see langword="null"/>。</summary>
    public ContentOutcome? Outcome { get; set; }

    /// <summary>內容檔案遺失後已經重新請求過一次；只重試一次。</summary>
    public bool RetriedAfterMissing { get; set; }

    /// <summary>
    /// 已經請求過下載。請求回報完成之後內文仍然讀不到時不再請求：再請求一次也只會得到同樣的結果。
    /// </summary>
    public bool RequestedDownload { get; set; }

    /// <summary>郵件沒有任何內文部分。</summary>
    public bool HasNoText { get; set; }

    /// <summary>開始下載的時間；超過十秒時骨架加上「仍在下載…」。</summary>
    public DateTimeOffset? LoadingSince { get; set; }

    /// <summary>最近一次產生的框架；還沒有產生時為 <see langword="null"/>。</summary>
    public RenderedMessage? Rendered { get; set; }

    /// <summary>
    /// 使用者在閱讀頁上切換末端引文後的選擇（展開為 <see langword="true"/>）；沒有切換過時為 <see langword="null"/>，依內容管線的預設。
    /// 只在這個閱讀區、這次顯示中有效。
    /// </summary>
    public bool? QuoteExpanded { get; set; }

    /// <summary>末端引文此刻是否摺疊：使用者切換過時依他的選擇，否則依內容管線的預設。沒有框架時為 <see langword="false"/>。</summary>
    public bool QuoteCollapsed => Rendered is { HasQuote: true } rendered && (QuoteExpanded is { } expanded ? !expanded : rendered.QuoteFoldedByDefault);

    /// <summary>這封郵件的內嵌部分；下載完成後重新產生框架時比對。</summary>
    public IReadOnlyList<InlinePartInfo> InlineParts { get; set; } = [];

    /// <summary>使用者對這封郵件放行遠端內容（只在這次執行有效）。</summary>
    public bool RemoteAllowedOnce { get; set; }

    /// <summary>使用者選擇顯示完整內容（不截斷）。</summary>
    public bool Untruncated { get; set; }

    /// <summary>使用者選擇以純文字閱讀這封郵件（每段整體轉換）；只在這個閱讀區、這次顯示中有效。</summary>
    public bool PlainTextReading { get; set; }

    /// <summary>卡片顯示的摘要（依這封郵件的有效模式轉換過）；還沒有取得時為 <see langword="null"/>，以原文顯示。</summary>
    public string? DisplaySnippet { get; set; }

    /// <summary>草稿是衝突副本時的標示文字；其他郵件為 <see langword="null"/>。</summary>
    public string? Conflict { get; set; }

    /// <summary>卡片的動作與此刻的可用性；最後一次產生卡片時的值。</summary>
    public IReadOnlyList<ReadingCardActionState> Actions { get; set; } = [];

    /// <summary>附件的狀態，以 MIME 部分編號為鍵。</summary>
    public Dictionary<string, AttachmentState> Attachments { get; } = new(StringComparer.Ordinal);

    /// <summary>郵件中的會議邀請；沒有邀請、尚未讀取或無法解析時為 <see langword="null"/>。</summary>
    public Core.Invites.MessageInvite? Invite { get; set; }

    /// <summary>邀請卡片；沒有邀請時為 <see langword="null"/>。邀請或它的進行狀態改變時重新產生。</summary>
    public ReadingInvite? InviteCard { get; set; }

    /// <summary>邀請的回覆正在送出：這段期間不接受同一張卡片的其他邀請動作。</summary>
    public bool InviteBusy { get; set; }

    /// <summary>上一次回覆或匯出的結果說明（已在地化）；沒有時為 <see langword="null"/>。</summary>
    public string? InviteNote { get; set; }

    /// <summary>邀請卡片上「同時加入行事曆」勾選中（預設勾選）。</summary>
    public bool InviteAddToCalendar { get; set; } = true;

    /// <summary>邀請卡片上選擇的行事曆；沒有選擇過時為 <see langword="null"/>（使用預設）。</summary>
    public Core.Calendar.CalendarId? InviteCalendarChoice { get; set; }

    /// <summary>上一次回覆時行事曆寫入的結果說明（已在地化）；沒有時為 <see langword="null"/>。</summary>
    public string? InviteCalendarNote { get; set; }

    public AttachmentState AttachmentFor(string section)
    {
        if (!Attachments.TryGetValue(section, out AttachmentState? state))
        {
            state = new AttachmentState();
            Attachments[section] = state;
        }

        return state;
    }
}
