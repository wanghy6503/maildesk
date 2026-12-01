using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀區要顯示的版面。</summary>
public enum ReadingState
{
    Empty,
    Thread,
    Batch,
}

/// <summary>
/// 閱讀區：內容是工作脈絡中選取的函式。沒有選取時是空狀態；只選取一個時是該討論串；
/// 選取兩個以上時是批次面板；顯示中的討論串被其他來源移出檢視時保留內容並標示。
/// </summary>
/// <remarks>所有成員都必須在介面執行緒上呼叫。</remarks>
public sealed class ReadingViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly ThreadListViewModel _list;
    private readonly IThreadReader _reader;
    private readonly TimeProvider _timeProvider;
    private CancellationTokenSource _loadCancellation = new();
    private ThreadId? _thread;
    private ReadingState _state;
    private string? _subject;
    private bool _hasSubject;
    private bool _isLoading;
    private bool _isRetained;
    private int _batchCount;
    private int _batchAccountCount;
    private bool _batchIsSelectAll;

    public ReadingViewModel(WorkspaceContext workspace, ThreadListViewModel list, IThreadReader reader, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _workspace = workspace;
        _list = list;
        _reader = reader;
        _timeProvider = timeProvider;
        _workspace.PropertyChanged += OnWorkspacePropertyChanged;
        _workspace.SelectionChanged += OnSelectionChanged;
        _list.PropertyChanged += OnListPropertyChanged;
        Refresh();
    }

    public ReadingState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public string EmptyTitle => ReadingStrings.Table[HasNoAccounts ? "NoAccountsTitle" : "EmptyTitle"];

    public string EmptyDescription => ReadingStrings.Table[HasNoAccounts ? "NoAccountsDescription" : "EmptyDescription"];

    /// <summary>討論串的主旨；沒有主旨時是「（沒有主旨）」。</summary>
    public string? Subject
    {
        get => _subject;
        private set => SetProperty(ref _subject, value);
    }

    public bool HasSubject
    {
        get => _hasSubject;
        private set => SetProperty(ref _hasSubject, value);
    }

    /// <summary>討論串的郵件，依時間由舊到新排列。</summary>
    public ObservableCollection<MessageViewModel> Messages { get; } = [];

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>顯示中的討論串已不在目前的檢視；內容保留到選取再次改變。</summary>
    public bool IsRetained
    {
        get => _isRetained;
        private set
        {
            if (SetProperty(ref _isRetained, value))
            {
                OnPropertyChanged(nameof(RetainedNotice));
            }
        }
    }

    public string? RetainedNotice => IsRetained ? ReadingStrings.Table["RetainedNotice"] : null;

    public int BatchCount
    {
        get => _batchCount;
        private set => SetProperty(ref _batchCount, value);
    }

    /// <summary>選取的討論串來自幾個帳號。</summary>
    public int BatchAccountCount
    {
        get => _batchAccountCount;
        private set => SetProperty(ref _batchAccountCount, value);
    }

    public string? BatchTitle => State == ReadingState.Batch ? ReadingStrings.Table.Format("BatchTitle", BatchCount) : null;

    public string? BatchAccountsText => State != ReadingState.Batch ? null
        : BatchAccountCount == 1 ? ReadingStrings.Table["BatchAccountsOne"]
        : ReadingStrings.Table.Format("BatchAccountsMany", BatchAccountCount);

    /// <summary>範圍說明：選取是由全選產生時，指出只包含已載入的項目與其數量；其他情況為 <see langword="null"/>。</summary>
    public string? BatchScopeText => State == ReadingState.Batch && _batchIsSelectAll
        ? ReadingStrings.Table.Format("BatchScopeLoaded", BatchCount)
        : null;

    /// <summary>最近一次的討論串載入；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;
    // 帳號讀取完成而且確定沒有任何帳號時，空狀態改為說明尚未新增帳號；讀取完成之前不先下結論
    private bool HasNoAccounts => _list.EmptyKind == ThreadListEmptyKind.NoAccounts;

    /// <summary>展開或收合一封郵件；展開時取得尚未取得的內文。</summary>
    public async Task SetExpandedAsync(MessageViewModel message, bool expanded, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        message.IsExpanded = expanded;
        if (expanded)
        {
            await LoadBodyAsync(message, cancellationToken);
        }
    }

    public void Dispose()
    {
        _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        _workspace.SelectionChanged -= OnSelectionChanged;
        _list.PropertyChanged -= OnListPropertyChanged;
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceContext.ReadingTarget))
        {
            Refresh();
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (State == ReadingState.Batch)
        {
            UpdateBatch();
        }
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThreadListViewModel.EmptyKind))
        {
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyDescription));
        }
    }

    private void Refresh()
    {
        ReadingTarget target = _workspace.ReadingTarget;
        switch (target.Kind)
        {
            case ReadingTargetKind.Thread or ReadingTargetKind.Retained:
                ShowThread(target.Thread!.Value, retained: target.Kind == ReadingTargetKind.Retained);
                break;
            case ReadingTargetKind.Batch:
                ClearThread();
                State = ReadingState.Batch;
                UpdateBatch();
                break;
            default:
                ClearThread();
                State = ReadingState.Empty;
                break;
        }

        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(BatchAccountsText));
        OnPropertyChanged(nameof(BatchScopeText));
    }

    private void ShowThread(ThreadId thread, bool retained)
    {
        State = ReadingState.Thread;
        if (_thread != thread)
        {
            ClearThread();
            _thread = thread;
            IsLoading = true;
            CurrentLoad = LoadThreadAsync(thread, _loadCancellation.Token);
        }

        IsRetained = retained;
    }

    private void ClearThread()
    {
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        _loadCancellation = new CancellationTokenSource();
        _thread = null;
        Messages.Clear();
        Subject = null;
        HasSubject = false;
        IsLoading = false;
        IsRetained = false;
    }

    private async Task LoadThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        try
        {
            ThreadContent? content = await _reader.GetThreadAsync(thread, cancellationToken);
            if (_thread != thread || content is null)
            {
                return;
            }

            HasSubject = content.Subject.Length > 0;
            Subject = HasSubject ? content.Subject : ReadingStrings.Table["NoSubject"];

            // 預設展開未讀的郵件、最後一封郵件與最後一封草稿
            int last = content.Messages.Count - 1;
            int lastDraft = -1;
            for (int i = 0; i < content.Messages.Count; i++)
            {
                if (content.Messages[i].IsDraft)
                {
                    lastDraft = i;
                }
            }

            DateTimeOffset now = _timeProvider.GetUtcNow();
            for (int i = 0; i < content.Messages.Count; i++)
            {
                ThreadMessage message = content.Messages[i];
                bool expanded = message.IsUnread || i == last || i == lastDraft;
                Messages.Add(new MessageViewModel(message, now, _timeProvider.LocalTimeZone, expanded));
            }

            foreach (MessageViewModel message in Messages.Where(m => m.IsExpanded).ToList())
            {
                await LoadBodyAsync(message, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 選取已經改變，舊討論串的內容不再需要
        }
        finally
        {
            if (_thread == thread)
            {
                IsLoading = false;
            }
        }
    }

    private async Task LoadBodyAsync(MessageViewModel message, CancellationToken cancellationToken)
    {
        if (message.HasBody || !message.IsBodyAvailable)
        {
            return;
        }

        if (await _reader.GetBodyAsync(message.Id, cancellationToken) is { } body)
        {
            message.SetBody(body);
        }
    }

    private void UpdateBatch()
    {
        IReadOnlyList<ThreadId> selected = _workspace.SelectedThreads;
        BatchCount = selected.Count;
        BatchAccountCount = selected
            .Select(thread => _list.FindThread(thread)?.Account)
            .OfType<AccountId>()
            .Distinct()
            .Count();
        _batchIsSelectAll = _workspace.IsSelectAllSelection;
        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(BatchAccountsText));
        OnPropertyChanged(nameof(BatchScopeText));
    }
}
