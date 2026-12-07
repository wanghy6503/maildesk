using MailDesk.Core.Ai.Compose;

namespace MailDesk.Core.Tests.Ai;

/// <summary>
/// 建議的差異比較：英文以詞、中日韓以字為單位；同一處的修改先刪除後加入；只以空白隔開的修改合併成一段。
/// 期望的結果以「=相同」「-刪除」「+加入」的段落表示，以 | 分隔。
/// </summary>
public sealed class AiTextDiffTests
{
    public static TheoryData<string, string, string> Cases() => new()
    {
        { "Hello world", "Hello there world", "=Hello |+there |=world" },
        { "The cat sat.", "The dog sat.", "=The |-cat|+dog|= sat." },
        { "the quick fox", "a slow fox", "-the quick|+a slow|= fox" },
        { "I don't know", "I do not know", "=I |-don't|+do not|= know" },
        { "It’s fine", "It is fine", "-It’s|+It is|= fine" },
        { "我們明天開會", "我們後天開會", "=我們|-明|+後|=天開會" },
        { "謝謝你的幫忙。", "非常謝謝你的幫忙！", "+非常|=謝謝你的幫忙|-。|+！" },
        { "請 review 這份 report", "請 check 這份 report", "=請 |-review|+check|= 這份 report" },
        { "會議改到 3 點", "會議改到 4 點", "=會議改到 |-3|+4|= 點" },
        { "下週三 meeting 取消", "下週四 meeting 照常", "=下週|-三|+四|= meeting |-取消|+照常" },
        { "ありがとう", "ありがとうございます", "=ありがとう|+ございます" },
        { "감사합니다", "고맙습니다", "-감사합|+고맙습|=니다" },
        { "第一行\n第二行", "第一行\n第三行", "=第一行\n第|-二|+三|=行" },
        { "Version 2.1 is out", "Version 2.2 is out", "=Version 2.|-1|+2|= is out" },
        { "相同 same", "相同 same", "=相同 same" },
        { string.Empty, "新的內容 new", "+新的內容 new" },
        { "刪掉我 delete", string.Empty, "-刪掉我 delete" },
        { string.Empty, string.Empty, "" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Words_and_cjk_characters_are_compared_as_units(string original, string suggestion, string expected)
    {
        IReadOnlyList<TextDiffSegment> segments = AiTextDiff.Compare(original, suggestion);

        Assert.Equal(expected, Describe(segments));
        AssertReconstructs(original, suggestion, segments);
    }

    [Theory]
    [InlineData("don't stop", new[] { "don't", " ", "stop" })]
    [InlineData("rock 'n' roll", new[] { "rock", " ", "'", "n", "'", " ", "roll" })]
    [InlineData("中文English混合", new[] { "中", "文", "English", "混", "合" })]
    [InlineData("a,b", new[] { "a", ",", "b" })]
    [InlineData("一\n\n二", new[] { "一", "\n", "\n", "二" })]
    [InlineData("tab\tand  spaces", new[] { "tab", "\t", "and", "  ", "spaces" })]
    [InlineData("𠀀𠀁", new[] { "𠀀", "𠀁" })]
    [InlineData("café", new[] { "café" })]
    public void The_text_is_cut_into_words_cjk_characters_spaces_line_breaks_and_symbols(string text, string[] expected) =>
        Assert.Equal(expected, AiTextDiff.Tokenize(text));

    [Fact]
    public void A_difference_too_large_to_align_is_listed_as_one_deletion_and_one_insertion()
    {
        string original = "x " + string.Join(' ', Enumerable.Range(0, 1250).Select(i => "a" + i));
        string suggestion = "x " + string.Join(' ', Enumerable.Range(0, 1250).Select(i => "b" + i));

        IReadOnlyList<TextDiffSegment> segments = AiTextDiff.Compare(original, suggestion);

        Assert.Equal([TextDiffKind.Unchanged, TextDiffKind.Deleted, TextDiffKind.Inserted], segments.Select(segment => segment.Kind));
        Assert.Equal("x ", segments[0].Text);
        AssertReconstructs(original, suggestion, segments);
    }

    [Fact]
    public void A_rewritten_paragraph_keeps_the_unchanged_parts_and_rebuilds_both_texts()
    {
        const string original = "您好，\n\n附件是第三季的 budget report，請在週五前回覆。\n\n謝謝";
        const string suggestion = "您好：\n\n附上第三季的 budget report，麻煩在週五之前回覆，謝謝。\n\n謝謝";

        IReadOnlyList<TextDiffSegment> segments = AiTextDiff.Compare(original, suggestion);

        AssertReconstructs(original, suggestion, segments);
        Assert.Contains(segments, segment => segment.Kind == TextDiffKind.Unchanged && segment.Text.Contains("budget report", StringComparison.Ordinal));
        Assert.DoesNotContain(segments, segment => segment.Text.Length == 0);
    }

    private static string Describe(IReadOnlyList<TextDiffSegment> segments) =>
        string.Join('|', segments.Select(segment => segment.Kind switch
        {
            TextDiffKind.Deleted => "-",
            TextDiffKind.Inserted => "+",
            _ => "=",
        } + segment.Text));

    /// <summary>相同與刪除的段落依序接起來是原文；相同與加入的段落依序接起來是建議。</summary>
    private static void AssertReconstructs(string original, string suggestion, IReadOnlyList<TextDiffSegment> segments)
    {
        Assert.Equal(original, string.Concat(segments.Where(s => s.Kind != TextDiffKind.Inserted).Select(s => s.Text)));
        Assert.Equal(suggestion, string.Concat(segments.Where(s => s.Kind != TextDiffKind.Deleted).Select(s => s.Text)));
    }
}
