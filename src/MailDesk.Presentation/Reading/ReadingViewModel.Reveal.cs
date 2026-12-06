using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Reading;

/// <summary>由閱讀區以外的介面（例如 AI 助手的來源清單）選到討論串中的一封郵件。</summary>
public sealed partial class ReadingViewModel
{
    /// <summary>
    /// 展開一封顯示中的郵件並要求閱讀頁捲到它的卡片。郵件不在目前的討論串或被隱藏時不做任何事。
    /// </summary>
    public async Task RevealMessageAsync(MessageId message, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state || !Displayed().Contains(state))
        {
            return;
        }

        await SetExpandedAsync(message, expanded: true, cancellationToken);
        ScrollToCardRequested?.Invoke(this, new ReadingCardEventArgs(message));
    }
}
