using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 編輯器中的一個動作。可選的動作依帳號而定（使用資料夾的帳號是搬移到資料夾，使用標籤的帳號是加上標籤）；
/// 搬移與標籤要選擇目的地。規則中儲存的目的地已不存在時，以一個標示為不存在的選項顯示它，並說明要選擇其他目的地。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class RuleActionRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly IReadOnlyList<RuleActionKind> _supported;
    private RuleChoice<RuleActionKind> _kind;
    private RuleFolderOption? _destination;
    private int _position = 1;

    /// <param name="action">初始的內容。</param>
    /// <param name="account">規則所屬的帳號：可用的動作與目的地。</param>
    /// <param name="changed">內容改變之後呼叫。</param>
    internal RuleActionRowViewModel(RuleAction action, RuleAccountOption account, Action changed)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(account);
        _changed = changed;
        _supported = account.ActionKinds;

        // 儲存的動作是帳號不支援的種類時（帳號改用標籤之類）仍列出它，才能顯示並說明問題
        IEnumerable<RuleActionKind> kinds = _supported.Contains(action.Kind) ? _supported : _supported.Append(action.Kind);
        Kinds = [.. kinds.Select(kind => new RuleChoice<RuleActionKind>(kind, RuleText.Kind(kind)))];
        _kind = Kinds.First(choice => choice.Value == action.Kind);

        var destinations = new List<RuleFolderOption>(account.Destinations);
        if (action.Folder is { } folder)
        {
            _destination = destinations.Find(option => option.Id == folder);
            if (_destination is null)
            {
                _destination = new RuleFolderOption(folder, RuleStrings.Get("Destination.Missing"), Core.Mailbox.FolderRole.General, account.UsesLabels) { IsMissing = true };
                destinations.Insert(0, _destination);
            }
        }

        Destinations = destinations;
    }

    public IReadOnlyList<RuleChoice<RuleActionKind>> Kinds { get; }

    /// <summary>目的地的選項：帳號中可以作為目的地的資料夾或標籤（儲存的目的地已不存在時，第一個是標示為不存在的它）。</summary>
    public IReadOnlyList<RuleFolderOption> Destinations { get; }

    public RuleChoice<RuleActionKind> SelectedKind
    {
        get => _kind;
        set
        {
            if (value is not null && SetProperty(ref _kind, value))
            {
                OnPropertyChanged(nameof(NeedsDestination));
                Changed();
            }
        }
    }

    /// <summary>選擇的目的地；動作不需要目的地時忽略。</summary>
    public RuleFolderOption? SelectedDestination
    {
        get => _destination;
        set
        {
            if (SetProperty(ref _destination, value))
            {
                Changed();
            }
        }
    }

    /// <summary>動作是搬移到資料夾或加上標籤，要選擇目的地。</summary>
    public bool NeedsDestination => _kind.Value is RuleActionKind.MoveToFolder or RuleActionKind.AddLabel;

    /// <summary>這個動作目前的問題；沒有問題時為 <see langword="null"/>。</summary>
    public string? Error => Problem is { } problem ? RuleText.Problem(problem) : null;

    /// <summary>在編輯器中的位置，從 1 開始；決定輔助技術朗讀的名稱。</summary>
    public int Position
    {
        get => _position;
        internal set
        {
            if (SetProperty(ref _position, value))
            {
                OnPropertyChanged(nameof(Name));
                OnPropertyChanged(nameof(RemoveName));
                OnPropertyChanged(nameof(KindName));
                OnPropertyChanged(nameof(DestinationName));
            }
        }
    }

    /// <summary>「動作 N」。</summary>
    public string Name => RuleStrings.Format("RuleAction.Name", _position);

    /// <summary>移除按鈕的名稱：「移除動作 N」。</summary>
    public string RemoveName => RuleStrings.Format("RuleAction.Remove", _position);

    public string KindName => RuleStrings.Format("RuleAction.Kind", _position);

    public string DestinationName => RuleStrings.Format("RuleAction.Destination", _position);

    /// <summary>目前的內容；不需要目的地的動作不帶目的地。</summary>
    public RuleAction Action => new(_kind.Value, NeedsDestination ? _destination?.Id : null);

    /// <summary>這個動作在帳號中的問題：帳號不支援、沒有選擇目的地、目的地已不存在。</summary>
    internal RuleValidationError? Problem => !_supported.Contains(_kind.Value)
        ? RuleValidationError.ActionNotSupported
        : !NeedsDestination
            ? null
            : _destination is null
                ? RuleValidationError.DestinationRequired
                : _destination.IsMissing ? RuleValidationError.DestinationMissing : null;

    private void Changed()
    {
        OnPropertyChanged(nameof(Error));
        _changed();
    }
}
