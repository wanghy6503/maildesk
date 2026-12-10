using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Preview;

namespace MailDesk.Presentation.Reading;

/// <summary>附件卡片的「預覽」。</summary>
public sealed partial class ReadingViewModel
{
    /// <summary>
    /// 開啟附件預覽視窗；由承載閱讀區的介面設定。沒有設定時「預覽」不做任何事。
    /// </summary>
    public IAttachmentPreviews? AttachmentPreviews { get; set; }

    /// <summary>
    /// 以預覽視窗顯示一封郵件的附件，從 <paramref name="section"/> 開始；同一封郵件的附件（附件列上的順序）之間可以切換。
    /// 內容以附件下載服務取得（尚未下載時先下載，郵件檔的部分取自檔案），以預設程式開啟時沿用這裡的「開啟」。
    /// </summary>
    private void Preview(ReadingMessageState state, string section)
    {
        if (AttachmentPreviews is not { } previews || _content is not { } content)
        {
            return;
        }

        List<AttachmentPreviewItem> items = [.. Sections(state).Select(part => PreviewItem(state, part))];
        int index = items.FindIndex(item => item.Section == section);
        if (index < 0)
        {
            return;
        }

        MessageId message = state.Id;
        previews.Show(new AttachmentPreviewRequest(
            message,
            items,
            index,
            (part, stream, progress, token) => content.DownloadPartAsync(message, part, stream, progress, token),
            part => AttachmentActionAsync(message, part, ReadingAttachmentAction.Open, CancellationToken.None),
            state.Message.HasJunkPlacement));
    }

    private AttachmentPreviewItem PreviewItem(ReadingMessageState state, string section)
    {
        AttachmentInfo? attachment = state.Message.Attachments.FirstOrDefault(item => item.Section == section);
        Core.Reading.InlinePartInfo? inline = state.InlineParts.FirstOrDefault(part => part.Section == section);
        return new AttachmentPreviewItem(
            section,
            FileNameFor(state, section),
            attachment?.ContentType ?? inline?.ContentType ?? string.Empty,
            attachment?.Size ?? inline?.Size ?? 0)
        {
            Charset = attachment?.Charset,
        };
    }
}
