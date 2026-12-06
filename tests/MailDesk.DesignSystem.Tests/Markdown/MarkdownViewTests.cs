using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MailDesk.DesignSystem.Markdown;
using WpfImage = System.Windows.Controls.Image;

namespace MailDesk.DesignSystem.Tests.Markdown;

/// <summary>
/// 受限 Markdown 的呈現：網址不是可以點擊的超連結、只能從右鍵選單複製；圖片不產生任何會載入的元素；HTML 是文字；
/// 來源引用是可以按下的標籤，無效的引用不能按下。
/// </summary>
public sealed partial class MarkdownViewTests
{
    [Fact]
    public void A_link_is_text_with_its_address_and_not_a_clickable_hyperlink()
    {
        (int hyperlinks, string text, string? copied, bool copyCommand, string? toolTip) = Chinese(() =>
        {
            var view = new MarkdownView { Markdown = "請看 [說明](http://example.com/a) 與 <https://example.org/b>" };
            List<object> nodes = Descendants(view).ToList();
            Span link = nodes.OfType<Span>().First(span => span.ContextMenu is not null);
            var item = (MenuItem)link.ContextMenu.Items[0]!;
            return (
                nodes.OfType<Hyperlink>().Count(),
                Text(view),
                item.CommandParameter as string,
                ReferenceEquals(item.Command, MarkdownView.CopyAddressCommand),
                link.ToolTip as string);
        });

        Assert.Equal(0, hyperlinks);
        Assert.Equal("請看 說明 (http://example.com/a) 與 https://example.org/b", text);
        Assert.Equal("http://example.com/a", copied);
        Assert.True(copyCommand);
        Assert.Equal("http://example.com/a", toolTip);
    }

    [Fact]
    public void Images_produce_no_element_that_can_load_anything_and_show_only_their_alternative_text()
    {
        (int images, int imageSources, string text) = Chinese(() =>
        {
            var view = new MarkdownView { Markdown = "![](http://example.com/pixel.png)\n![公司標誌](http://example.com/logo.png)\n<img src=\"http://example.com/x.png\">" };
            List<object> nodes = Descendants(view).ToList();
            return (
                nodes.OfType<WpfImage>().Count(),
                nodes.OfType<DependencyObject>().Count(HasImageSource),
                Text(view));
        });

        Assert.Equal(0, images);
        Assert.Equal(0, imageSources);
        Assert.Equal("（圖片）|公司標誌|<img src=\"http://example.com/x.png\">", text);
        Assert.DoesNotContain("pixel.png", text, StringComparison.Ordinal);
        Assert.DoesNotContain("logo.png", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_citations_are_buttons_that_run_the_command_and_invalid_ones_cannot_be_pressed()
    {
        (List<string> labels, object? parameter, int buttons, string? invalidHelp, string text) = Chinese(() =>
        {
            var command = new RecordingCommand();
            var view = new MarkdownView
            {
                CitationPattern = Citations(),
                CitationResolver = token => token switch
                {
                    "m1" => new MarkdownCitationTag("m1", IsValid: true, Parameter: 101) { Description = "寄件者 A" },
                    "m9" => new MarkdownCitationTag("m9", IsValid: false),
                    _ => null,
                },
                CitationCommand = command,
                Markdown = "要求延期 [m1, m9]，另見 [m5]。",
            };

            List<object> nodes = Descendants(view).ToList();
            List<Button> tags = nodes.OfType<Button>().ToList();
            tags[0].Command.Execute(tags[0].CommandParameter);
            TextBlock invalid = nodes.OfType<TextBlock>().Single(block => block.Text == "m9");
            return (
                tags.Select(tag => (string)tag.Content).ToList(),
                command.Parameter,
                tags.Count,
                AutomationProperties.GetHelpText(invalid),
                Text(view));
        });

        Assert.Equal(["m1"], labels);
        Assert.Equal(1, buttons);
        Assert.Equal(101, parameter);
        Assert.Equal("無效的引用：這次送出的內容中沒有這個來源", invalidHelp);

        // 解析器不認得的引用以原文顯示
        Assert.Equal("要求延期 m1m9，另見 m5。", text);
    }

    [Fact]
    public void Structure_is_rendered_as_text_elements_with_bold_headings_and_list_markers()
    {
        (string text, int bold, int italic) = Chinese(() =>
        {
            var view = new MarkdownView { Markdown = "# 標題\n- 一 *斜*\n- 二 **粗**\n\n1. 甲" };
            List<object> nodes = Descendants(view).ToList();
            return (Text(view), nodes.OfType<Bold>().Count(), nodes.OfType<Italic>().Count());
        });

        Assert.Equal("標題\n•\n一 斜\n•\n二 粗\n1.\n甲", text);
        Assert.Equal(1, bold);
        Assert.Equal(1, italic);
    }

    [Fact]
    public void Changing_the_text_replaces_the_content_and_empty_text_has_none()
    {
        (string first, object? cleared) = Chinese(() =>
        {
            var view = new MarkdownView { Markdown = "舊的" };
            view.Markdown = "新的";
            string shown = Text(view);
            view.Markdown = " ";
            return (shown, view.Content);
        });

        Assert.Equal("新的", first);
        Assert.Null(cleared);
    }

    [GeneratedRegex(@"\[\s*(?<token>m\d+)(?:\s*,\s*(?<token>m\d+))*\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Citations();

    /// <summary>在 WPF 的測試執行緒上、以台灣繁體中文為介面文化執行。</summary>
    private static T Chinese<T>(Func<T> action) => WpfThread.Invoke(_ =>
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    });

    private static bool HasImageSource(DependencyObject node)
    {
        LocalValueEnumerator values = node.GetLocalValueEnumerator();
        while (values.MoveNext())
        {
            if (values.Current.Value is ImageSource or ImageBrush)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>邏輯樹中的所有節點，包含文字元素與行內容器中的元素。</summary>
    private static IEnumerable<object> Descendants(object node)
    {
        yield return node;
        if (node is not DependencyObject dependency)
        {
            yield break;
        }

        foreach (object child in LogicalTreeHelper.GetChildren(dependency))
        {
            foreach (object descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>每個文字區塊的文字（行內容器以它的內容代替），以換行分開。</summary>
    private static string Text(MarkdownView view)
    {
        var lines = new List<string>();
        foreach (TextBlock block in Descendants(view).OfType<TextBlock>().Where(block => block.Parent is not InlineUIContainer))
        {
            var text = new StringBuilder();
            Append(text, block.Inlines);
            lines.Add(text.ToString());
        }

        return string.Join("\n", lines);
    }

    private static void Append(StringBuilder text, IEnumerable inlines)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                case Run run:
                    text.Append(run.Text);
                    break;
                case LineBreak:
                    text.Append('|');
                    break;
                case Span span:
                    Append(text, span.Inlines);
                    break;
                case InlineUIContainer { Child: Button button }:
                    text.Append(button.Content);
                    break;
                case InlineUIContainer { Child: TextBlock label }:
                    text.Append(label.Text);
                    break;
            }
        }
    }

    private sealed class RecordingCommand : ICommand
    {
        public object? Parameter { get; private set; }

        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => Parameter = parameter;
    }
}
