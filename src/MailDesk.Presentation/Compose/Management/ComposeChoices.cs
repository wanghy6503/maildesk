using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Signatures;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>撰寫檢視簽名選單的一個項目。</summary>
/// <param name="Signature">簽名；「不使用簽名」為 <see langword="null"/>。</param>
/// <param name="Text">顯示的文字（簽名的名稱，或已在地化的「不使用簽名」）。</param>
/// <param name="IsCurrent">草稿目前使用它（或沒有簽名）。</param>
public sealed record ComposeSignatureChoice(SignatureId? Signature, string Text, bool IsCurrent);

/// <summary>從目前的草稿取出、用來建立範本的內容。</summary>
/// <param name="Subject">範本的主旨（回覆與轉寄類的草稿是空字串）。</param>
/// <param name="Document">去掉簽名、引文與轉寄標頭的文件模型。</param>
/// <param name="Images">文件參照的內嵌圖片（內容已讀出，Content-ID 不變）。</param>
public sealed record ComposeTemplateCapture(string Subject, string Document, IReadOnlyList<ComposeImageInput> Images);
