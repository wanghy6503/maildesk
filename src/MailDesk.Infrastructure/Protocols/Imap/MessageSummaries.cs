namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>IMAP 的系統旗標。關鍵字（例如 <c>$Forwarded</c>）另外列出。</summary>
[Flags]
public enum ImapFlagSet
{
    None = 0,
    Seen = 1,
    Answered = 2,
    Flagged = 4,
    Deleted = 8,
    Draft = 16,
}

/// <summary>旗標摘要：UID、旗標，伺服器有 CONDSTORE 時加 MODSEQ，使用標籤的帳號加標籤。</summary>
public sealed record FlagSummary
{
    public required uint Uid { get; init; }

    /// <summary>系統旗標；伺服器沒有回傳 FLAGS 時為 <see langword="null"/>，不能當成「沒有旗標」。</summary>
    public ImapFlagSet? Flags { get; init; }

    /// <summary>關鍵字，依伺服器的順序。</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>MODSEQ；沒有要求或伺服器沒有回傳時為 <see langword="null"/>。</summary>
    public ulong? ModSeq { get; init; }

    /// <summary>X-GM-LABELS；只有使用標籤的帳號有。</summary>
    public IReadOnlyList<GmailLabel>? Labels { get; init; }
}

/// <summary>
/// 完整摘要：新郵件寫入所需的全部項目。文字都是解碼後的 Unicode；伺服器沒有回傳的項目為 <see langword="null"/>。
/// </summary>
public sealed record FullMessageSummary
{
    public required uint Uid { get; init; }

    /// <summary>系統旗標；伺服器沒有回傳 FLAGS 時為 <see langword="null"/>。</summary>
    public ImapFlagSet? Flags { get; init; }

    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>MODSEQ；伺服器有 CONDSTORE 時要求。</summary>
    public ulong? ModSeq { get; init; }

    /// <summary>伺服器上的接收時間（INTERNALDATE）。</summary>
    public DateTimeOffset? InternalDate { get; init; }

    /// <summary>郵件的大小（RFC822.SIZE）。</summary>
    public long? Size { get; init; }

    public ImapEnvelope? Envelope { get; init; }

    /// <summary>MIME 結構（BODYSTRUCTURE），完整保留伺服器回傳的內容。</summary>
    public BodyStructurePart? Body { get; init; }

    /// <summary>References 標頭中的 Message-ID（不含角括號），依標頭中的順序；沒有這個標頭時是空的。</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>List-Unsubscribe 標頭展開折行後的原始值；沒有時為 <see langword="null"/>。</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>List-Unsubscribe-Post 標頭展開折行後的原始值；沒有時為 <see langword="null"/>。</summary>
    public string? ListUnsubscribePost { get; init; }

    /// <summary>伺服器產生的預覽文字；只在伺服器宣告 PREVIEW 時要求。</summary>
    public string? PreviewText { get; init; }

    /// <summary>X-GM-MSGID；只有使用標籤的帳號有。</summary>
    public ulong? GmailMessageId { get; init; }

    /// <summary>X-GM-THRID；只有使用標籤的帳號有。</summary>
    public ulong? GmailThreadId { get; init; }

    /// <summary>X-GM-LABELS；只有使用標籤的帳號有。</summary>
    public IReadOnlyList<GmailLabel>? Labels { get; init; }
}

/// <summary>ENVELOPE 中的一個位址。群組語法的成員逐一列出並標示所屬的群組；沒有成員的群組不出現。</summary>
/// <param name="Name">顯示名稱（已解碼）；沒有時為 <see langword="null"/>。</param>
/// <param name="Address">位址。</param>
/// <param name="Group">所屬群組的名稱；不在群組中時為 <see langword="null"/>。</param>
public sealed record EnvelopeAddress(string? Name, string Address, string? Group = null);

/// <summary>伺服器解析的標頭摘要（ENVELOPE）。</summary>
public sealed record ImapEnvelope
{
    public DateTimeOffset? Date { get; init; }

