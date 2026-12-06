using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Ai.Ask;

namespace MailDesk.Desktop.Ai.Ask;

/// <summary>
/// 「詢問信箱」的檢視；資料與動作都在 <see cref="AskMailboxViewModel"/>。這裡只處理輸入框的 Enter（送出，Shift 加 Enter 換行，
/// 組字中交給輸入法）、新的問題出現時捲到最下方，並提供區域的預設焦點。
/// </summary>
internal sealed partial class AskMailboxView : UserControl
{
    private AskMailboxViewModel? _viewModel;

    public AskMailboxView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>區域取得焦點時的預設元素：提問的輸入框。</summary>
    public bool FocusDefault() => QuestionBox.Focus();

    private void OnQuestionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.ImeProcessedKey != Key.None || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || _viewModel is null)
        {
            return;
        }

        e.Handled = true;
        if (_viewModel.AskCommand.CanExecute(null))
        {
            _ = _viewModel.AskCommand.ExecuteAsync(null);
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Turns.CollectionChanged -= OnTurnsChanged;
        }

        _viewModel = e.NewValue as AskMailboxViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Turns.CollectionChanged += OnTurnsChanged;
        }
    }

    // 新的問題加入時捲到最下方；等版面套用之後才知道新的高度
    private void OnTurnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ConversationScroll.ScrollToEnd);
        }
    }
}
