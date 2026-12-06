using Dapper;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 內容管線與衍生內容快取：關閉時不碰引擎、輸出與沒有這項功能時相同；引擎無法使用時顯示原文；
/// 衍生內容只在鍵的每一項都相同時使用，一律由原文轉換；回收依最後使用的時間，且不刪除仍被參照的檔案。
/// </summary>
public sealed class DerivedContentTests : IDisposable
{
    private const string Html = "<p title=\"软件说明\">软件<b>更新</b></p><p>请访问 https://example.com/软件</p>";

    private readonly MailFixture _mail = new();
    private readonly FakeChineseConverter _converter = new();
    private readonly DisplayConversionService _display;
    private readonly string _contentDirectory = Path.Combine(Path.GetTempPath(), "MailDesk derived tests", Guid.NewGuid().ToString("N"));
    private readonly ContentStore _content;
    private readonly DerivedContentCache _cache;

    public DerivedContentTests()
    {
        _display = new DisplayConversionService(new MemorySettingsStore(), _converter, NullLogger<DisplayConversionService>.Instance);
        _content = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
        _cache = new DerivedContentCache(_mail.Storage, _mail.Storage, _content, _mail.Time, NullLogger<DerivedContentCache>.Instance);
    }

    public void Dispose()
    {
        _display.Dispose();
        _mail.Dispose();
        try
        {
            Directory.Delete(_contentDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public async Task With_conversion_off_the_output_is_identical_to_the_pipeline_without_the_feature_and_the_engine_is_never_loaded()
    {
        MessageId message = await MessageAsync();
        string[] samples = [Html, "<pre>软件</pre><p lang=\"ja\">软件</p>", "<p>Quarterly report</p>"];

        foreach (string sample in samples)
        {
            RenderedMessage plain = await new Renderer().RenderAsync(Request(message, sample));
            RenderedMessage withFeature = await CreateRenderer().RenderAsync(Request(message, sample), Token);
            MessageText text = await CreateRenderer().GetTextAsync(Request(message, sample), Token);

            Assert.Equal(plain.FrameContent, withFeature.FrameContent);
            Assert.False(withFeature.ConversionAvailable);
            Assert.Equal(text.Original, text.Displayed);
        }

        RenderedMessage textBody = await CreateRenderer().RenderAsync(Request(message, "软件", BodyTextFormat.PlainText), Token);
        Assert.Equal((await new Renderer().RenderAsync(Request(message, "软件", BodyTextFormat.PlainText))).FrameContent, textBody.FrameContent);

        await _cache.WhenIdleAsync();
        Assert.Equal(0, _converter.LoadAttempts);
        Assert.Empty(_converter.Calls);
        Assert.Equal(0, Rows());
    }

    [Fact]
    public async Task When_the_engine_is_unavailable_the_original_text_is_shown()
    {
        _converter.FailWith = ChineseConverterFailure.CreateFailed;
        MessageId message = await MessageAsync();

        RenderedMessage rendered = await CreateRenderer().RenderAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases), Token);

        Assert.Equal((await new Renderer().RenderAsync(Request(message, Html))).FrameContent, rendered.FrameContent);
        Assert.False(rendered.ConversionAvailable);
        await _cache.WhenIdleAsync();
        Assert.Equal(0, Rows());
    }

    [Fact]
    public async Task The_derived_content_is_used_when_the_same_message_opens_again_without_calling_the_engine()
    {
        MessageId message = await MessageAsync();
        RenderedMessage first = await CreateRenderer().RenderAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases), Token);
        await _cache.WhenIdleAsync();
        Assert.Equal(1, Rows());
        _converter.ClearCalls();

