using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Agent;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>回答的一段：純文字或一個引用。</summary>
public abstract class AskMailboxSegment
{
    private protected AskMailboxSegment()
    {
    }
}

/// <summary>回答中的一段純文字（模型的輸出，不可信，只當文字顯示，不解讀任何標記）。</summary>
public sealed class AskMailboxTextSegment(string text) : AskMailboxSegment
{
    public string Text { get; } = text;
}

/// <summary>回答中的一個引用：有效的可以開啟討論串，無效的顯示警示且不能開啟。</summary>
public sealed class AskMailboxCitationSegment : AskMailboxSegment
{
    internal AskMailboxCitationSegment(AskMailboxCitation citation, Func<AskMailboxCitation, Task> open)
    {
        Citation = citation;
        OpenCommand = new AsyncRelayCommand(() => open(citation), () => citation.IsValid);
    }

    public AskMailboxCitation Citation { get; }

    public bool IsValid => Citation.IsValid;

    /// <summary>顯示的文字：有效的引用是識別碼本身，無效的另加「無效的引用」。</summary>
    public string Text => IsValid ? Citation.Text : AskMailboxStrings.Format("Citation.Invalid", Citation.Text);

    /// <summary>輔助技術朗讀的名稱。</summary>
    public string AutomationName => IsValid ? AskMailboxStrings.Format("Citation.Open", Citation.Text) : Text;

    /// <summary>開啟引用的討論串；無效的引用不能執行。</summary>
    public IAsyncRelayCommand OpenCommand { get; }
}

/// <summary>工具呼叫軌跡的一列（不含郵件內容）。</summary>
/// <param name="Text">摘要，例如「搜尋：12 個討論串」。</param>
public sealed record AskMailboxStepViewModel(string Text);

/// <summary>對話中的一個問題與它的回答：狀態、串流中的文字、工具呼叫軌跡、引用與就地確認的提案卡片。只能在介面執行緒上使用。</summary>
public sealed partial class AskMailboxTurnViewModel : ObservableObject
{
    private readonly AskMailboxLimits _limits;
    private readonly StringTable _text = AskMailboxStrings.Table;
    private readonly StringBuilder _answer = new();
    private AiTaskState _state = AiTaskState.Queued;
    private int _round;
    private AskMailboxAnswer? _result;
    private IReadOnlyList<AskMailboxSegment> _segments = [];
    private bool _isTraceExpanded;

    internal AskMailboxTurnViewModel(string question, AskMailboxLimits limits)
    {
        Question = question;
        _limits = limits;
        CitationCommand = new AsyncRelayCommand<object?>(parameter => parameter is AskMailboxCitationSegment { IsValid: true } segment ? segment.OpenCommand.ExecuteAsync(null) : Task.CompletedTask);
    }

    /// <summary>
    /// 回答中引用的寫法：工具使用的討論串與郵件識別碼（<c>t:</c>、<c>m:</c>）；群組 <c>token</c> 是一個引用。與判斷引用是否有效的規則相同：
    /// 前面緊接英文字母、數字、底線、冒號或斜線的不算。
    /// </summary>
    public static Regex CitationPattern => Identifier();

    /// <summary>以受限 Markdown 呈現回答時，引用標籤按下的命令；參數是 <see cref="ResolveCitation"/> 傳回的引用。</summary>
    public IAsyncRelayCommand<object?> CitationCommand { get; }

    /// <summary>
    /// 結束之後，回答中一個引用的寫法對應的引用（有效與否）；串流中或不是這次回答的引用時為 <see langword="null"/>（以文字顯示）。
    /// </summary>
    public AskMailboxCitationSegment? ResolveCitation(string token) =>
        _segments.OfType<AskMailboxCitationSegment>().FirstOrDefault(segment => string.Equals(segment.Citation.Text, token, StringComparison.Ordinal));

    /// <summary>使用者的問題。</summary>
    public string Question { get; }

    public string YouLabel => _text["Turn.You"];

    public string AssistantLabel => _text["Turn.Assistant"];

    /// <summary>回答的文字（串流中隨增量更新；結束時是最後的結果）。</summary>
    public string Answer => _answer.ToString();

    public bool HasAnswer => _answer.Length > 0;

    /// <summary>狀態：排隊中、執行中、完成、未完整、失敗或已取消。</summary>
    public AiTaskState State => _state;

    public bool IsFinished => AiTaskStates.IsFinished(_state);

    public bool IsRunning => !IsFinished;

    /// <summary>狀態的文字，含第幾輪與未完整、失敗的原因。</summary>
    public string StatusText => AskMailboxText.State(_state, _round, _result, _limits);

