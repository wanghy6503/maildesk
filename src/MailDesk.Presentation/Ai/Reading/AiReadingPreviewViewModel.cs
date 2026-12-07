using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>
/// 「檢視將送出的內容」：端點（主機與路徑）、模型、估計的大小，以及每一段實際的完整文字（固定指令與圍欄後的資料）。
/// 它就是將要執行的請求（<see cref="Request"/>）：使用者看完按下執行時，送出的正是這一份。
/// </summary>
public sealed class AiReadingPreviewViewModel
{
    internal AiReadingPreviewViewModel(AiReadingRequest request)
    {
        Request = request;
        AiRequestPreview preview = request.Preview;
        AiEndpointDescription endpoint = preview.Endpoint;
        EndpointText = AiReadingStrings.Format("Preview.Endpoint", endpoint.Origin + endpoint.Path, AiText.Location(endpoint.IsLocal));
        ModelText = AiReadingStrings.Format("Preview.Model", endpoint.ModelDisplayName, endpoint.ModelId);
        SizeText = AiReadingStrings.Format("Preview.Size", AiText.Tokens(preview.EstimatedInputTokens), preview.Segments.Count);
        CombineText = preview.HasCombineStep ? AiReadingStrings.Get("Preview.Combine") : null;
        var text = new StringBuilder();
        foreach (AiPreviewSegment segment in preview.Segments)
        {
            if (preview.Segments.Count > 1)
            {
                text.Append("=== ").Append(AiReadingStrings.Format("Preview.Segment", segment.Id)).Append(" ===\n");
            }

            text.Append(segment.Text).Append('\n');
        }

        Text = text.ToString().TrimEnd();
    }

    /// <summary>將要執行的請求；與畫面上的內容是同一個物件。</summary>
    public AiReadingRequest Request { get; }

    public string Title { get; } = AiReadingStrings.Get("Preview.Title");

    /// <summary>「端點：主機與路徑（本機或遠端）」。</summary>
    public string EndpointText { get; }

    /// <summary>「模型：顯示名稱（模型識別碼）」。</summary>
    public string ModelText { get; }

    /// <summary>估計的輸入 token 與段數。</summary>
    public string SizeText { get; }

    /// <summary>有彙整的請求時的說明；沒有時為 <see langword="null"/>。</summary>
    public string? CombineText { get; }

    /// <summary>每一段的完整文字，依送出的順序。</summary>
    public string Text { get; }

    public string CloseText { get; } = AiReadingStrings.Get("Preview.Close");
}
