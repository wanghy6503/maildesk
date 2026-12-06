using MailDesk.Core.Conversion;

namespace MailDesk.Core.Tests.Conversion;

public sealed class ChineseTextProtectionTests
{
    // 替身引擎把交給它的每一段包在 « » 裡，結果因此直接顯示哪些文字被當成可轉換段
    [Theory]
    [InlineData("请访问 https://zh.example.org/wiki/软件 获取", "«请访问 »https://zh.example.org/wiki/软件« 获取»")]
    [InlineData("网址 www.example.com/发展/规划 打不开", "«网址 »www.example.com/发展/规划« 打不开»")]
    [InlineData("见 https://example.com/软件。", "«见 »https://example.com/软件«。»")]
    [InlineData("参考 (https://example.com/a_(b)) 链接", "«参考 (»https://example.com/a_(b)«) 链接»")]
    // 與閱讀區的自動連結相同：緊接在中文字後面的網址不算網址
    [InlineData("访问https://example.com/软件", "«访问https://example.com/软件»")]
    [InlineData("请发到 user01@example.com，谢谢", "«请发到 »user01@example.com«，谢谢»")]
    [InlineData("请把像素发到user01@docs.example.net", "«请把像素发到»user01@docs.example.net")]
    [InlineData("邮箱 王小明@example.com 不是合法的地址", "«邮箱 王小明@example.com 不是合法的地址»")]
    public void Urls_and_email_addresses_are_not_converted(string text, string expected) =>
        Assert.Equal(expected, Convert(text));

    [Theory]
    [InlineData(@"文件路径是 C:\Users\测试用户\文档\报告.docx。", @"«文件路径是 »C:\Users\测试用户\文档\报告.docx«。»")]
    [InlineData(@"路径是C:\用户\文档", @"«路径是»C:\用户\文档")]
    [InlineData("配置在 D:/项目/设置.json 里", "«配置在 »D:/项目/设置.json« 里»")]
    [InlineData(@"共享在 \\fileserver\共享\资料 里", @"«共享在 »\\fileserver\共享\资料« 里»")]
    [InlineData("请检查 /home/user/下载/数据.csv 是否存在。", "«请检查 »/home/user/下载/数据.csv« 是否存在。»")]
    [InlineData("路径：/srv/数据/备份", "«路径：»/srv/数据/备份")]
    [InlineData("笔记在 ~/文档/笔记.txt", "«笔记在 »~/文档/笔记.txt")]
    [InlineData("运行 ./脚本/发布.sh 和 ../上级/文件", "«运行 »./脚本/发布.sh« 和 »../上级/文件")]
    // 中文的斜線用法、只有一段的路徑、分數與日期都不是路徑
    [InlineData("上/下/左/右", "«上/下/左/右»")]
    [InlineData("选项 /发 不是路径", "«选项 /发 不是路径»")]
    [InlineData("比例 1/2/3 和日期 2026/12/06", "«比例 1/2/3 和日期 2026/12/06»")]
    [InlineData("比分是 3:2", "«比分是 3:2»")]
    public void File_paths_are_not_converted(string text, string expected) =>
        Assert.Equal(expected, Convert(text));

    [Theory]
    [InlineData("这是日文：ありがとうございます", "这是日文：ありがとうございます")]
    [InlineData("软件\nソフトウェア", "软件\nソフトウェア")]
    [InlineData("软件很好\n\nソフトウェアの説明\n\n发展", "«软件很好\n\n»ソフトウェアの説明«\n\n发展»")]
    [InlineData("软件很好\r\n \r\nカタカナ", "«软件很好\r\n \r\n»カタカナ")]
    [InlineData("ｿﾌﾄ软件", "ｿﾌﾄ软件")]
    // 片假名的中點也出現在中文的譯名中，單獨出現不算日文
    [InlineData("约翰・史密斯", "«约翰・史密斯»")]
    public void Paragraphs_with_japanese_kana_are_not_converted(string text, string expected) =>
        Assert.Equal(expected, Convert(text));

    [Theory]
    [InlineData(new[] { "微软", "微软雅黑" }, "微软雅黑字体", "微软雅黑«字体»")]
    [InlineData(new[] { "张三" }, "张三发来的软件", "张三«发来的软件»")]
    // 由左而右比對；跨越保護段邊界的詞彙（开发、展览）不會被整體轉換
    [InlineData(new[] { "发展" }, "开发展览", "«开»发展«览»")]
    [InlineData(new[] { "张三", "李四" }, "张三李四来了", "张三李四«来了»")]
    // 以原文比對，區分大小寫
    [InlineData(new[] { "OpenCC" }, "opencc软件", "«opencc软件»")]
    [InlineData(new[] { " 张三 " }, "张三来了", "张三«来了»")]
    [InlineData(new[] { "软件" }, "https://example.com/软件 和软件", "https://example.com/软件« 和»软件")]
    public void Protected_terms_are_matched_on_the_original_text_longest_first(string[] terms, string text, string expected) =>
        Assert.Equal(expected, Convert(text, new ProtectedTermSet(terms)));

