using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 可以移除項目的文字清單（例如保護詞）：每一列是項目的文字與一個移除按鈕。清單只要求移除（<see cref="RemoveCommand"/>，
/// 參數是項目），由擁有資料的一方實際移除並更新 <see cref="ItemsControl.ItemsSource"/>。
/// </summary>
/// <remarks>
/// <para>
/// 鍵盤：Tab 鍵進入清單、方向鍵選取、Delete 鍵移除選取的項目。移除之後選取同一個位置的項目（移除的是最後一項時是新的最後一項），
/// 清單原本有鍵盤焦點時焦點也跟著移過去；清單空了時焦點留在清單上。移除按鈕給滑鼠使用，不是 Tab 鍵的停駐點。
/// </para>
/// <para>輔助技術看到的項目名稱是項目的文字，移除按鈕的名稱是「移除」加上項目的文字（<see cref="ControlStrings.RemoveItem"/>）。</para>
/// </remarks>
public class TermList : ListBox
{
    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(
        nameof(RemoveCommand), typeof(ICommand), typeof(TermList), new PropertyMetadata(null));

    /// <summary>移除一個項目的命令；參數是項目。命令不能執行時 Delete 鍵不做任何事。</summary>
    public ICommand? RemoveCommand
    {
        get => (ICommand?)GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Delete && TryRemoveSelected())
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private bool TryRemoveSelected()
    {
        int index = SelectedIndex;
        object? item = SelectedItem;
        if (index < 0 || item is null || RemoveCommand is not { } command || !command.CanExecute(item))
        {
            return false;
        }

        bool hadFocus = IsKeyboardFocusWithin;
        command.Execute(item);
        if (Items.Count == 0)
        {
            if (hadFocus)
            {
                Focus();
            }

            return true;
        }

        SelectedIndex = Math.Min(index, Items.Count - 1);
        if (hadFocus)
        {
            // 項目來源被取代之後容器要重新產生，排列一次才找得到新的項目
            UpdateLayout();
            (ItemContainerGenerator.ContainerFromIndex(SelectedIndex) as UIElement)?.Focus();
        }

        return true;
    }
}
