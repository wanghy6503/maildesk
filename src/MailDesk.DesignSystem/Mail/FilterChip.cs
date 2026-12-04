using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 篩選條件：切換按鈕，內容是名稱，可以附帶數量。保留切換按鈕的原生語意，輔助技術能讀到是否啟用。
/// </summary>
public sealed class FilterChip : ToggleButton
{
    /// <summary>附帶的數量；零表示不顯示。</summary>
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(FilterChip), new PropertyMetadata(0, OnCountChanged));

    private static readonly DependencyPropertyKey CountTextKey = DependencyProperty.RegisterReadOnly(
        nameof(CountText), typeof(string), typeof(FilterChip), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CountTextProperty = CountTextKey.DependencyProperty;

    public int Count { get => (int)GetValue(CountProperty); set => SetValue(CountProperty, value); }

    public string CountText => (string)GetValue(CountTextProperty);

    protected override AutomationPeer OnCreateAutomationPeer() => new FilterChipAutomationPeer(this);

    private static void OnCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(CountTextKey, CountFormat.Format((int)e.NewValue));

    /// <summary>
    /// 輔助技術的切換與滑鼠點擊走同一條路：切換按鈕的切換樣式預設只改變勾選狀態、不引發 Click，
    /// 而呼叫端依 Click 套用篩選，否則螢幕報讀器切換後畫面勾選了、清單卻沒有篩選。
    /// </summary>
    private sealed class FilterChipAutomationPeer(FilterChip owner) : ToggleButtonAutomationPeer(owner), IToggleProvider
    {
        ToggleState IToggleProvider.ToggleState => ((FilterChip)Owner).IsChecked == true ? ToggleState.On : ToggleState.Off;

        void IToggleProvider.Toggle()
        {
            if (!IsEnabled())
            {
                throw new ElementNotEnabledException();
            }

            ((FilterChip)Owner).OnClick();
        }

        protected override string GetClassNameCore() => nameof(FilterChip);

        // 名稱包含畫面上的數量，例如「未讀，12」
        protected override string GetNameCore() => MailStrings.Join([base.GetNameCore(), ((FilterChip)Owner).CountText]);
    }
}

/// <summary>
/// 一排篩選條件。整排只佔一個 Tab 鍵停駐點，在其中以左右方向鍵移動；輔助名稱由呼叫端以 <c>AutomationProperties.Name</c> 提供。
/// </summary>
public sealed class FilterBar : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.ToolBar, () => null);
}
