using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.SampleData;

/// <summary>範例郵件的一個 MIME 部分；內容在記憶體中，不經過內容檔案區。</summary>
/// <param name="Section">部分編號。</param>
/// <param name="ContentType">宣告的型別。</param>
/// <param name="ContentId">內嵌部分的 Content-ID（含角括號）；其他部分為 <see langword="null"/>。</param>
/// <param name="Content">解除傳輸編碼後的位元組；尚未下載的部分是空的。</param>
internal sealed record SamplePart(string Section, string ContentType, string? ContentId, ReadOnlyMemory<byte> Content)
{
    /// <summary>內容已在本機。</summary>
    public bool IsDownloaded => Content.Length > 0;
}

/// <summary>範例郵件的內容：內文部分、內嵌部分與附件部分。</summary>
/// <param name="State">讀取的結果；只有標頭的郵件是 <see cref="BodyReadState.NotDownloaded"/>。</param>
/// <param name="Bodies">內文部分，依結構順序。</param>
/// <param name="Inline">內嵌部分。</param>
/// <param name="Attachments">附件部分。</param>
internal sealed record SampleMessageContent(
    BodyReadState State,
    IReadOnlyList<SamplePart> Bodies,
    IReadOnlyList<SamplePart> Inline,
    IReadOnlyList<SamplePart> Attachments)
{
    /// <summary>依部分編號找出一個部分；沒有這個部分時為 <see langword="null"/>。</summary>
    public SamplePart? Find(string section) =>
        Bodies.Concat(Inline).Concat(Attachments).FirstOrDefault(part => part.Section == section);
}
