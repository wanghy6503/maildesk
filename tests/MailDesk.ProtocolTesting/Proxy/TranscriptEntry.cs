namespace MailDesk.ProtocolTesting.Proxy;

public enum TranscriptDirection
{
    ClientToServer,
    ServerToClient,
}

public enum TranscriptEntryKind
{
    /// <summary>用戶端一個命令的第一行（IMAP 含 tag）。</summary>
    Command,

    /// <summary>其他的行：伺服器的回應、命令在 literal 之後的續行、IDLE 的 DONE、驗證過程的回應等。</summary>
    Line,

    /// <summary>literal 或 SMTP 郵件內容；<see cref="TranscriptEntry.Text"/> 只記錄長度。</summary>
    Literal,
}

/// <summary>
/// 逐字稿的一筆紀錄。逐字稿是受測用戶端的視角：用戶端送出的每一行（即使被代理攔下）
/// 與用戶端實際收到的每一行（經過改寫之後）。密碼與驗證資料一律遮蔽為 <c>***</c>。
/// </summary>
public sealed class TranscriptEntry
{
    internal TranscriptEntry(
        int connectionId,
        TranscriptDirection direction,
        TranscriptEntryKind kind,
        string text,
        string? tag = null,
        string? command = null,
        bool isMasked = false,
        byte[]? payload = null)
    {
        ConnectionId = connectionId;
        Direction = direction;
        Kind = kind;
        Text = text;
        Tag = tag;
        Command = command;
        IsMasked = isMasked;
        Payload = payload;
    }

    public int ConnectionId { get; }

    public TranscriptDirection Direction { get; }

    public TranscriptEntryKind Kind { get; }

    /// <summary>該行不含行尾的文字（已遮蔽）；literal 只記錄為 <c>&lt;literal N bytes&gt;</c>。</summary>
    public string Text { get; }

    /// <summary>IMAP 命令的 tag；其他紀錄為 <see langword="null"/>。</summary>
    public string? Tag { get; }

    /// <summary>命令文字（IMAP 不含 tag，已遮蔽）；只有 <see cref="TranscriptEntryKind.Command"/> 才有值。</summary>
    public string? Command { get; }

    public bool IsMasked { get; }

    /// <summary>literal 的原始內容，供匯出重播腳本使用；遮蔽的 literal 不保留內容。</summary>
    internal byte[]? Payload { get; }

    public override string ToString() =>
        $"[{ConnectionId}] {(Direction == TranscriptDirection.ClientToServer ? "C" : "S")}: {Text}";
}
