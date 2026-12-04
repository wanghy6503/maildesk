using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Reading;
using Button = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 閱讀窗格：沒有帳號或沒有選取時是空狀態，選取多個時是批次面板，
/// 選取一個時是原生的討論串標頭加上承載閱讀頁的網頁區。
/// </summary>
internal sealed partial class ReadingPaneView : UserControl
{
    /// <summary>標頭的動作，依序排列。</summary>
    private static readonly string[] HeaderCommands =
    [
        CommandIds.ReadingOpenInNewWindow,
        CommandIds.ReadingExpandAll,
        CommandIds.ReadingCollapseAll,
        CommandIds.ReadingOriginalColors,
        CommandIds.Reply,
        CommandIds.ReplyAll,
        CommandIds.Forward,
        CommandIds.Archive,
        CommandIds.Delete,
        CommandIds.ToggleStar,
    ];

    private readonly Dictionary<Button, string> _actions = [];
    private ReadingPaneHost? _host;

    public ReadingPaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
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
        }

        if (e.NewValue is not ShellContext context)
        {
            return;
        }

        Page.Theme = context.Theme;
        _host ??= context.CreateReadingPane(Page);

        Actions.Children.Clear();
        _actions.Clear();
        foreach (string commandId in HeaderCommands)
        {
            Button button = CommandButton.Create(context, commandId);
            _actions[button] = commandId;
            Actions.Children.Add(button);
        }

        context.Reading.PropertyChanged += OnReadingChanged;
        UpdateState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _host?.Dispose();
        _host = null;
    }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ReadingViewModel.State) or nameof(ReadingViewModel.IsRetained) or null or "")
        {
            UpdateState();
        }

        RefreshActions();
    }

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
}
