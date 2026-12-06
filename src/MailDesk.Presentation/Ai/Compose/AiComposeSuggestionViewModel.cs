using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Reading;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Ai.Compose;

/// <summary>撰寫助手的動作。</summary>
public enum AiComposeMode
{
    /// <summary>依指示起草。</summary>
    Draft,

    /// <summary>改寫選取的文字（沒有選取時是整份內文）。</summary>
    Rewrite,

    /// <summary>主旨建議。</summary>
    Subject,
}

/// <summary>面板的狀態。</summary>
public enum AiComposePhase
{
    /// <summary>沒有進行中的工作。</summary>
    Idle,

    /// <summary>讀取選取與來源郵件、建構請求。</summary>
    Preparing,

    /// <summary>任務排隊或執行中。</summary>
    Running,

    /// <summary>有一則建議可以採用。</summary>
    Ready,
}

/// <summary>改寫方式的選項。</summary>
/// <param name="Style">方式。</param>
/// <param name="Text">顯示的名稱。</param>
public sealed record AiRewriteStyleOption(AiRewriteStyle Style, string Text);

/// <summary>翻譯目標語言的選項。</summary>
/// <param name="Language">語言。</param>
/// <param name="Text">顯示的名稱（語言自己的名稱）。</param>
public sealed record AiLanguageOption(AiOutputLanguage Language, string Text);

/// <summary>差異比較的一段，供畫面呈現：刪除以刪除線與［－］標示、加入以底線與［＋］標示，不只靠顏色分辨。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Text">文字。</param>
public sealed record AiDiffSegmentViewModel(TextDiffKind Kind, string Text)
{
    public bool IsDeleted => Kind == TextDiffKind.Deleted;

    public bool IsInserted => Kind == TextDiffKind.Inserted;

    /// <summary>標示的開頭（［－ 或 ［＋），相同的部分沒有。</summary>
    public string OpenMark => Kind switch
    {
        TextDiffKind.Deleted => AiComposeStrings.Get("Diff.Deleted.Open"),
        TextDiffKind.Inserted => AiComposeStrings.Get("Diff.Inserted.Open"),
        _ => string.Empty,
    };

    /// <summary>標示的結尾（］），相同的部分沒有。</summary>
    public string CloseMark => Kind == TextDiffKind.Unchanged ? string.Empty : AiComposeStrings.Get("Diff.Close");

    /// <summary>連同標示的文字（給螢幕閱讀器與複製）。</summary>
    public string MarkedText => OpenMark + Text + CloseMark;
}

/// <summary>
/// 一則建議與它綁定的對象：起草與改寫綁定請求當時編輯器讀出的範圍與文字，主旨建議綁定請求當時的主旨。
/// 採用時編輯器只在範圍內的文字沒有改動、而且仍與 <see cref="Original"/> 相同時取代；主旨只在主旨仍然是 <see cref="Original"/> 時取代。
/// </summary>
public sealed class AiComposeSuggestionViewModel
{
    internal AiComposeSuggestionViewModel(AiComposeRequest request, AiComposeSuggestion suggestion, ComposeEditorTextRange? range)
    {
        Request = request;
        Text = suggestion.Text;
        Range = range;
        Segments = [.. AiTextDiff.Compare(request.Original, suggestion.Text).Select(segment => new AiDiffSegmentViewModel(segment.Kind, segment.Text))];
        AccessibleText = string.Concat(Segments.Select(segment => segment.MarkedText));
        Summary = AiComposeStrings.Format("Diff.Summary", Segments.Count(segment => segment.IsDeleted), Segments.Count(segment => segment.IsInserted));
    }

    /// <summary>產生這則建議的請求。</summary>
    public AiComposeRequest Request { get; }

    /// <summary>動作。</summary>
    public AiComposeMode Mode => Request.Action switch
    {
        AiAction.Draft => AiComposeMode.Draft,
        AiAction.Rewrite => AiComposeMode.Rewrite,
        _ => AiComposeMode.Subject,
    };

    /// <summary>建議要取代的原文（請求當時的選取、內文或主旨）。</summary>
    public string Original => Request.Original;

    /// <summary>建議的文字。</summary>
    public string Text { get; }

    /// <summary>起草與改寫綁定的範圍；主旨建議為 <see langword="null"/>。</summary>
    public ComposeEditorTextRange? Range { get; }

    /// <summary>差異比較，依原文與建議的順序。</summary>
    public IReadOnlyList<AiDiffSegmentViewModel> Segments { get; }

    /// <summary>給螢幕閱讀器的差異：刪除與加入的文字以［－…］與［＋…］標示。</summary>
    public string AccessibleText { get; }

    /// <summary>刪除與加入的處數。</summary>
    public string Summary { get; }

    /// <summary>建議取代的是什麼：選取的文字、整份內文或主旨。</summary>
    public string ScopeText => Mode == AiComposeMode.Subject
        ? AiComposeStrings.Get("Suggestion.Subject")
        : AiComposeStrings.Get(Request.IsSelection ? "Suggestion.Selection" : "Suggestion.Body");

    /// <summary>沒有附上原始郵件的說明；有附上或不需要時為 <see langword="null"/>。</summary>
    public string? SourceNote => Request.SourceMessageOmitted ? AiComposeStrings.Get("Suggestion.SourceOmitted") : null;

    /// <summary>取代內文時格式會變成一般文字的提醒；主旨建議為 <see langword="null"/>。</summary>
    public string? FormattingNote => Mode == AiComposeMode.Subject ? null : AiComposeStrings.Get("Suggestion.Formatting");
}
