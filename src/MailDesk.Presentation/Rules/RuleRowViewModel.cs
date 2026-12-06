using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>規則清單的一列：名稱、啟用的開關與停用的原因。</summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class RuleRowViewModel : ObservableObject
{
    private readonly Func<RuleRowViewModel, bool, Task> _setEnabled;
    private MailRule _rule;
    private bool _isEnabled;

    /// <param name="rule">儲存的規則。</param>
    /// <param name="setEnabled">使用者切換開關時寫入新的啟用狀態。</param>
    internal RuleRowViewModel(MailRule rule, Func<RuleRowViewModel, bool, Task> setEnabled)
    {
        _rule = rule;
        _isEnabled = rule.Enabled;
        _setEnabled = setEnabled;
    }

    public RuleId Id => _rule.Id;

    /// <summary>儲存的規則（最近一次讀取的內容）。</summary>
    public MailRule Rule => _rule;

    public string Name => _rule.Name;

    /// <summary>
    /// 啟用的開關。使用者切換時立即寫入（只改變啟用狀態，其他內容維持儲存的值）；寫入失敗時開關回到儲存的狀態。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(AutomationName));
                _ = _setEnabled(this, value);
            }
        }
    }

    /// <summary>「已啟用」、「已停用」或「已停用：原因」（自動停用時）。</summary>
    public string StatusText => _isEnabled
        ? RuleStrings.Get("Row.Enabled")
        : _rule.DisabledReason is { } reason ? RuleStrings.Format("Row.DisabledBecause", RuleText.ShortReason(reason)) : RuleStrings.Get("Row.Disabled");

    /// <summary>規則被自動停用（顯示為警示）。</summary>
    public bool IsAutoDisabled => !_isEnabled && _rule.DisabledReason is not null;

    /// <summary>開關的名稱：「啟用『名稱』」。</summary>
    public string EnabledSwitchName => RuleStrings.Format("Row.EnabledSwitch", _rule.Name);

    /// <summary>輔助技術朗讀的列名稱：名稱與狀態。</summary>
    public string AutomationName => RuleStrings.Format("Row.AutomationName", _rule.Name, StatusText);

    /// <summary>以重新讀取的內容更新這一列（不觸發寫入）。</summary>
    internal void Update(MailRule rule)
    {
        _rule = rule;
        _isEnabled = rule.Enabled;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>寫入失敗：開關回到儲存的狀態。</summary>
    internal void Restore() => Update(_rule);
}
