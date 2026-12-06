using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 搜尋欄中的一個 chip 的內容：範圍、篩選或查詢的條件。內容在建立後不變；改變時由呼叫端換成新的項目。
/// </summary>
public sealed class SearchChipItem : INotifyPropertyChanged
{
    // 內容不會改變，所以從不發出通知；實作這個介面讓繫結直接得知「不會變」，不以反射監聽屬性
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add { }
        remove { }
    }

    /// <summary>顯示的文字。</summary>
    public required string Label { get; init; }

    /// <summary>可以移除（顯示關閉按鈕）。</summary>
    public bool IsRemovable { get; init; } = true;

    /// <summary>無效的原因；有原因時 chip 以錯誤的樣式顯示，原因出現在工具提示並由輔助名稱讀出。</summary>
    public string? Problem { get; init; }

    /// <summary>關閉按鈕的輔助名稱，例如「移除「收件匣」」；空白時是一般的「移除」。</summary>
    public string? RemoveName { get; init; }

    /// <summary>呼叫端自己的資料，例如對應的條件；元件不使用。</summary>
    public object? Tag { get; init; }

    public override string ToString() => Label;
}

/// <summary>
/// 一個 chip 的外觀：文字與可選的關閉按鈕。按下關閉按鈕時以按鈕的點擊事件通知（按鈕名稱是 <c>RemoveChip</c>，
/// 資料內容是 <see cref="SearchChipItem"/>），由搜尋欄轉成移除的要求。輔助技術把它讀成一個群組，名稱是文字與無效的原因。
/// </summary>
[TemplatePart(Name = RemovePart, Type = typeof(Button))]
public sealed class SearchChip : Control
{
    /// <summary>關閉按鈕的名稱。</summary>
    public const string RemovePart = "RemoveChip";

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(SearchChip), new PropertyMetadata(null));

    public static readonly DependencyProperty IsRemovableProperty = DependencyProperty.Register(
        nameof(IsRemovable), typeof(bool), typeof(SearchChip), new PropertyMetadata(true));

    public static readonly DependencyProperty ProblemProperty = DependencyProperty.Register(
        nameof(Problem), typeof(string), typeof(SearchChip), new PropertyMetadata(null, OnProblemChanged));

    public static readonly DependencyProperty RemoveNameProperty = DependencyProperty.Register(
        nameof(RemoveName), typeof(string), typeof(SearchChip), new PropertyMetadata(null, OnRemoveNameChanged));

    private static readonly DependencyPropertyKey HasProblemKey = DependencyProperty.RegisterReadOnly(
        nameof(HasProblem), typeof(bool), typeof(SearchChip), new PropertyMetadata(false));

    /// <summary>有無效的原因；樣板以它顯示錯誤的樣式。</summary>
    public static readonly DependencyProperty HasProblemProperty = HasProblemKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveRemoveNameKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveRemoveName), typeof(string), typeof(SearchChip), new PropertyMetadata(null));

    /// <summary>關閉按鈕實際使用的輔助名稱：<see cref="RemoveName"/>，空白時是一般的「移除」。</summary>
    public static readonly DependencyProperty EffectiveRemoveNameProperty = EffectiveRemoveNameKey.DependencyProperty;

    public SearchChip() => SetValue(EffectiveRemoveNameKey, MailStrings.Remove);

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    public bool IsRemovable { get => (bool)GetValue(IsRemovableProperty); set => SetValue(IsRemovableProperty, value); }

    public string? Problem { get => (string?)GetValue(ProblemProperty); set => SetValue(ProblemProperty, value); }

    public string? RemoveName { get => (string?)GetValue(RemoveNameProperty); set => SetValue(RemoveNameProperty, value); }

    public bool HasProblem => (bool)GetValue(HasProblemProperty);

    public string EffectiveRemoveName => (string)GetValue(EffectiveRemoveNameProperty);

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, () => MailStrings.Join([Label, Problem]));

    private static void OnProblemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasProblemKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnRemoveNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(EffectiveRemoveNameKey, string.IsNullOrWhiteSpace((string?)e.NewValue) ? MailStrings.Remove : (string)e.NewValue!);
}
