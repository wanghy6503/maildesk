using MailKit;
using MimeKit;

namespace MailDesk.ProtocolTesting.Messages;

/// <summary>一封測試郵件與附加到伺服器時要帶的旗標與 INTERNALDATE。</summary>
public sealed class TestMessage(MimeMessage message, MessageFlags flags, DateTimeOffset internalDate)
{
    public MimeMessage Message { get; } = message;

    public MessageFlags Flags { get; } = flags;

    public DateTimeOffset InternalDate { get; } = internalDate;

    /// <summary>Message-ID，不含角括號。</summary>
    public string? MessageId => Message.MessageId;

    public AppendRequest ToAppendRequest() => new(Message, Flags, InternalDate);
}
