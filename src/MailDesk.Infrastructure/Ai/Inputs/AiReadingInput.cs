using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Ai.Inputs;

/// <summary>
/// 送出的一封郵件：代號、圍欄的標籤、標頭與內文。<see cref="Fenced"/> 是放進使用者訊息的完整圍欄，
/// <see cref="ContentHash"/> 是它的 SHA-256，作為任務來源的內容雜湊（內容或代號改變時一定改變）。
/// </summary>
public sealed record AiInputMessage
{
    /// <summary>代號（<c>m1</c>、<c>m2</c>…，依討論串中的時間順序）。</summary>
    public required string Code { get; init; }

    public required MessageId Message { get; init; }

    public required EmailAddress From { get; init; }

    /// <summary>郵件的時間，以使用者的時區表示。</summary>
    public required DateTimeOffset Date { get; init; }

    /// <summary>圍欄的標籤：<see cref="AiDataFence.Email"/> 或 <see cref="AiDataFence.Selection"/>。</summary>
    public required string Tag { get; init; }

    /// <summary>標頭的各行（寄件者、收件者、副本、日期、主旨、附件檔名）；翻譯只送內文時是空字串。</summary>
    public required string Header { get; init; }

    /// <summary>內文：新內容（單封的範圍另附標示的引文），或選取的文字。</summary>
    public required string Body { get; init; }

    /// <summary>圍欄中的內容：標頭、空一行、內文。</summary>
    public string Content => Header.Length == 0 ? Body : Body.Length == 0 ? Header : Header + "\n\n" + Body;

    /// <summary>完整的圍欄（內容已經過圍欄的清洗）。</summary>
    public string Fenced => AiDataFence.Wrap(Tag, Code, Content);

    /// <summary>圍欄的 SHA-256（小寫十六進位）。</summary>
    public string ContentHash => AiReadingInput.Hash(Fenced);

    /// <summary>以模型看到的資料（清洗後的內容）建立後處理使用的來源。</summary>
    public AiReadingSource ToSource() => new(Code, Message, From, Date, AiDataFence.Sanitize(Content));
}

/// <summary>讀取範圍的結果：送出的郵件、沒有內文而沒有送出的郵件，以及建構時討論串中的郵件。</summary>
/// <param name="Scope">範圍。</param>
/// <param name="Account">討論串所屬的帳號。</param>
/// <param name="Messages">送出的郵件，依時間順序；至少一封。</param>
/// <param name="MissingBodies">等待下載之後仍然沒有內文的郵件。</param>
/// <param name="ThreadMessages">建構時討論串中的郵件（不含草稿），用來偵測之後的新郵件。</param>
public sealed record AiReadingInput(
    AiReadingScope Scope,
    AccountId Account,
    IReadOnlyList<AiInputMessage> Messages,
    IReadOnlyList<MessageId> MissingBodies,
    IReadOnlyList<MessageId> ThreadMessages)
{
    /// <summary>選取文字的雜湊；其他範圍為 <see langword="null"/>。</summary>
    public string? SelectionHash => Scope.SelectedText is { } text ? Hash(text.ReplaceLineEndings("\n")) : null;

    /// <summary>任務的來源綁定：郵件依序的識別碼與內容雜湊，選取文字另帶它的雜湊。</summary>
    public AiTaskSource TaskSource(IReadOnlyList<AiInputMessage> sent) =>
        SelectionHash is { } selection
            ? AiTaskSource.FromSelection(new AiSourceMessage(sent[0].Message, sent[0].ContentHash), selection)
            : AiTaskSource.FromMessages([.. sent.Select(m => new AiSourceMessage(m.Message, m.ContentHash))]);

    /// <summary>UTF-8 的 SHA-256，小寫十六進位。</summary>
    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
