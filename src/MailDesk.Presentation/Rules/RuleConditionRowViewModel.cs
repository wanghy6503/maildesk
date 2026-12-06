using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 編輯器中的一個條件：欄位、比較方式與值。「附件」欄位沒有比較方式與文字，改為選擇有附件或沒有附件；
/// 換欄位時文字保留（換回文字欄位時仍在）。正規表示式在每次修改時即時檢查，錯誤顯示在 <see cref="Error"/>。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class RuleConditionRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private RuleChoice<RuleField> _field;
    private RuleChoice<RuleComparison> _comparison;
    private RuleChoice<bool> _attachment;
    private string _text;
    private int _position = 1;

    /// <param name="condition">初始的內容。</param>
    /// <param name="changed">內容改變之後呼叫（編輯器重新檢查與計算是否有未儲存的變更）。</param>
    internal RuleConditionRowViewModel(RuleCondition condition, Action changed)
    {
        ArgumentNullException.ThrowIfNull(condition);
        _changed = changed;
        Fields = [.. RuleText.Fields.Select(field => new RuleChoice<RuleField>(field, RuleText.Field(field)))];
        Comparisons = [.. RuleText.Comparisons.Select(comparison => new RuleChoice<RuleComparison>(comparison, RuleText.Comparison(comparison)))];
        AttachmentChoices = [new RuleChoice<bool>(true, RuleStrings.Get("Attachment.Yes")), new RuleChoice<bool>(false, RuleStrings.Get("Attachment.No"))];
        _field = Fields.FirstOrDefault(choice => choice.Value == condition.Field) ?? Fields[0];
        bool isAttachment = condition.Field == RuleField.HasAttachment;
        _comparison = Comparisons.FirstOrDefault(choice => !isAttachment && choice.Value == condition.Comparison) ?? Comparisons[0];
        _attachment = AttachmentChoices[isAttachment && condition.Value == RuleCondition.False ? 1 : 0];
        _text = isAttachment ? string.Empty : condition.Value ?? string.Empty;
    }

    public IReadOnlyList<RuleChoice<RuleField>> Fields { get; }

    public IReadOnlyList<RuleChoice<RuleComparison>> Comparisons { get; }

    /// <summary>「附件」欄位的兩個值：有附件、沒有附件。</summary>
    public IReadOnlyList<RuleChoice<bool>> AttachmentChoices { get; }

    public RuleChoice<RuleField> SelectedField
    {
        get => _field;
        set
        {
            if (value is not null && SetProperty(ref _field, value))
            {
                OnPropertyChanged(nameof(IsAttachmentField));
                OnPropertyChanged(nameof(IsTextField));
                Changed();
            }
        }
    }

    public RuleChoice<RuleComparison> SelectedComparison
    {
        get => _comparison;
        set
        {
            if (value is not null && SetProperty(ref _comparison, value))
            {
                Changed();
            }
        }
    }

    public RuleChoice<bool> SelectedAttachment
    {
        get => _attachment;
        set
        {
            if (value is not null && SetProperty(ref _attachment, value))
            {
                Changed();
            }
        }
    }

    /// <summary>文字欄位比較的值（正規表示式時是樣式）。</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                Changed();
            }
        }
    }

    /// <summary>欄位是「附件」：顯示有附件或沒有附件的選擇，不顯示比較方式與文字。</summary>
    public bool IsAttachmentField => _field.Value == RuleField.HasAttachment;

    public bool IsTextField => !IsAttachmentField;

    /// <summary>這個條件目前的問題（空白的值、正規表示式的錯誤）；沒有問題時為 <see langword="null"/>。</summary>
    public string? Error => IsAttachmentField
        ? null
        : _text.Length == 0
            ? RuleText.Problem(RuleValidationError.ValueEmpty)
            : _comparison.Value == RuleComparison.MatchesRegex ? RuleText.RegexProblem(_text) : null;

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
                OnPropertyChanged(nameof(FieldName));
                OnPropertyChanged(nameof(ComparisonName));
                OnPropertyChanged(nameof(ValueName));
                OnPropertyChanged(nameof(AttachmentName));
            }
        }
    }

    /// <summary>「條件 N」。</summary>
    public string Name => RuleStrings.Format("Condition.Name", _position);

    /// <summary>移除按鈕的名稱：「移除條件 N」。</summary>
    public string RemoveName => RuleStrings.Format("Condition.Remove", _position);

    public string FieldName => RuleStrings.Format("Condition.Field", _position);

    public string ComparisonName => RuleStrings.Format("Condition.Comparison", _position);

    public string ValueName => RuleStrings.Format("Condition.Value", _position);

    public string AttachmentName => RuleStrings.Format("Condition.Attachment", _position);

    /// <summary>目前的內容。</summary>
    public RuleCondition Condition => IsAttachmentField
        ? RuleCondition.HasAttachment(_attachment.Value)
        : new RuleCondition(_field.Value, _comparison.Value, _text);

    private void Changed()
    {
        OnPropertyChanged(nameof(Error));
        _changed();
    }
}