    [Fact]
    public void Blank_and_duplicate_terms_are_ignored()
    {
        var terms = new ProtectedTermSet(["", "  ", null, "张三", "张三", " 张三"]);

        Assert.Equal(1, terms.Count);
        Assert.Equal(0, ProtectedTermSet.Empty.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("软件")]
    [InlineData("请访问 https://example.com/软件 和 user@example.org，路径 C:\\a\\b。\n\nありがとう\n\n完")]
    [InlineData("张三李四https://example.com")]
    public void Segments_cover_the_whole_text_in_order_and_alternate_between_kinds(string text)
    {
        IReadOnlyList<TextSegment> segments = ChineseTextProtection.Split(text, new ProtectedTermSet(["张三", "李四"]));

        int position = 0;
        for (int index = 0; index < segments.Count; index++)
        {
            Assert.Equal(position, segments[index].Start);
            Assert.True(segments[index].Length > 0);
            if (index > 0)
            {
                Assert.NotEqual(segments[index - 1].IsProtected, segments[index].IsProtected);
            }

            position += segments[index].Length;
        }

        Assert.Equal(text.Length, position);
    }

    [Fact]
    public void Off_returns_the_original_without_calling_the_engine()
    {
        var engine = new BracketingConverter();

        ChineseConversionResult result = engine.ConvertProtected("软件 https://example.com", ChineseConversionMode.Off, ProtectedTermSet.Empty);

        Assert.Equal(new ChineseConversionResult("软件 https://example.com", Converted: false), result);
        Assert.Empty(engine.Calls);
    }

    [Fact]
    public void Text_without_protected_parts_is_converted_in_one_call()
    {
        var engine = new BracketingConverter();

        ChineseConversionResult result = engine.ConvertProtected("软件\n\n发展", ChineseConversionMode.TaiwanPhrases, ProtectedTermSet.Empty);

        Assert.Equal(new ChineseConversionResult("«软件\n\n发展»", Converted: true), result);
        Assert.Equal(["软件\n\n发展"], engine.Calls);
    }

    [Fact]
    public void Each_convertible_segment_is_converted_separately_with_the_requested_mode()
    {
        var engine = new BracketingConverter();

        engine.ConvertProtected("软件 user@example.com 发展", ChineseConversionMode.TaiwanCharacters, ProtectedTermSet.Empty);

        Assert.Equal(["软件 ", " 发展"], engine.Calls);
        Assert.All(engine.Modes, mode => Assert.Equal(ChineseConversionMode.TaiwanCharacters, mode));
    }

    [Fact]
    public void Text_that_is_entirely_protected_is_returned_as_converted_without_calling_the_engine()
    {
        var engine = new BracketingConverter();

        ChineseConversionResult result = engine.ConvertProtected("ありがとう", ChineseConversionMode.TaiwanPhrases, ProtectedTermSet.Empty);

        Assert.Equal(new ChineseConversionResult("ありがとう", Converted: true), result);
        Assert.Empty(engine.Calls);
    }

    [Fact]
    public void A_failed_segment_returns_the_whole_original_text()
    {
        var engine = new BracketingConverter { FailOn = "发展" };

        ChineseConversionResult result = engine.ConvertProtected("软件 user@example.com 发展", ChineseConversionMode.TaiwanPhrases, ProtectedTermSet.Empty);

        Assert.Equal(new ChineseConversionResult("软件 user@example.com 发展", Converted: false), result);
    }

    [Theory]
    [InlineData("ひらがな", true)]
    [InlineData("カタカナ", true)]
    [InlineData("ｶﾀｶﾅ", true)]
    [InlineData("ー", true)]
    [InlineData("\U0001B001", true)]
    [InlineData("漢字だけ", true)]
    [InlineData("漢字", false)]
    [InlineData("・", false)]
    [InlineData("한국어", false)]
    [InlineData("", false)]
    public void Kana_detection_covers_hiragana_katakana_and_halfwidth_forms_but_not_the_middle_dot(string text, bool expected) =>
        Assert.Equal(expected, ChineseTextProtection.ContainsKana(text));

    private static string Convert(string text, ProtectedTermSet? terms = null) =>
        new BracketingConverter().ConvertProtected(text, ChineseConversionMode.TaiwanPhrases, terms ?? ProtectedTermSet.Empty).Text;

    /// <summary>把每一段包在 « » 裡的替身引擎，並記下收到的每一段與模式。</summary>
    private sealed class BracketingConverter : IChineseConverter
    {
        public List<string> Calls { get; } = [];

        public List<ChineseConversionMode> Modes { get; } = [];

        public string? FailOn { get; init; }

        public ChineseConverterStatus Status { get; } = new() { State = ChineseConverterState.Available };

        public event EventHandler? StatusChanged
        {
            add { }
            remove { }
        }

        public ChineseConversionResult Convert(string text, ChineseConversionMode mode)
        {
            Calls.Add(text);
            Modes.Add(mode);
            return text.Contains(FailOn ?? "\uFFFF", StringComparison.Ordinal)
                ? new ChineseConversionResult(text, Converted: false)
                : new ChineseConversionResult($"«{text}»", Converted: true);
        }

        public Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken) => Task.FromResult(Status);

        public Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken) => Task.FromResult(Status);
    }
}
