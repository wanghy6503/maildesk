using System.Text;
using MailDesk.Core.Conversion;
using MailDesk.Infrastructure.Conversion;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>同一個測試類別共用的安裝與轉換器。</summary>
public sealed class OpenCcConverterFixture : IDisposable
{
    private readonly OpenCcInstallation _installation = OpenCcInstallation.Create();

    public OpenCcConverterFixture() => Converter = _installation.CreateConverter();

    internal OpenCcChineseConverter Converter { get; }

    public void Dispose()
    {
        Converter.Dispose();
        _installation.Dispose();
    }
}

public sealed class OpenCcConversionTests(OpenCcConverterFixture fixture) : IClassFixture<OpenCcConverterFixture>
{
    private readonly OpenCcChineseConverter _converter = fixture.Converter;

    [Theory]
    [InlineData(ChineseConversionMode.TaiwanCharacters, "expected-s2tw.txt")]
    [InlineData(ChineseConversionMode.TaiwanPhrases, "expected-s2twp.txt")]
    public void Every_corpus_line_matches_the_official_command_line_tool(ChineseConversionMode mode, string expectedFile)
    {
        string[] corpus = OpenCcTesting.ReadLines("corpus.txt");
        string[] expected = OpenCcTesting.ReadLines(expectedFile);
        Assert.Equal(2572, corpus.Length);
        Assert.Equal(corpus.Length, expected.Length);

        var mismatches = new List<string>();
        for (int line = 0; line < corpus.Length; line++)
        {
            ChineseConversionResult result = _converter.Convert(corpus[line], mode);
            if (!result.Converted || result.Text != expected[line])
            {
                mismatches.Add($"{line + 1}: {result.Text} <> {expected[line]}");
            }
        }

        Assert.True(mismatches.Count == 0, $"{mismatches.Count} line(s) differ:\n" + string.Join('\n', mismatches.Take(20)));
    }

    [Theory]
    [InlineData(ChineseConversionMode.TaiwanCharacters, "expected-s2tw.txt")]
    [InlineData(ChineseConversionMode.TaiwanPhrases, "expected-s2twp.txt")]
    public void The_whole_corpus_as_one_text_over_64_KB_is_split_at_line_breaks_without_changing_the_result(ChineseConversionMode mode, string expectedFile)
    {
        string corpus = File.ReadAllText(OpenCcTesting.GoldenPath("corpus.txt"));
        Assert.True(Encoding.UTF8.GetByteCount(corpus) > 2 * OpenCcChineseConverter.MaxChunkBytes);

        ChineseConversionResult result = _converter.Convert(corpus, mode);

        Assert.True(result.Converted);
        Assert.Equal(File.ReadAllText(OpenCcTesting.GoldenPath(expectedFile)), result.Text);
    }

    [Fact]
    public void A_paragraph_over_64_KB_without_line_breaks_is_split_at_a_character_boundary()
    {
        // 每個單位 5 個字、15 個位元組；64 KB 的上限剛好切在單位之間，詞彙不會被切開
        const string Unit = "开发软件。";
        string expectedUnit = _converter.Convert(Unit, ChineseConversionMode.TaiwanPhrases).Text;
        Assert.Equal("開發軟體。", expectedUnit);

        ChineseConversionResult result = _converter.Convert(string.Concat(Enumerable.Repeat(Unit, 10_000)), ChineseConversionMode.TaiwanPhrases);

        Assert.True(result.Converted);
        Assert.Equal(string.Concat(Enumerable.Repeat(expectedUnit, 10_000)), result.Text);
    }

    [Fact]
    public void Splitting_a_long_paragraph_never_separates_a_surrogate_pair()
    {
        // 前面多一個 ASCII 字元，讓 64 KB 的上限落在一個代理字組的中間
        string text = "a" + string.Concat(Enumerable.Repeat("\U0002B5AF", 20_000));

        ChineseConversionResult result = _converter.Convert(text, ChineseConversionMode.TaiwanCharacters);

        Assert.True(result.Converted);
        Assert.Equal("a" + new string('頫', 20_000), result.Text);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("发展\0后来", "發展後來")]
    [InlineData("\0", "")]
    [InlineData("赵孟\U0002B5AF的书法", "趙孟頫的書法")]
    [InlineData("é 👩‍💻 🇹🇼 头发", "é 👩‍💻 🇹🇼 頭髮")]
    [InlineData("Hello, world!", "Hello, world!")]
    public void Boundary_inputs_are_converted_without_failing(string text, string expected)
    {
        ChineseConversionResult result = _converter.Convert(text, ChineseConversionMode.TaiwanCharacters);

        Assert.Equal(new ChineseConversionResult(expected, Converted: true), result);
    }

    [Fact]
    public void A_lone_surrogate_becomes_a_replacement_character()
    {
        // 屬性的字串引數無法保存單獨的代理字元，所以在這裡組出輸入
        string text = new string((char)0xD800, 1) + "发展";

        ChineseConversionResult result = _converter.Convert(text, ChineseConversionMode.TaiwanCharacters);

        Assert.Equal(new ChineseConversionResult("�發展", Converted: true), result);
    }

    [Fact]
    public void The_two_modes_differ_only_in_taiwan_phrases()
    {
        Assert.Equal("軟件", _converter.Convert("软件", ChineseConversionMode.TaiwanCharacters).Text);
        Assert.Equal("軟體", _converter.Convert("软件", ChineseConversionMode.TaiwanPhrases).Text);
    }

    [Fact]
    public async Task Eight_threads_converting_at_the_same_time_get_the_same_results()
    {
        string[] corpus = OpenCcTesting.ReadLines("corpus.txt");
        string[] expected = OpenCcTesting.ReadLines("expected-s2twp.txt");
        int mismatches = 0;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Factory.StartNew(
            () =>
            {
                for (int round = 0; round < 3; round++)
                {
                    for (int line = 0; line < corpus.Length; line++)
                    {
                        // 每個執行緒從不同的位置開始，讓同一時間轉換的句子不同
                        int index = (line + (thread * 311)) % corpus.Length;
                        ChineseConversionResult result = _converter.Convert(corpus[index], ChineseConversionMode.TaiwanPhrases);
                        if (!result.Converted || result.Text != expected[index])
                        {
                            Interlocked.Increment(ref mismatches);
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Equal(0, mismatches);
    }

    [Fact]
    public void Protected_conversion_keeps_urls_and_terms_with_the_real_engine()
    {
        ChineseConversionResult result = _converter.ConvertProtected(
            "维基页面 https://zh.example.org/wiki/软件 里有张伟写的软件介绍",
            ChineseConversionMode.TaiwanPhrases,
            new ProtectedTermSet(["张伟"]));

        Assert.Equal(new ChineseConversionResult("維基頁面 https://zh.example.org/wiki/软件 裡有张伟寫的軟體介紹", Converted: true), result);
    }
}
