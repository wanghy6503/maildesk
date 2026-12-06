using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Markdown;

/// <summary>呼叫端對一個來源引用的解析：標籤的文字、是否有效，以及按下時交給命令的參數。</summary>
/// <param name="Label">標籤上的文字（例如 <c>m1</c>）。</param>
/// <param name="IsValid">有效的引用顯示為可以按下的標籤；無效的引用顯示為標示無效、不能按下的標籤。</param>
/// <param name="Parameter">按下時交給 <see cref="MarkdownView.CitationCommand"/> 的參數；<see langword="null"/> 時是引用的原文。</param>
public sealed record MarkdownCitationTag(string Label, bool IsValid, object? Parameter = null)
{
    /// <summary>工具提示與輔助技術的說明（例如寄件者與時間）；無效的引用沒有指定時是「無效的引用」。</summary>
    public string? Description { get; init; }
}

/// <summary>
/// 以 WPF 元素呈現受限的 Markdown（<see cref="RestrictedMarkdown"/>），給模型的輸出這類不可信的文字使用；
/// 閱讀助手、撰寫助手與「詢問信箱」共用。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>段落、標題（粗體）、清單、引文、程式碼與分隔線各以文字元素呈現；不使用 <see cref="Hyperlink"/>、圖片或任何會載入外部資源的元素。</item>
/// <item>連結顯示為「文字 (網址)」，不能點擊開啟；右鍵選單的「複製網址」把網址放到剪貼簿（<see cref="CopyAddressCommand"/>）。</item>
/// <item>圖片只顯示替代文字，沒有替代文字時顯示「圖片」的佔位文字；位址在解析時就已丟棄。</item>
/// <item>內嵌的 HTML 以文字顯示。</item>
/// <item>
/// 設定 <see cref="CitationPattern"/> 與 <see cref="CitationResolver"/> 時，文字中的來源引用以標籤呈現：有效的是可以用鍵盤到達的按鈕，
/// 按下時以 <see cref="MarkdownCitationTag.Parameter"/> 執行 <see cref="CitationCommand"/>；無效的標示為無效、不能按下。
/// 解析器傳回 <see langword="null"/> 的引用以原文顯示。
/// </item>
/// </list>
/// 任何屬性改變時整份重新產生；內容很長時呼叫端應節制更新的頻率。只能在介面執行緒上使用。
/// </remarks>
public class MarkdownView : ContentControl
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata(null, OnRenderPropertyChanged));

    public static readonly DependencyProperty CitationPatternProperty = DependencyProperty.Register(
        nameof(CitationPattern), typeof(Regex), typeof(MarkdownView), new PropertyMetadata(null, OnRenderPropertyChanged));

    public static readonly DependencyProperty CitationResolverProperty = DependencyProperty.Register(
        nameof(CitationResolver), typeof(Func<string, MarkdownCitationTag?>), typeof(MarkdownView), new PropertyMetadata(null, OnRenderPropertyChanged));

    public static readonly DependencyProperty CitationCommandProperty = DependencyProperty.Register(
        nameof(CitationCommand), typeof(ICommand), typeof(MarkdownView), new PropertyMetadata(null, OnRenderPropertyChanged));

    private Style? _tagStyle;

    static MarkdownView()
    {
        FocusableProperty.OverrideMetadata(typeof(MarkdownView), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(MarkdownView), new FrameworkPropertyMetadata(false));
    }

    /// <summary>把連結的網址放到剪貼簿的命令；參數是網址的文字。剪貼簿被其他程式占用時不做任何事。</summary>
    public static ICommand CopyAddressCommand { get; } = new CopyTextCommand();

    /// <summary>受限 Markdown 的文字。</summary>
    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>來源引用的樣式（見 <see cref="RestrictedMarkdown.Parse"/>）；<see langword="null"/> 時不辨識引用。</summary>
    public Regex? CitationPattern
    {
        get => (Regex?)GetValue(CitationPatternProperty);
        set => SetValue(CitationPatternProperty, value);
    }

    /// <summary>把引用的原文解析成標籤；<see langword="null"/> 時引用以原文顯示。</summary>
    public Func<string, MarkdownCitationTag?>? CitationResolver
    {
        get => (Func<string, MarkdownCitationTag?>?)GetValue(CitationResolverProperty);
        set => SetValue(CitationResolverProperty, value);
    }

    /// <summary>按下有效的引用時執行，參數是 <see cref="MarkdownCitationTag.Parameter"/>。</summary>
    public ICommand? CitationCommand
    {
        get => (ICommand?)GetValue(CitationCommandProperty);
        set => SetValue(CitationCommandProperty, value);
    }

    private static void OnRenderPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MarkdownView)d).Render();

    private void Render()
    {
        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse(Markdown, CitationPattern);
        Content = blocks.Count == 0 ? null : Blocks(blocks);
    }

    private StackPanel Blocks(IReadOnlyList<MarkdownBlock> blocks)
    {
        var panel = new StackPanel();
        double gap = Space("Md.Space.8");
        for (int index = 0; index < blocks.Count; index++)
        {
            FrameworkElement element = Block(blocks[index]);
            element.Margin = new Thickness(0, index == 0 ? 0 : gap, 0, 0);
            panel.Children.Add(element);
        }

        return panel;
    }

    private FrameworkElement Block(MarkdownBlock block)
    {
        switch (block)
        {
            case MarkdownParagraph paragraph:
                return Text(paragraph.Inlines, "Md.Text.Body");
            case MarkdownHeading heading:
                TextBlock title = Text(heading.Inlines, "Md.Text.BodyStrong");
                AutomationProperties.SetHeadingLevel(title, heading.Level switch
                {
                    1 => AutomationHeadingLevel.Level1,
                    2 => AutomationHeadingLevel.Level2,
                    3 => AutomationHeadingLevel.Level3,
                    4 => AutomationHeadingLevel.Level4,
                    5 => AutomationHeadingLevel.Level5,
                    _ => AutomationHeadingLevel.Level6,
                });
                return title;
            case MarkdownList list:
                return List(list);
            case MarkdownCodeBlock code:
                var codeText = new TextBlock { Text = code.Code, TextWrapping = TextWrapping.Wrap };
                codeText.SetResourceReference(StyleProperty, "Md.Text.BodySmall");
                codeText.SetResourceReference(TextBlock.FontFamilyProperty, "Md.Font.Family.Mono");
                codeText.SetResourceReference(TextBlock.ForegroundProperty, "Md.Brush.Text.Primary");
                var codeBox = new Border { Child = codeText, Padding = new Thickness(Space("Md.Space.8")) };
                codeBox.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Surface.Subtle");
                codeBox.SetResourceReference(Border.CornerRadiusProperty, "Md.Radius.Small");
                return codeBox;
            case MarkdownQuote quote:
                var quoteBox = new Border
                {
                    Child = Blocks(quote.Blocks),
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(Space("Md.Space.8"), 0, 0, 0),
                };
                quoteBox.SetResourceReference(Border.BorderBrushProperty, "Md.Brush.Border.Default");
                return quoteBox;
            default:
                var rule = new Border { Height = 1 };
                rule.SetResourceReference(Border.BackgroundProperty, "Md.Brush.Border.Subtle");
                return rule;
        }
    }

    private Grid List(MarkdownList list)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        double gap = Space("Md.Space.4");
        for (int index = 0; index < list.Items.Count; index++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string marker = list.IsOrdered
                ? (list.Start + index).ToString(CultureInfo.CurrentCulture) + "."
                : "•";
            var bullet = new TextBlock { Text = marker, Margin = new Thickness(0, index == 0 ? 0 : gap, Space("Md.Space.8"), 0) };
            bullet.SetResourceReference(StyleProperty, "Md.Text.Body");
            bullet.SetResourceReference(TextBlock.ForegroundProperty, "Md.Brush.Text.Secondary");
            Grid.SetRow(bullet, index);
            grid.Children.Add(bullet);

            StackPanel content = Blocks(list.Items[index].Blocks);
            content.Margin = new Thickness(0, index == 0 ? 0 : gap, 0, 0);
            Grid.SetRow(content, index);
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
        }

        return grid;
    }

    private TextBlock Text(IReadOnlyList<MarkdownInline> inlines, string style)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(StyleProperty, style);
        text.SetResourceReference(TextBlock.ForegroundProperty, "Md.Brush.Text.Primary");
        Add(text.Inlines, inlines);
        return text;
    }

    private void Add(InlineCollection target, IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (MarkdownInline inline in inlines)
        {
            target.Add(Inline(inline));
        }
    }

    private Inline Inline(MarkdownInline inline)
    {
        switch (inline)
        {
            case MarkdownTextRun run:
                return new Run(run.Text);
            case MarkdownStrong strong:
                var bold = new Bold();
                Add(bold.Inlines, strong.Inlines);
                return bold;
            case MarkdownEmphasis emphasis:
                var italic = new Italic();
                Add(italic.Inlines, emphasis.Inlines);
                return italic;
            case MarkdownCode code:
                var codeRun = new Run(code.Text);
                codeRun.SetResourceReference(TextElement.FontFamilyProperty, "Md.Font.Family.Mono");
                codeRun.SetResourceReference(TextElement.BackgroundProperty, "Md.Brush.Surface.Subtle");
                return codeRun;
            case MarkdownLink link:
                return Link(link);
            case MarkdownImage image:
                var alt = new Run(image.AltText.Length > 0 ? image.AltText : MarkdownStrings.Image) { FontStyle = FontStyles.Italic };
                alt.SetResourceReference(TextElement.ForegroundProperty, "Md.Brush.Text.Secondary");
                return alt;
            case MarkdownCitationRun citation:
                return Citation(citation.Token);
            default:
                return new LineBreak();
        }
    }

    /// <summary>連結的文字加上網址的文字；不是超連結，右鍵選單可以複製網址。</summary>
    private Span Link(MarkdownLink link)
    {
        var span = new Span();
        Add(span.Inlines, link.Inlines);
        string address = link.Address.Trim();
        if (address.Length == 0)
        {
            return span;
        }

        if (!string.Equals(RestrictedMarkdown.PlainText(link.Inlines).Trim(), address, StringComparison.Ordinal))
        {
            var shown = new Run(" (" + address + ")");
            shown.SetResourceReference(TextElement.ForegroundProperty, "Md.Brush.Text.Secondary");
            span.Inlines.Add(shown);
        }

        span.ToolTip = address;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = MarkdownStrings.CopyAddress, Command = CopyAddressCommand, CommandParameter = address });
        span.ContextMenu = menu;
        return span;
    }

    private Inline Citation(string token)
    {
        if (CitationResolver?.Invoke(token) is not { } tag)
        {
            return new Run(token);
        }

        FrameworkElement element;
        if (tag.IsValid)
        {
            var button = new Button
            {
                Content = tag.Label,
                Command = CitationCommand,
                CommandParameter = tag.Parameter ?? token,
                Style = TagStyle(),
            };
            if (tag.Description is { Length: > 0 } description)
            {
                button.ToolTip = description;
                AutomationProperties.SetHelpText(button, description);
            }

            AutomationProperties.SetName(button, tag.Label);
            element = button;
        }
        else
        {
            string description = tag.Description ?? MarkdownStrings.InvalidCitation;
            var label = new TextBlock { Text = tag.Label, TextDecorations = TextDecorations.Strikethrough, ToolTip = description };
            label.SetResourceReference(StyleProperty, "Md.Text.Caption");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Md.Brush.Status.Danger.Text");
            AutomationProperties.SetName(label, tag.Label);
            AutomationProperties.SetHelpText(label, description);
            element = label;
        }

        element.Margin = new Thickness(Space("Md.Space.2"), 0, Space("Md.Space.2"), 0);
        return new InlineUIContainer(element) { BaselineAlignment = BaselineAlignment.Center };
    }

    /// <summary>引用標籤的按鈕樣式：以隱約按鈕為基礎、緊湊的高度與說明文字的字級，背景是強調色的淡色。</summary>
    private Style TagStyle()
    {
        if (_tagStyle is not null)
        {
            return _tagStyle;
        }

        var style = new Style(typeof(Button), TryFindResource("Md.Button.Subtle") as Style);
        style.Setters.Add(new Setter(MinHeightProperty, 0d));
        style.Setters.Add(new Setter(MinWidthProperty, 0d));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(Space("Md.Space.4"), 0, Space("Md.Space.4"), 0)));
        style.Setters.Add(new Setter(FontSizeProperty, new DynamicResourceExtension("Md.Font.Caption.Size")));
        style.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("Md.Brush.Accent.Subtle")));
        style.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("Md.Brush.Accent.Text")));
        _tagStyle = style;
        return style;
    }

    private double Space(string key) => TryFindResource(key) is double value ? value : 0;

    private sealed class CopyTextCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => parameter is string { Length: > 0 };

        public void Execute(object? parameter)
        {
            if (parameter is not string { Length: > 0 } text)
            {
                return;
            }

            try
            {
                Clipboard.SetText(text);
            }
            catch (ExternalException)
            {
                // 剪貼簿被其他程式占用：使用者可以再試一次
            }
        }
    }
}