        // 新的管線沒有記憶體中的快取，只能從衍生內容取得
        RenderedMessage second = await CreateRenderer().RenderAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases), Token);

        Assert.Empty(_converter.Calls);
        Assert.Equal(first.FrameContent, second.FrameContent);
        Assert.Contains("title=\"軟體說明\"", second.FrameContent, StringComparison.Ordinal);
        Assert.True(second.ConversionApplied);
    }

    [Fact]
    public async Task Every_part_of_the_key_selects_different_derived_content()
    {
        MessageId message = await MessageAsync();
        MessageId other = await MessageAsync("<other@test>");
        await RenderAndSettleAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases));

        // 鍵相同：不呼叫引擎
        Assert.Equal(0, await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases)));

        // 模式、內文、郵件不同
        Assert.True(await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanCharacters)) > 0);
        Assert.True(await EngineCallsAsync(Request(message, Html + "<p>鼠标</p>", mode: ChineseConversionMode.TaiwanPhrases)) > 0);
        Assert.True(await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases) with { Untruncated = true }) > 0);
        Assert.True(await EngineCallsAsync(Request(other, Html, mode: ChineseConversionMode.TaiwanPhrases)) > 0);

        // 保護詞的版本不同
        _display.SetProtectedTerms(["张三"]);
        Assert.True(await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases)) > 0);

        // 引擎與字典的版本不同（例如升級之後）
        var upgraded = new FakeChineseConverter { EngineVersion = "engine-2" };
        Assert.True(await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases), upgraded) > 0);
        var newDictionary = new FakeChineseConverter { DictionaryVersion = "dictionary-2" };
        Assert.True(await EngineCallsAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases), newDictionary) > 0);
    }

    [Fact]
    public async Task The_pipeline_version_is_part_of_the_stored_key()
    {
        MessageId message = await MessageAsync();
        MessageRenderRequest request = Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases);
        await RenderAndSettleAsync(request);
        string body = MessageRenderer.BodyHash(request);
        var key = new DerivedContentKey(message, body, ChineseConversionMode.TaiwanPhrases, "engine-1", "dictionary-1", 0, MessageRenderer.PipelineVersion);

        Assert.NotNull(await _cache.TryReadAsync(key, Token));
        Assert.Null(await _cache.TryReadAsync(key with { PipelineVersion = MessageRenderer.PipelineVersion + 1 }, Token));
        Assert.Equal(MessageRenderer.PipelineVersion, _mail.Scalar<long>("SELECT pipeline_version FROM derived_content"));
    }

    [Fact]
    public async Task Conversion_always_starts_from_the_original_so_converting_twice_equals_converting_once()
    {
        MessageId message = await MessageAsync();
        MessageRenderRequest request = Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases);

        RenderedMessage fresh = await RenderAndSettleAsync(request);
        RenderedMessage fromDerived = await RenderAndSettleAsync(request);
        RenderedMessage again = await RenderAndSettleAsync(request with { ShowOriginal = true });
        RenderedMessage back = await RenderAndSettleAsync(request);

        Assert.Equal(fresh.FrameContent, fromDerived.FrameContent);
        Assert.Equal(fresh.FrameContent, back.FrameContent);
        Assert.False(again.ConversionApplied);

        // 交給引擎的每一段都是原文：沒有任何一段是已經轉換過的文字
        Assert.NotEmpty(_converter.Calls);
        Assert.All(_converter.Calls, call => Assert.True(call.Text.AsSpan().IndexOfAny("軟體說請訪") < 0, call.Text));
        Assert.All(_converter.Calls, call => Assert.Contains(call.Text, Html, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Converting_in_every_mode_never_changes_the_message_its_parts_or_the_original_content_file()
    {
        MessageId message = await MessageAsync();
        StoredContent original = await _content.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Html), Token);
        await _mail.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO message_part (message_id, section, content_type, role, size, content_hash, fetched_at) VALUES (@id, '1', 'text/html', 'body', @size, @hash, 0)",
            new { id = message.Value, size = original.Length, hash = original.Hash.Value },
            t.Transaction));
        string before = Snapshot(message);
        string originalPath = Path.Combine(_contentDirectory, original.Hash.Value[..2], original.Hash.Value);

        foreach (ChineseConversionMode mode in Enum.GetValues<ChineseConversionMode>())
        {
            MessageRenderRequest request = Request(message, Html, mode: mode);
            await RenderAndSettleAsync(request);
            await RenderAndSettleAsync(request with { PlainTextReading = true });
            await CreateRenderer().GetTextAsync(request, Token);
        }

        Assert.Equal(before, Snapshot(message));
        Assert.Equal(original.Hash.Value, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(originalPath))));
        Assert.Equal(2, Rows());
    }

    [Fact]
    public async Task A_missing_or_damaged_content_file_is_treated_as_no_derived_content()
    {
        MessageId message = await MessageAsync();
        MessageRenderRequest request = Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases);
        await RenderAndSettleAsync(request);
        string hash = _mail.Scalar<string>("SELECT content_hash FROM derived_content");
        File.WriteAllText(Path.Combine(_contentDirectory, hash[..2], hash), "{not json");
        _converter.ClearCalls();

        RenderedMessage rendered = await RenderAndSettleAsync(request);

        Assert.NotEmpty(_converter.Calls);
        Assert.Contains("軟體", rendered.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Derived_content_is_not_written_for_a_message_that_no_longer_exists()
    {
        await RenderAndSettleAsync(Request(new MessageId(987_654), Html, mode: ChineseConversionMode.TaiwanPhrases));

        Assert.Equal(0, Rows());
    }

    [Fact]
    public async Task Eviction_removes_derived_content_unused_for_thirty_days_and_deletes_only_unreferenced_files()
    {
        MessageId message = await MessageAsync();
        await RenderAndSettleAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases));
        _mail.Time.Advance(TimeSpan.FromDays(10));
        await RenderAndSettleAsync(Request(message, Html, mode: ChineseConversionMode.TaiwanCharacters));
        string recent = _mail.Scalar<string>("SELECT content_hash FROM derived_content WHERE mode = 'taiwanCharacters'");
        string old = _mail.Scalar<string>("SELECT content_hash FROM derived_content WHERE mode = 'taiwanPhrases'");
        _mail.Time.Advance(TimeSpan.FromDays(25));
        IContentReferenceSource[] sources = [new DerivedContentReferenceSource(), new MessagePartContentSource()];

        // 內容檔案區不刪除這次執行寫入的檔案，所以以下一次執行（新的內容檔案區實例）回收
        var nextRun = new DerivedContentCache(_mail.Storage, _mail.Storage, new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance), _mail.Time, NullLogger<DerivedContentCache>.Instance);
        DerivedContentEviction result = await nextRun.CollectAsync(sources, Token);

        Assert.Equal(1, result.Removed);
        Assert.Equal(1, Rows());
        Assert.True(File.Exists(Path.Combine(_contentDirectory, recent[..2], recent)));
        Assert.False(File.Exists(Path.Combine(_contentDirectory, old[..2], old)));
    }

    [Fact]
    public async Task Reading_derived_content_refreshes_its_last_used_time_at_most_once_an_hour()
    {
        MessageId message = await MessageAsync();
        MessageRenderRequest request = Request(message, Html, mode: ChineseConversionMode.TaiwanPhrases);
        await RenderAndSettleAsync(request);
        long written = _mail.Scalar<long>("SELECT last_used_at FROM derived_content");

        _mail.Time.Advance(TimeSpan.FromMinutes(30));
        await RenderAndSettleAsync(request);
        Assert.Equal(written, _mail.Scalar<long>("SELECT last_used_at FROM derived_content"));

        _mail.Time.Advance(TimeSpan.FromMinutes(31));
        await RenderAndSettleAsync(request);
        Assert.Equal(_mail.Time.Now.ToUnixTimeMilliseconds(), _mail.Scalar<long>("SELECT last_used_at FROM derived_content"));
    }

    private static MessageRenderRequest Request(MessageId message, string text, BodyTextFormat format = BodyTextFormat.Html, ChineseConversionMode mode = ChineseConversionMode.Off) =>
        new(message, [new BodyText("1", format, text)], [], Context()) { Conversion = mode };

    private MessageRenderer CreateRenderer(IChineseConverter? converter = null) =>
        new(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance, converter ?? _converter, _display, _cache);

    /// <summary>以新的管線（沒有記憶體中的快取）產生，並等待衍生內容的背景寫入完成。</summary>
    private async Task<RenderedMessage> RenderAndSettleAsync(MessageRenderRequest request, IChineseConverter? converter = null)
    {
        RenderedMessage rendered = await CreateRenderer(converter).RenderAsync(request, Token);
        await _cache.WhenIdleAsync();
        return rendered;
    }

    private async Task<int> EngineCallsAsync(MessageRenderRequest request, FakeChineseConverter? converter = null)
    {
        FakeChineseConverter engine = converter ?? _converter;
        engine.ClearCalls();
        await RenderAndSettleAsync(request, engine);
        return engine.Calls.Count;
    }

    private long Rows() => _mail.Scalar<long>("SELECT count(*) FROM derived_content");

    /// <summary>郵件與它的 MIME 部分的每一欄（含主旨與摘要），以文字表示。</summary>
    private string Snapshot(MessageId message)
    {
        IEnumerable<string> Dump(string sql) => _mail.Connection.Query(sql, new { id = message.Value })
            .Select(row => string.Join("|", ((IDictionary<string, object?>)row).Select(column => $"{column.Key}={column.Value}")));
        return string.Join("\n", Dump("SELECT * FROM message WHERE id = @id").Concat(Dump("SELECT * FROM message_part WHERE message_id = @id ORDER BY section")));
    }

    private async Task<MessageId> MessageAsync(string messageId = "<m@test>")
    {
        AccountId account = (await _mail.Connection.QueryAsync<long>("SELECT id FROM account")).Select(id => new AccountId(id)).FirstOrDefault();
        if (account == default)
        {
            account = await _mail.AddAccountAsync();
        }

        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage stored = await _mail.WriteAsync(t =>
        {
            StoredMessage written = _mail.Store.WriteMessage(t, account, TestMail.Message(messageId));
            _mail.Store.UpsertPlacement(t, written.Id, inbox, 1, Random.Shared.NextInt64(1, long.MaxValue), PlacementFlagSet.None);
            return written;
        });
        return stored.Id;
    }
}
