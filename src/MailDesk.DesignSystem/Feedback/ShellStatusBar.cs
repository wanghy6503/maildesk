using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>狀態列左側那一項狀態的種類；決定前面的圖示。</summary>
public enum StatusIndicator
{
    /// <summary>閒置，不顯示圖示。</summary>
    None,

    /// <summary>有進行中的工作，顯示進度環。</summary>
    Busy,

    /// <summary>需要注意，顯示警示圖示。</summary>
    Attention,
}


/// <summary>
/// 視窗底部的狀態列：左側是最重要的一項狀態，按下時在上方展開活動面板（彈出層）；右側是說明文字，例如目前檢視的數量。
/// </summary>
[TemplatePart(Name = StatusButtonPart, Type = typeof(ButtonBase))]
public class ShellStatusBar : Control
{
    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(ShellStatusBar), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IndicatorProperty = DependencyProperty.Register(
        nameof(Indicator), typeof(StatusIndicator), typeof(ShellStatusBar), new PropertyMetadata(StatusIndicator.None));

    /// <summary>右側的文字。</summary>
    public static readonly DependencyProperty DetailTextProperty = DependencyProperty.Register(
        nameof(DetailText), typeof(string), typeof(ShellStatusBar), new PropertyMetadata(string.Empty));

    /// <summary>活動面板列出的 <see cref="StatusActivity"/>。</summary>
    public static readonly DependencyProperty ActivitiesProperty = DependencyProperty.Register(
        nameof(Activities), typeof(IEnumerable), typeof(ShellStatusBar), new PropertyMetadata(null));

    public static readonly DependencyProperty ActivityPanelTitleProperty = DependencyProperty.Register(
        nameof(ActivityPanelTitle), typeof(string), typeof(ShellStatusBar), new PropertyMetadata(string.Empty));

    /// <summary>沒有任何工作時活動面板顯示的文字。</summary>
    public static readonly DependencyProperty ActivityPanelEmptyTextProperty = DependencyProperty.Register(
        nameof(ActivityPanelEmptyText), typeof(string), typeof(ShellStatusBar), new PropertyMetadata(string.Empty));

    /// <summary>活動面板是否展開。外殼的 Esc 處理以它判斷是否有開啟的彈出層。</summary>
    public static readonly DependencyProperty IsActivityPanelOpenProperty = DependencyProperty.Register(
        nameof(IsActivityPanelOpen), typeof(bool), typeof(ShellStatusBar), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));


    private const string StatusButtonPart = "PART_StatusButton";

    private ButtonBase? _statusButton;

    static ShellStatusBar()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ShellStatusBar), new FrameworkPropertyMetadata(typeof(ShellStatusBar)));
    }

    public string StatusText
    {
        get => (string)GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    public StatusIndicator Indicator
    {
        get => (StatusIndicator)GetValue(IndicatorProperty);
        set => SetValue(IndicatorProperty, value);
    }

    public string DetailText
    {
        get => (string)GetValue(DetailTextProperty);
        set => SetValue(DetailTextProperty, value);
    }

    public IEnumerable? Activities
    {
        get => (IEnumerable?)GetValue(ActivitiesProperty);
        set => SetValue(ActivitiesProperty, value);
    }

    public string ActivityPanelTitle
    {
        get => (string)GetValue(ActivityPanelTitleProperty);
        set => SetValue(ActivityPanelTitleProperty, value);
    }

    public string ActivityPanelEmptyText
    {
        get => (string)GetValue(ActivityPanelEmptyTextProperty);
        set => SetValue(ActivityPanelEmptyTextProperty, value);
    }

    public bool IsActivityPanelOpen
    {
        get => (bool)GetValue(IsActivityPanelOpenProperty);
        set => SetValue(IsActivityPanelOpenProperty, value);
    }


    public override void OnApplyTemplate()
    {
        if (_statusButton is not null)
        {
            _statusButton.Click -= OnStatusClick;
        }

        base.OnApplyTemplate();
        _statusButton = GetTemplateChild(StatusButtonPart) as ButtonBase;
        if (_statusButton is not null)
        {
            _statusButton.Click += OnStatusClick;
        }
    }


    private void OnStatusClick(object sender, RoutedEventArgs e) => IsActivityPanelOpen = !IsActivityPanelOpen;
}
