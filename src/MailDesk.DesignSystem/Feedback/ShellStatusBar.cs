using System.Collections;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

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
/// <remarks>
/// 面板展開時鍵盤焦點移到面板中的第一個按鈕，Tab 在面板內循環，Esc 收起面板；焦點在面板中時收起，焦點回到狀態本身。
/// 狀態的文字改變時通知輔助技術（禮貌的即時區域），螢幕閱讀程式不必移到狀態列就能得知。
/// </remarks>
[TemplatePart(Name = StatusButtonPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = PanelPart, Type = typeof(Popup))]
public class ShellStatusBar : Control
{
    public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
        nameof(StatusText), typeof(string), typeof(ShellStatusBar), new PropertyMetadata(string.Empty, OnStatusTextChanged));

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

    /// <summary>活動面板中工作清單之後的內容（見 <see cref="ActivityPanel.Details"/>）。</summary>
    public static readonly DependencyProperty ActivityPanelDetailsProperty = DependencyProperty.Register(
        nameof(ActivityPanelDetails), typeof(object), typeof(ShellStatusBar), new PropertyMetadata(null));

    /// <summary>活動面板是否展開。外殼的 Esc 處理以它判斷是否有開啟的彈出層。</summary>
    public static readonly DependencyProperty IsActivityPanelOpenProperty = DependencyProperty.Register(
        nameof(IsActivityPanelOpen), typeof(bool), typeof(ShellStatusBar), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));


    private const string StatusButtonPart = "PART_StatusButton";

    private const string PanelPart = "ActivityPanel";

    private ButtonBase? _statusButton;
    private Popup? _panel;
    private bool _focusInPanel;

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

    public object? ActivityPanelDetails
    {
        get => GetValue(ActivityPanelDetailsProperty);
        set => SetValue(ActivityPanelDetailsProperty, value);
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

        if (_panel is not null)
        {
            _panel.Opened -= OnPanelOpened;
            _panel.Closed -= OnPanelClosed;
            if (_panel.Child is { } oldChild)
            {
                oldChild.PreviewKeyDown -= OnPanelKeyDown;
                oldChild.IsKeyboardFocusWithinChanged -= OnPanelFocusChanged;
            }
        }

        base.OnApplyTemplate();
        _statusButton = GetTemplateChild(StatusButtonPart) as ButtonBase;
        if (_statusButton is not null)
        {
            _statusButton.Click += OnStatusClick;
        }

        _panel = GetTemplateChild(PanelPart) as Popup;
        if (_panel is not null)
        {
            _panel.Opened += OnPanelOpened;
            _panel.Closed += OnPanelClosed;
            if (_panel.Child is { } child)
            {
                // 面板在自己的彈出視窗中，按鍵與焦點在面板的內容上觀察
                child.PreviewKeyDown += OnPanelKeyDown;
                child.IsKeyboardFocusWithinChanged += OnPanelFocusChanged;
            }
        }
    }

    private static void OnStatusTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // 只有輔助技術已經建立過自動化對應物時才通知；沒有人在聽時不建立它
        if (d is ShellStatusBar { _statusButton: { } button } && UIElementAutomationPeer.FromElement(button) is { } peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    /// <summary>展開之後焦點移到面板中的第一個可以操作的元素；面板裡沒有任何按鈕時焦點留在原處。</summary>
    private void OnPanelOpened(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_panel is { IsOpen: true, Child: { } child })
            {
                child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        });

    private void OnPanelClosed(object? sender, EventArgs e)
    {
        if (_focusInPanel)
        {
            _focusInPanel = false;
            _statusButton?.Focus();
        }
    }

    private void OnPanelFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _focusInPanel = true;
        }
    }

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            IsActivityPanelOpen = false;
            e.Handled = true;
        }
    }


    private void OnStatusClick(object sender, RoutedEventArgs e) => IsActivityPanelOpen = !IsActivityPanelOpen;
}