    /// <summary>結束時的結果；進行中為 <see langword="null"/>。</summary>
    public AskMailboxAnswer? Result => _result;

    /// <summary>
    /// 結束之後的回答，切成純文字與引用；串流中是空的。介面以受限 Markdown 呈現 <see cref="Answer"/>，引用以 <see cref="ResolveCitation"/> 對應到這裡的段落。
    /// </summary>
    public IReadOnlyList<AskMailboxSegment> Segments => _segments;

    /// <summary>回答中有無效的引用；介面說明它們為什麼不能開啟。</summary>
    public bool HasInvalidCitations => _segments.OfType<AskMailboxCitationSegment>().Any(segment => !segment.IsValid);

    public string InvalidCitationHelp => _text["Citation.InvalidHelp"];

    /// <summary>工具呼叫的軌跡，依執行的順序。</summary>
    public ObservableCollection<AskMailboxStepViewModel> Steps { get; } = [];

    public bool HasSteps => Steps.Count > 0;

    public string TraceHeading => AskMailboxStrings.Format("Trace.Heading", Steps.Count);

    /// <summary>軌跡預設摺疊。</summary>
    public bool IsTraceExpanded
    {
        get => _isTraceExpanded;
        set => SetProperty(ref _isTraceExpanded, value);
    }

    /// <summary>這個問題建立的提案，以提案卡片就地確認。</summary>
    public ObservableCollection<AiProposalCardViewModel> Proposals { get; } = [];

    public bool HasProposals => Proposals.Count > 0;

    public string ProposalsHeading => _text["Proposals.Heading"];

    /// <summary>輔助技術朗讀的名稱：問題與狀態。</summary>
    public string AutomationName => AskMailboxStrings.Format("Turn.AutomationName", Question, StatusText);

    internal void Apply(AskMailboxProgress progress)
    {
        if (IsFinished)
        {
            return;
        }

        switch (progress)
        {
            case AskMailboxRoundStarted round:
                _round = round.Round;
                SetState(AiTaskState.Running);
                break;
            case AskMailboxTextAdded added:
                _answer.Append(added.Text);
                OnPropertyChanged(nameof(Answer));
                OnPropertyChanged(nameof(HasAnswer));
                break;
            case AskMailboxToolFinished finished:
                Steps.Add(new AskMailboxStepViewModel(AskMailboxText.Step(finished.Step)));
                OnPropertyChanged(nameof(HasSteps));
                OnPropertyChanged(nameof(TraceHeading));
                break;
        }
    }

    internal void Finish(AskMailboxAnswer answer, Func<AskMailboxCitation, Task> open)
    {
        _result = answer;
        _answer.Clear().Append(answer.Text);
        _round = answer.Rounds;
        if (Steps.Count != answer.Steps.Count)
        {
            Steps.Clear();
            foreach (AskMailboxToolStep step in answer.Steps)
            {
                Steps.Add(new AskMailboxStepViewModel(AskMailboxText.Step(step)));
            }
        }

        _segments = Split(answer.Text, answer.Citations, open);
        SetState(answer.State);
        OnPropertyChanged(nameof(Answer));
        OnPropertyChanged(nameof(HasAnswer));
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(Segments));
        OnPropertyChanged(nameof(HasInvalidCitations));
        OnPropertyChanged(nameof(HasSteps));
        OnPropertyChanged(nameof(TraceHeading));
    }

    internal void AddProposal(AiProposalCardViewModel card)
    {
        Proposals.Add(card);
        OnPropertyChanged(nameof(HasProposals));
    }

    private void SetState(AiTaskState state)
    {
        _state = state;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AutomationName));
    }

    private static List<AskMailboxSegment> Split(string text, IReadOnlyList<AskMailboxCitation> citations, Func<AskMailboxCitation, Task> open)
    {
        List<AskMailboxSegment> segments = [];
        int position = 0;
        foreach (AskMailboxCitation citation in citations.OrderBy(citation => citation.Start))
        {
            if (citation.Start < position || citation.Start + citation.Length > text.Length)
            {
                continue;
            }

            if (citation.Start > position)
            {
                segments.Add(new AskMailboxTextSegment(text[position..citation.Start]));
            }

            segments.Add(new AskMailboxCitationSegment(citation, open));
            position = citation.Start + citation.Length;
        }

        if (position < text.Length)
        {
            segments.Add(new AskMailboxTextSegment(text[position..]));
        }

        return segments;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_:/])(?<token>[tm]:[1-9][0-9]{0,18})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();
}
