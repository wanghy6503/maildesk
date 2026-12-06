using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Search;

/// <summary>
/// 搜尋結果開啟的討論串在閱讀區標示搜尋的文字詞項：閱讀區顯示單一討論串而目前是搜尋結果時，
/// 以信內尋找的標示機制標示；離開搜尋結果時移除標示。使用者開啟尋找列時以尋找列的文字為準（由尋找本身處理）。
/// </summary>
/// <remarks>只能在介面執行緒上建立與使用。</remarks>
public sealed class SearchHighlighter : IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly ReadingViewModel _reading;
    private ThreadId? _highlighted;

    /// <param name="workspace">工作脈絡：目前的檢視與閱讀區的內容。</param>
    /// <param name="reading">閱讀區；它的 <see cref="ReadingViewModel.FindInThread"/> 由閱讀頁接上，還沒接上時不標示。</param>
    public SearchHighlighter(WorkspaceContext workspace, ReadingViewModel reading)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(reading);
        _workspace = workspace;
        _reading = reading;
        _workspace.SelectionChanged += OnChanged;
        _workspace.ViewChanged += OnChanged;
    }

    /// <summary>依目前的檢視與閱讀區的內容標示或移除標示；閱讀頁接上尋找之後也可以直接呼叫。</summary>
    public void Update()
    {
        if (_reading.FindInThread is not { } find)
        {
            return;
        }

        MailboxView view = _workspace.CurrentView;
        IReadOnlyList<string> terms = view.IsSearch ? SearchBarViewModel.TermsToHighlight(SearchQueryParser.Parse(view.SearchText).Query) : [];
        if (_workspace.ReadingTarget is { Kind: ReadingTargetKind.Thread, Thread: { } thread } && terms.Count > 0)
        {
            find.HighlightTerms(thread, terms);
            _highlighted = thread;
        }
        else if (_highlighted is { } previous)
        {
            find.HighlightTerms(previous, []);
            _highlighted = null;
        }
    }

    public void Dispose()
    {
        _workspace.SelectionChanged -= OnChanged;
        _workspace.ViewChanged -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Update();
}
