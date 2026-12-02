using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Reading;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 閱讀窗格：沒有帳號或沒有選取時是空狀態，選取多個時是批次面板，選取一個時是標頭加上顯示內容的網頁區。
/// </summary>
internal sealed partial class ReadingPaneView : UserControl
{
    /// <summary>標頭的動作，依序排列。</summary>
    private static readonly string[] HeaderCommands =
    [
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.ToggleStar,
    ];

    private readonly Dictionary<Button, string> _actions = [];
    private bool _renderQueued;
    private string _rendered = string.Empty;

    public ReadingPaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private ShellContext? Context => DataContext as ShellContext;

    /// <summary>區域取得焦點時的預設元素：網頁內容；沒有討論串時是這個區域本身。</summary>
    public bool FocusDefault() => Thread.Visibility == Visibility.Visible
        ? Page.FocusContent() || Focus()
        : MoveFocus(new TraversalRequest(FocusNavigationDirection.First)) || Focus();

    /// <summary>以目前的可用性更新標頭的動作。</summary>
    public void RefreshActions()
    {
        if (Context is not { } context)
        {
            return;
        }

        foreach ((Button button, string commandId) in _actions)
        {
            CommandButton.Refresh(context, button, commandId);
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ShellContext old)
        {
            old.Reading.PropertyChanged -= OnReadingChanged;
            old.Reading.Messages.CollectionChanged -= OnMessagesChanged;
        }

        if (e.NewValue is not ShellContext context)
        {
            return;
        }

        Page.EnvironmentOptions = context.WebEnvironment;
        Page.Theme = context.Theme;
        Page.NavigateToString(ReadingPage.Blank());

        Actions.Children.Clear();
        _actions.Clear();
        foreach (string commandId in HeaderCommands)
        {
            Button button = CommandButton.Create(context, commandId);
            _actions[button] = commandId;
            Actions.Children.Add(button);
        }

        context.Reading.PropertyChanged += OnReadingChanged;
        context.Reading.Messages.CollectionChanged += OnMessagesChanged;
        UpdateState();
    }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingViewModel.State) or nameof(ReadingViewModel.IsRetained) or null or "")
        {
            UpdateState();
        }

        QueueRender();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (MessageViewModel message in e.OldItems?.Cast<MessageViewModel>() ?? [])
        {
            message.PropertyChanged -= OnMessageChanged;
        }

        foreach (MessageViewModel message in e.NewItems?.Cast<MessageViewModel>() ?? [])
        {
            message.PropertyChanged += OnMessageChanged;
        }

        QueueRender();
    }

    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e) => QueueRender();

    private void UpdateState()
    {
        ReadingState state = Context?.Reading.State ?? ReadingState.Empty;
        Empty.Visibility = state == ReadingState.Empty ? Visibility.Visible : Visibility.Collapsed;
        Batch.Visibility = state == ReadingState.Batch ? Visibility.Visible : Visibility.Collapsed;
        Thread.Visibility = state == ReadingState.Thread ? Visibility.Visible : Visibility.Collapsed;
        Retained.Visibility = Context?.Reading.IsRetained == true ? Visibility.Visible : Visibility.Collapsed;
        if (state == ReadingState.Batch && Context is { } context)
        {
            Batch.Commands = CommandItems.For(context, HeaderCommands);
        }

        RefreshActions();
    }

    /// <summary>
    /// 內容的每一次變動都重畫會在載入的過程中產生多次導覽；集中到這一輪訊息處理完之後再畫一次，
    /// 快速切換時只會看到最後一個選取的內容。
    /// </summary>
    private void QueueRender()
    {
        if (_renderQueued)
        {
            return;
        }

        _renderQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Render);
    }

    private void Render()
    {
        _renderQueued = false;
        if (Context is not { } context)
        {
            return;
        }

        string html = context.Reading.State == ReadingState.Thread
            ? ReadingPage.Render(context.Reading.Messages)
            : ReadingPage.Blank();
        if (html == _rendered)
        {
            return;
        }

        _rendered = html;
        Page.NavigateToString(html);
    }
}
