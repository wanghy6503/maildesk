using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Calendar.Editing;

/// <summary>範圍的一個選項；選項以單選按鈕顯示。</summary>
public sealed class CalendarScopeOption : ObservableObject
{
    private bool _isSelected;

    internal CalendarScopeOption(CalendarEditScope scope)
    {
        Scope = scope;
        Label = CalendarEditingStrings.Get("Scope." + scope);
    }

    public CalendarEditScope Scope { get; }

    public string Label { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// 重複事件的範圍的詢問（儲存與刪除時）：在呼叫端的畫面中顯示為強制回應的區塊，選項是「只有這一次」、「這一次及之後」、「所有的發生」
/// 中可以用的那些，加上確認與取消。一次只詢問一個；Esc 等於取消。
/// </summary>
public sealed class CalendarScopePromptViewModel : ObservableObject
{
    private readonly StringTable _text = CalendarEditingStrings.Table;
    private TaskCompletionSource<CalendarEditScope?>? _pending;
    private IReadOnlyList<CalendarScopeOption> _options = [];
    private string _title = string.Empty;
    private string? _message;
    private string? _reason;
    private string _confirmText = string.Empty;
    private bool _isDestructive;

    public CalendarScopePromptViewModel()
    {
        ConfirmCommand = new RelayCommand(Confirm, () => IsOpen && _options.Count > 0);
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>詢問中。</summary>
    public bool IsOpen => _pending is not null;

    public string Title => _title;

    /// <summary>說明（例如「來賓會收到更新」）；沒有時為 <see langword="null"/>。</summary>
    public string? Message => _message;

    /// <summary>選項受限的原因；沒有時為 <see langword="null"/>。</summary>
    public string? Reason => _reason;

    public IReadOnlyList<CalendarScopeOption> Options => _options;

    /// <summary>確認按鈕的文字（「儲存」、「傳送」或「刪除」）。</summary>
    public string ConfirmText => _confirmText;

    /// <summary>確認是破壞性的動作（刪除）。</summary>
    public bool IsDestructive => _isDestructive;

    public string CancelText => _text["Action.Cancel"];

    /// <summary>選項清單的名稱。</summary>
    public string OptionsLabel => _text["Scope.Options"];

    public IRelayCommand ConfirmCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>
    /// 詢問範圍：選項依 <paramref name="choice"/>，預設選取第一個。使用者確認時傳回選取的範圍，取消時傳回 <see langword="null"/>。
    /// 已經在詢問時先取消前一個。
    /// </summary>
    public Task<CalendarEditScope?> AskAsync(string title, CalendarScopeChoice choice, string confirmText, string? message = null, bool isDestructive = false)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(confirmText);
        Cancel();
        _title = title;
        _message = message;
        _reason = choice.Reason;
        _confirmText = confirmText;
        _isDestructive = isDestructive;
        _options = [.. choice.Options.Select(scope => new CalendarScopeOption(scope))];
        if (_options.Count > 0)
        {
            _options[0].IsSelected = true;
        }

        var pending = new TaskCompletionSource<CalendarEditScope?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = pending;
        OnPropertyChanged(string.Empty);
        ConfirmCommand.NotifyCanExecuteChanged();
        return pending.Task;
    }

    /// <summary>以選取的範圍結束詢問。</summary>
    public void Confirm()
    {
        if (_options.FirstOrDefault(option => option.IsSelected) is { } selected)
        {
            Complete(selected.Scope);
        }
    }

    /// <summary>選取一個範圍並確認（以指標或輔助技術直接選擇時）。</summary>
    public void Choose(CalendarEditScope scope)
    {
        if (_options.Any(option => option.Scope == scope))
        {
            Complete(scope);
        }
    }

    /// <summary>取消詢問；沒有在詢問時不做任何事。</summary>
    public void Cancel() => Complete(null);

    private void Complete(CalendarEditScope? scope)
    {
        if (_pending is not { } pending)
        {
            return;
        }

        _pending = null;
        OnPropertyChanged(nameof(IsOpen));
        ConfirmCommand.NotifyCanExecuteChanged();
        pending.TrySetResult(scope);
    }
}
