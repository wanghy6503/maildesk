using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.DesignSystem.Tests.Controls;

namespace MailDesk.DesignSystem.Tests.Styles;

/// <summary>
/// 一般文字框在設計系統之下靠左對齊，換行的文字不會被左右撐開。
/// 文字框沒有設定 <see cref="TextBox.TextAlignment"/> 時，WPF 以 <see cref="Control.HorizontalContentAlignment"/> 決定對齊，
/// 而 WPF-UI 的樣式把它設為 Stretch（等於左右對齊）；屬性本身仍讀到 Left，所以這裡量測實際的字元位置。
/// </summary>
public sealed class TextBoxAlignmentTests
{
    [Fact]
    public void A_plain_text_box_that_wraps_keeps_single_spaces_between_words_and_the_wpf_ui_appearance()
    {
        (double letter, double word, Thickness padding) = WpfThread.Invoke(_ =>
        {
            var box = new TextBox
            {
                Width = 160,
                TextWrapping = TextWrapping.Wrap,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                Text = "aa bb cc dd ee ffffffffffffffffff gg",
            };
            Layout.Host(box);
            double start = box.GetRectFromCharacterIndex(0).X;
            return (box.GetRectFromCharacterIndex(1).X - start, box.GetRectFromCharacterIndex(3).X - start, box.Padding);
        });

        // 長字放不進第一行而換行，第一行留下約五個字元寬的空位；靠左時「bb」從第三個字元寬之後開始，左右對齊時空白會被撐寬
        Assert.Equal(3 * letter, word, 0.5);

        // 靠左的覆寫建立在 WPF-UI 的樣式上：內距等外觀不變（框架預設的文字框沒有內距）
        Assert.NotEqual(default, padding);
    }
}
