using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀區中討論串的一封郵件。</summary>
public sealed class MessageViewModel : ObservableObject
{
    private bool _isExpanded;
    private MessageBody? _body;

    internal MessageViewModel(ThreadMessage message, DateTimeOffset now, TimeZoneInfo zone, bool isExpanded)
    {
        Message = message;
        _isExpanded = isExpanded;
        TimeText = ThreadRowText.Time(message.Date, now, zone);
        FullTimeText = ThreadRowText.FullTime(message.Date, zone);
        IEnumerable<string> recipients = message.To.Concat(message.Cc).Select(Name);
        Recipients = ReadingStrings.Table.Format(
            "MessageRecipients",
            string.Join(ReadingStrings.Table["RecipientSeparator"], recipients));
    }

    public ThreadMessage Message { get; }

    public MessageId Id => Message.Id;

    /// <summary>寄件者的顯示名稱；名稱缺漏時使用地址。</summary>
    public string Sender => Name(Message.From);

    public string SenderAddress => Message.From.Address;

    public string Recipients { get; }

    public string TimeText { get; }

    public string FullTimeText { get; }

    public bool IsUnread => Message.IsUnread;

    public bool IsDraft => Message.IsDraft;

    public IReadOnlyList<AttachmentInfo> Attachments => Message.Attachments;

    public bool IsBodyAvailable => Message.Body == BodyAvailability.Available;

    /// <summary>內文尚未下載時顯示的說明；內文可用時為 <see langword="null"/>。</summary>
    public string? BodyUnavailableText => IsBodyAvailable ? null : ReadingStrings.Table["BodyNotDownloaded"];

    /// <summary>是否展開顯示內文。</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        internal set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>已取得的內文；尚未取得或無法取得時為 <see langword="null"/>。</summary>
    public string? Body => _body?.Content;

    public MessageBodyFormat? BodyFormat => _body?.Format;

    internal bool HasBody => _body is not null;

    internal void SetBody(MessageBody body)
    {
        _body = body;
        OnPropertyChanged(nameof(Body));
        OnPropertyChanged(nameof(BodyFormat));
    }

    private static string Name(EmailAddress address) =>
        string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName;
}