    public string? Subject { get; init; }

    public IReadOnlyList<EnvelopeAddress> From { get; init; } = [];

    public IReadOnlyList<EnvelopeAddress> Sender { get; init; } = [];

    public IReadOnlyList<EnvelopeAddress> ReplyTo { get; init; } = [];

    public IReadOnlyList<EnvelopeAddress> To { get; init; } = [];

    public IReadOnlyList<EnvelopeAddress> Cc { get; init; } = [];

    public IReadOnlyList<EnvelopeAddress> Bcc { get; init; } = [];

    /// <summary>In-Reply-To 的 Message-ID（不含角括號）。</summary>
    public string? InReplyTo { get; init; }

    /// <summary>Message-ID（不含角括號）。</summary>
    public string? MessageId { get; init; }
}

/// <summary>MIME 標頭的一個參數，例如 <c>charset=utf-8</c>。</summary>
public sealed record HeaderParameter(string Name, string Value);

/// <summary>Content-Disposition：種類（例如 <c>attachment</c>）與參數。</summary>
public sealed record BodyDisposition(string Type, IReadOnlyList<HeaderParameter> Parameters);

/// <summary>
/// BODYSTRUCTURE 中的一個部分。<see cref="PartSpecifier"/> 是下載時指定的部分編號；
/// 多部分（multipart）有 <see cref="Children"/>，<c>message/rfc822</c> 有 <see cref="MessageEnvelope"/> 與 <see cref="MessageBody"/>。
/// 媒體類型保留伺服器的大小寫，比較時不分大小寫。
/// </summary>
public sealed record BodyStructurePart
{
    /// <summary>部分編號，例如 <c>1</c>、<c>1.2</c>：不是多部分的郵件，本文是 <c>1</c>；最上層的多部分是空字串（沒有自己的內容可下載）。</summary>
    public required string PartSpecifier { get; init; }

    /// <summary>媒體類型，例如 <c>text</c>、<c>multipart</c>。</summary>
    public required string MediaType { get; init; }

    /// <summary>媒體子類型，例如 <c>plain</c>、<c>alternative</c>。</summary>
    public required string MediaSubtype { get; init; }

    /// <summary>Content-Type 的參數，依伺服器的順序。</summary>
    public IReadOnlyList<HeaderParameter> Parameters { get; init; } = [];

    public string? ContentId { get; init; }

    public string? ContentDescription { get; init; }

    public string? ContentTransferEncoding { get; init; }

    public string? ContentMd5 { get; init; }

    public BodyDisposition? Disposition { get; init; }

    public IReadOnlyList<string> ContentLanguage { get; init; } = [];

    public string? ContentLocation { get; init; }

    /// <summary>傳輸編碼後的大小（位元組）；多部分沒有。</summary>
    public long? Octets { get; init; }

    /// <summary>行數；只有文字與 <c>message/rfc822</c> 有。</summary>
    public long? Lines { get; init; }

    /// <summary>檔名：Content-Disposition 的 filename，沒有時取 Content-Type 的 name。</summary>
    public string? FileName { get; init; }

    /// <summary>多部分的子部分，依順序；其他部分是空的。</summary>
    public IReadOnlyList<BodyStructurePart> Children { get; init; } = [];

    /// <summary><c>message/rfc822</c> 內嵌郵件的 ENVELOPE。</summary>
    public ImapEnvelope? MessageEnvelope { get; init; }

    /// <summary><c>message/rfc822</c> 內嵌郵件的結構。</summary>
    public BodyStructurePart? MessageBody { get; init; }

    public bool IsMultipart => string.Equals(MediaType, "multipart", StringComparison.OrdinalIgnoreCase);

    /// <summary>Content-Type 的 charset 參數；沒有時為 <see langword="null"/>。</summary>
    public string? Charset => Parameters.FirstOrDefault(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase))?.Value;
}
