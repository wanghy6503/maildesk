using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Desktop.Reading;

/// <summary>閱讀區右鍵選單的動作。</summary>
public enum ReaderMenuCommand
{
    /// <summary>開啟連結（經過連結確認）。</summary>
    OpenLink,

    /// <summary>複製連結的網址。</summary>
    CopyLink,

    /// <summary>複製 <c>mailto:</c> 連結的位址。</summary>
    CopyAddress,

    /// <summary>複製選取的文字。</summary>
    CopyText,

    /// <summary>開啟 AI 助手；有選取的文字時以它為範圍。</summary>
    Assistant,
}

/// <summary>右鍵選單的一個項目。</summary>
/// <param name="Command">動作。</param>
/// <param name="Text">顯示的文字。</param>
/// <param name="Value">動作的對象：連結的網址、位址或選取的文字。</param>
/// <param name="LinkText">開啟連結時的連結文字（用來檢查文字與網址是否相符）；其他動作為 <see langword="null"/>。</param>
public sealed record ReaderMenuItem(ReaderMenuCommand Command, string Text, string Value, string? LinkText = null);

/// <summary>
/// 依瀏覽器回報的右鍵目標決定原生選單的項目：網址連結（開啟、複製連結）、<c>mailto:</c>（複製位址）、選取的文字（複製）。
/// 瀏覽器在圖片上不回報來源，所以沒有圖片的動作；其他協定的連結沒有任何動作。
/// </summary>
public static class ReaderContextMenu
{
    private static readonly StringTable Text = ReaderStrings.Table;

    /// <param name="linkUri">右鍵所在的連結網址；不在連結上時為 <see langword="null"/>。</param>
    /// <param name="linkText">連結的文字。</param>
    /// <param name="selection">選取的文字；沒有選取時為 <see langword="null"/>。</param>
    public static IReadOnlyList<ReaderMenuItem> ItemsFor(string? linkUri, string? linkText, string? selection)
    {
        List<ReaderMenuItem> items = [];
        if (linkUri is not null && LinkTarget.TryCreate(linkUri, out LinkTarget? target))
        {
            if (target.Kind == LinkKind.Mail)
            {
                items.Add(new ReaderMenuItem(ReaderMenuCommand.CopyAddress, Text["MenuCopyAddress"], target.MailAddress!));
            }
            else
            {
                items.Add(new ReaderMenuItem(ReaderMenuCommand.OpenLink, Text["MenuOpenLink"], linkUri, linkText));
                items.Add(new ReaderMenuItem(ReaderMenuCommand.CopyLink, Text["MenuCopyLink"], target.Address));
            }
        }

        if (!string.IsNullOrEmpty(selection))
        {
            items.Add(new ReaderMenuItem(ReaderMenuCommand.CopyText, Text["MenuCopyText"], selection));
        }

        return items;
    }

    /// <summary>「AI 助手」的項目；值是選取的文字，沒有選取時是空字串。</summary>
    public static ReaderMenuItem AssistantItem(string? selection) =>
        new(ReaderMenuCommand.Assistant, Text["MenuAssistant"], selection ?? string.Empty);
}

/// <summary>以原生選單呈現閱讀區的右鍵選單。測試以替身代替，不在使用者的桌面上開啟任何選單。</summary>
public interface IReaderContextMenu
{
    /// <summary>在 <paramref name="target"/> 的 <paramref name="position"/>（裝置無關單位）顯示選單；傳回使用者選擇的項目，關閉而沒有選擇時為 <see langword="null"/>。</summary>
    Task<ReaderMenuItem?> ShowAsync(FrameworkElement target, Point position, IReadOnlyList<ReaderMenuItem> items);
}

/// <summary>以 WPF 的右鍵選單呈現；它是獨立的彈出視窗，可以蓋在網頁區的子視窗上。</summary>
public sealed class WpfReaderContextMenu : IReaderContextMenu
{
    public Task<ReaderMenuItem?> ShowAsync(FrameworkElement target, Point position, IReadOnlyList<ReaderMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(items);
        var chosen = new TaskCompletionSource<ReaderMenuItem?>();
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.Relative,
            HorizontalOffset = position.X,
            VerticalOffset = position.Y,
        };
        foreach (ReaderMenuItem item in items)
        {
            var entry = new MenuItem { Header = item.Text };
            entry.Click += (_, _) => chosen.TrySetResult(item);
            menu.Items.Add(entry);
        }

        menu.Closed += (_, _) => chosen.TrySetResult(null);
        menu.IsOpen = true;
        return chosen.Task;
    }
}
