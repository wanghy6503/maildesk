using System.Collections;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>活動面板中的一項進行中的工作。</summary>
public sealed class StatusActivity
{
    public required string Description { get; init; }

    /// <summary>所屬帳號的名稱；空白時不顯示。</summary>
    public string? AccountName { get; init; }

    /// <summary>進度，0 到 1；不確定時為 <see langword="null"/>，不顯示進度條。</summary>
    public double? Progress { get; init; }
}

/// <summary>
/// 列出所有進行中工作的浮動表面。狀態列以彈出層顯示它；Gallery 直接把它放在頁面內預覽。
/// 工作清單之後可以再放一段呼叫端提供的內容（<see cref="Details"/>），例如等待送出的變更與它們的動作。
/// 面板以具名的窗格出現在輔助技術中（名稱是標題），焦點移入時螢幕閱讀程式先讀出它是哪一個面板。
/// </summary>
public class ActivityPanel : Control
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ActivityPanel), new PropertyMetadata(string.Empty));

    /// <summary>沒有任何工作時顯示的文字。</summary>
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(ActivityPanel), new PropertyMetadata(string.Empty));

    /// <summary>要列出的 <see cref="StatusActivity"/>。</summary>
    public static readonly DependencyProperty ActivitiesProperty = DependencyProperty.Register(
        nameof(Activities), typeof(IEnumerable), typeof(ActivityPanel), new PropertyMetadata(null, OnActivitiesChanged));

    /// <summary>
    /// 工作清單之後的內容，例如等待送出的變更；為 <see langword="null"/> 時不佔位置。
    /// 內容中的按鈕可以用 Tab 到達，在面板內循環。
    /// </summary>
    public static readonly DependencyProperty DetailsProperty = DependencyProperty.Register(
        nameof(Details), typeof(object), typeof(ActivityPanel), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey HasActivitiesKey = DependencyProperty.RegisterReadOnly(
        nameof(HasActivities), typeof(bool), typeof(ActivityPanel), new PropertyMetadata(false));

    public static readonly DependencyProperty HasActivitiesProperty = HasActivitiesKey.DependencyProperty;

    static ActivityPanel()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ActivityPanel), new FrameworkPropertyMetadata(typeof(ActivityPanel)));
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public IEnumerable? Activities
    {
        get => (IEnumerable?)GetValue(ActivitiesProperty);
        set => SetValue(ActivitiesProperty, value);
    }

    public object? Details
    {
        get => GetValue(DetailsProperty);
        set => SetValue(DetailsProperty, value);
    }

    public bool HasActivities => (bool)GetValue(HasActivitiesProperty);

    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Pane, () => Title);

    private static void OnActivitiesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasActivitiesKey, (e.NewValue as IEnumerable)?.Cast<object>().Any() == true);
}
