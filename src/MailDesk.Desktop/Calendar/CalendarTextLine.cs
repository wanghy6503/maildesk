using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 事件中的一行文字（標題、時間或標示）：一行、不換行，放不下時以省略號結尾。
/// </summary>
/// <remarks>
/// 文字區塊在量測、排列與繪製時各排版一次文字；切換期間大小改變的事件很多（例如週與日檢視互換時一天的事件全部改變寬度），
/// 中日韓文字加上省略號的排版又特別慢，這是切換期間主要的成本。這個元素只在文字、字型或寬度改變時排版一次並保留結果，
/// 排列不做任何事，繪製時直接畫出保留的那一行。字型與前景色從上層繼承（與文字區塊相同），行高沒有設定時是字型本身的行高。
/// 輔助技術讀取的是事件按鈕的名稱（含標題、時間與標示），這個元素本身不出現在自動化樹中。
/// </remarks>
internal sealed class CalendarTextLine : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CalendarTextLine), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextDecorationsProperty = DependencyProperty.Register(
        nameof(TextDecorations), typeof(TextDecorationCollection), typeof(CalendarTextLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(
        nameof(LineHeight), typeof(double), typeof(CalendarTextLine), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(CalendarTextLine), Inherited(SystemFonts.MessageFontFamily));

    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(CalendarTextLine), Inherited(SystemFonts.MessageFontSize));

    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(CalendarTextLine), Inherited(FontWeights.Normal));

    public static readonly DependencyProperty FontStyleProperty = TextElement.FontStyleProperty.AddOwner(typeof(CalendarTextLine), Inherited(FontStyles.Normal));

    public static readonly DependencyProperty FontStretchProperty = TextElement.FontStretchProperty.AddOwner(typeof(CalendarTextLine), Inherited(FontStretches.Normal));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(CalendarTextLine), Inherited(Brushes.Black));

    // 寬度沒有限制時（議程）排版用的寬度
    private const double UnboundedWidth = 100_000;

    private static readonly Dictionary<TextFormattingMode, TextFormatter> Formatters = [];

    private TextLine? _full;
    private TextLine? _line;
    private double _formattedWidth = double.NaN;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public TextDecorationCollection? TextDecorations
    {
        get => (TextDecorationCollection?)GetValue(TextDecorationsProperty);
        set => SetValue(TextDecorationsProperty, value);
    }

    /// <summary>一行的高度；沒有設定（<see cref="double.NaN"/>）時是字型本身的行高。文字在這個高度中垂直置中。</summary>
    public double LineHeight
    {
        get => (double)GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public FontStyle FontStyle
    {
        get => (FontStyle)GetValue(FontStyleProperty);
        set => SetValue(FontStyleProperty, value);
    }

    public FontStretch FontStretch
    {
        get => (FontStretch)GetValue(FontStretchProperty);
        set => SetValue(FontStretchProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? UnboundedWidth : Math.Max(0, availableSize.Width);
        if (_line is null || _formattedWidth != width)
        {
            Format(width);
        }

        double height = double.IsNaN(LineHeight) ? _line?.Height ?? 0 : LineHeight;
        return new Size(_line is null ? 0 : Math.Min(_line.WidthIncludingTrailingWhitespace, width), height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_line is null)
        {
            return;
        }

        double top = double.IsNaN(LineHeight) ? 0 : (LineHeight - _line.Height) / 2;
        _line.Draw(drawingContext, new Point(0, top), InvertAxes.None);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // 影響排版結果的屬性改變時丟掉保留的那一行，下次量測重新排版
        if (e.Property == TextProperty || e.Property == TextDecorationsProperty || e.Property == FontFamilyProperty || e.Property == FontSizeProperty
            || e.Property == FontWeightProperty || e.Property == FontStyleProperty || e.Property == FontStretchProperty || e.Property == ForegroundProperty
            || e.Property == FlowDirectionProperty || e.Property == LanguageProperty)
        {
            Discard();
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Discard();
        InvalidateMeasure();
    }

    private static FrameworkPropertyMetadata Inherited(object defaultValue) =>
        new(defaultValue, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender);

    private void Format(double width)
    {
        Discard();
        _formattedWidth = width;
        string text = Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var run = new RunProperties(
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize,
            Foreground,
            TextDecorations,
            Language.GetSpecificCulture(),
            pixelsPerDip);
        var paragraph = new ParagraphProperties(FlowDirection, run);
        TextFormattingMode mode = TextOptions.GetTextFormattingMode(this);
        if (!Formatters.TryGetValue(mode, out TextFormatter? formatter))
        {
            Formatters[mode] = formatter = TextFormatter.Create(mode);
        }

        // 以實際的寬度排版（不換行）：超出寬度時才能收合成以省略號結尾的一行
        double paragraphWidth = Math.Max(1, width);
        _full = formatter.FormatLine(new Source(text, run, pixelsPerDip), 0, paragraphWidth, paragraph, null);
        _line = _full.HasOverflowed
            ? _full.Collapse(new TextTrailingCharacterEllipsis(paragraphWidth, run))
            : _full;
    }

    private void Discard()
    {
        if (!ReferenceEquals(_line, _full))
        {
            _line?.Dispose();
        }

        _full?.Dispose();
        _full = null;
        _line = null;
        _formattedWidth = double.NaN;
    }

    /// <summary>只有一段文字的來源。</summary>
    private sealed class Source : TextSource
    {
        private readonly string _text;
        private readonly TextRunProperties _run;

        public Source(string text, TextRunProperties run, double pixelsPerDip)
        {
            _text = text;
            _run = run;
            PixelsPerDip = pixelsPerDip;
        }

        public override TextRun GetTextRun(int textSourceCharacterIndex) =>
            textSourceCharacterIndex < _text.Length
                ? new TextCharacters(_text, textSourceCharacterIndex, _text.Length - textSourceCharacterIndex, _run)
                : new TextEndOfParagraph(1);

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit)
        {
            int length = Math.Min(textSourceCharacterIndexLimit, _text.Length);
            return new TextSpan<CultureSpecificCharacterBufferRange>(
                length,
                new CultureSpecificCharacterBufferRange(_run.CultureInfo, new CharacterBufferRange(_text, 0, length)));
        }

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int textSourceCharacterIndex) => textSourceCharacterIndex;
    }

    private sealed class RunProperties : TextRunProperties
    {
        public RunProperties(Typeface typeface, double size, Brush foreground, TextDecorationCollection? decorations, CultureInfo culture, double pixelsPerDip)
        {
            Typeface = typeface;
            FontRenderingEmSize = size;
            FontHintingEmSize = size;
            ForegroundBrush = foreground;
            TextDecorations = decorations!;
            CultureInfo = culture;
            PixelsPerDip = pixelsPerDip;
        }

        public override Typeface Typeface { get; }

        public override double FontRenderingEmSize { get; }

        public override double FontHintingEmSize { get; }

        public override TextDecorationCollection TextDecorations { get; }

        public override Brush ForegroundBrush { get; }

        public override Brush BackgroundBrush => null!;

        public override CultureInfo CultureInfo { get; }

        public override TextEffectCollection TextEffects => null!;
    }

    private sealed class ParagraphProperties(FlowDirection flowDirection, TextRunProperties run) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection { get; } = flowDirection;

        public override TextAlignment TextAlignment => TextAlignment.Left;

        public override double LineHeight => 0;

        public override bool FirstLineInParagraph => true;

        public override TextRunProperties DefaultTextRunProperties { get; } = run;

        public override TextWrapping TextWrapping => TextWrapping.NoWrap;

        public override TextMarkerProperties TextMarkerProperties => null!;

        public override double Indent => 0;
    }
}
