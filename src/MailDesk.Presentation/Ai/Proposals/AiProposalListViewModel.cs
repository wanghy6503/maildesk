using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>提案清單需要的服務。</summary>
/// <param name="Store">提案的保存；列出提案並訂閱狀態的改變。</param>
/// <param name="Card">卡片的服務（執行者、帳號的資料夾與標籤、時間）。</param>
/// <param name="Identities">寄件身分（新草稿的身分選項）。</param>
/// <param name="Ui">介面執行緒的同步內容；提案的改變轉到這裡。</param>
public sealed record AiProposalListServices(IAiProposalStore Store, AiProposalCardServices Card, IIdentityDirectory Identities, SynchronizationContext Ui);

/// <summary>
/// 提案清單視窗（命令 <c>ai.proposals.open</c>）：一個清單，先列待確認的提案（由舊到新），再列最近處理過的提案（由新到舊），
/// 每一列標示狀態；選取一個以卡片確認或拒絕。任何提案的狀態改變時重新讀取；同一個提案沿用同一張卡片，
/// 所以採用之後選取仍在它上面、顯示已採用。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class AiProposalListViewModel : ObservableObject, IDisposable
{
    /// <summary>「最近處理過」最多列出的提案數。</summary>
    public const int RecentLimit = 50;

    private readonly AiProposalListServices _services;
    private readonly StringTable _text = AiProposalStrings.Table;
    private readonly Dictionary<AiProposalId, AiProposalCardViewModel> _cards = [];
    private AiProposalCardViewModel? _selected;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _disposed;
    private string? _message;

    public AiProposalListViewModel(AiProposalListServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _services.Store.Changed += OnChanged;
    }

    public string Title => _text["List.Title"];

    /// <summary>清單上方的說明：確認之前不會有任何變更。</summary>
    public string Intro => _text["List.Intro"];

    /// <summary>清單的標題：待確認的數目。</summary>
    public string PendingHeading => AiProposalStrings.Format("List.Pending", PendingCount);

    /// <summary>沒有待確認的提案時的說明；有時是空字串。</summary>
    public string EmptyText => PendingCount == 0 ? AiProposalStrings.Get("List.Empty") : string.Empty;

    public string NoSelectionText => _text["List.NoSelection"];

    public string ListName => _text["List.Name"];

    /// <summary>先是待確認與處理中的提案（由舊到新），再是最近處理過的提案（由新到舊，最多 <see cref="RecentLimit"/> 個）。</summary>
    public ObservableCollection<AiProposalCardViewModel> Items { get; } = [];

    /// <summary>待確認與處理中的提案數（<see cref="Items"/> 前面的部分）。</summary>
    public int PendingCount { get; private set; }

    public AiProposalCardViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>讀取失敗的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>最近一次重新讀取的工作；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>讀取提案並選取 <paramref name="select"/>（沒有指定或找不到時選取第一個待確認的提案）。</summary>
    public async Task LoadAsync(AiProposalId? select = null)
    {
        await Refresh().ConfigureAwait(true);
        Select(select);
    }

    /// <summary>已開啟的清單切到要求的提案。</summary>
    public Task ShowAsync(AiProposalId? select) => LoadAsync(select);

    public void Dispose()
    {
        _disposed = true;
        _services.Store.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, AiProposalsChangedEventArgs e) => _services.Ui.Post(_ => Refresh(), null);

    private Task Refresh()
    {
        if (_refreshing)
        {
            _refreshAgain = true;
            return CurrentRefresh;
        }

        return CurrentRefresh = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                IReadOnlyList<SendingIdentity> identities = await _services.Identities.ListAsync(CancellationToken.None).ConfigureAwait(true);
                IReadOnlyList<AiProposal> open = await _services.Store.ListOpenAsync(CancellationToken.None).ConfigureAwait(true);
                IReadOnlyList<AiProposal> recent = await _services.Store.ListRecentAsync(RecentLimit, CancellationToken.None).ConfigureAwait(true);
                if (_disposed)
                {
                    return;
                }

                Sync(Items, [.. open, .. recent], identities);
                PendingCount = open.Count;
                foreach (AiProposalId gone in _cards.Keys.Where(id => !open.Any(p => p.Id == id) && !recent.Any(p => p.Id == id)).ToList())
                {
                    _cards.Remove(gone);
                }

                if (_selected is not null && !_cards.ContainsKey(_selected.Id))
                {
                    Selected = Items.FirstOrDefault(card => card.IsOpen);
                }

                Message = null;
                OnPropertyChanged(nameof(PendingCount));
                OnPropertyChanged(nameof(PendingHeading));
                OnPropertyChanged(nameof(EmptyText));
            }
            while (_refreshAgain && !_disposed);
        }
#pragma warning disable CA1031 // 讀取失敗不得成為未觀察的例外；就地說明，下一次改變時再讀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.Card.ReportFailure(exception);
            Message = AiProposalStrings.Get("List.LoadFailed");
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>讓集合依序等於 <paramref name="proposals"/>：已有卡片的提案更新狀態並沿用卡片。</summary>
    private void Sync(ObservableCollection<AiProposalCardViewModel> target, IReadOnlyList<AiProposal> proposals, IReadOnlyList<SendingIdentity> identities)
    {
        var cards = new List<AiProposalCardViewModel>(proposals.Count);
        foreach (AiProposal proposal in proposals)
        {
            if (_cards.TryGetValue(proposal.Id, out AiProposalCardViewModel? card))
            {
                card.Update(proposal);
            }
            else
            {
                card = new AiProposalCardViewModel(proposal, identities, _services.Card);
                _cards[proposal.Id] = card;
            }

            cards.Add(card);
        }

        for (int index = 0; index < cards.Count; index++)
        {
            int existing = target.IndexOf(cards[index]);
            if (existing == index)
            {
                continue;
            }

            if (existing >= 0)
            {
                target.Move(existing, index);
            }
            else
            {
                target.Insert(index, cards[index]);
            }
        }

        while (target.Count > cards.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private void Select(AiProposalId? select)
    {
        if (select is { } id && _cards.TryGetValue(id, out AiProposalCardViewModel? card))
        {
            Selected = card;
            return;
        }

        Selected ??= Items.FirstOrDefault(card => card.IsOpen);
    }
}
