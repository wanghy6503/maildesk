using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Rendering;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 執行中升級字典或引擎、改變保護詞之後，清單的短文字快取與內文的衍生內容快取都不使用舊的結果，
/// 而且重新轉換時交給引擎的一律是原文（同一個設定服務與同一個管線，不是重新建立的）。
/// </summary>
public sealed class ConversionCacheUpgradeTests : IDisposable
{
    private const string Html = "<p title=\"软件说明\">请下载软件</p><p>见 https://example.com/软件</p>";

    private readonly MailFixture _mail = new();
    private readonly FakeChineseConverter _converter = new();
    private readonly DisplayConversionService _display;
    private readonly string _contentDirectory = Path.Combine(Path.GetTempPath(), "MailDesk cache upgrade tests", Guid.NewGuid().ToString("N"));
    private readonly DerivedContentCache _cache;
    private readonly MessageRenderer _renderer;

    public ConversionCacheUpgradeTests()
    {
        _display = new DisplayConversionService(new MemorySettingsStore(), _converter, NullLogger<DisplayConversionService>.Instance);
        _cache = new DerivedContentCache(_mail.Storage, _mail.Storage, new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance), _mail.Time, NullLogger<DerivedContentCache>.Instance);
        _renderer = new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance, _converter, _display, _cache);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    [Theory]
    [InlineData("dictionary")]
    [InlineData("engine")]
    [InlineData("terms")]
    public void Short_text_is_converted_again_from_the_original_after_an_upgrade(string change)
    {
        Assert.Equal("請下載軟體", _display.ConvertText("请下载软件", ChineseConversionMode.TaiwanPhrases));
        _converter.ClearCalls();
        Assert.Equal("請下載軟體", _display.ConvertText("请下载软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Empty(_converter.Calls);

        Upgrade(change);
        Assert.Equal("請下載軟體", _display.ConvertText("请下载软件", ChineseConversionMode.TaiwanPhrases));

        Assert.Equal([("请下载软件", ChineseConversionMode.TaiwanPhrases)], _converter.Calls);
    }

    [Theory]
    [InlineData("dictionary")]
    [InlineData("engine")]
    [InlineData("terms")]
    public async Task Derived_content_from_before_an_upgrade_is_not_used_and_the_body_is_converted_again_from_the_original(string change)
    {
        MessageId message = await MessageAsync();
        RenderedMessage before = await RenderAsync(message);
        _converter.ClearCalls();
        Assert.Equal(before.FrameContent, (await RenderAsync(message)).FrameContent);
        Assert.Empty(_converter.Calls);

        Upgrade(change);
        RenderedMessage after = await RenderAsync(message);

        Assert.Equal(before.FrameContent, after.FrameContent);
        Assert.NotEmpty(_converter.Calls);
        Assert.All(_converter.Calls, call => Assert.Contains(call.Text, Html, StringComparison.Ordinal));
        Assert.Equal(2L, _mail.Scalar<long>("SELECT count(*) FROM derived_content"));
    }

    /// <summary>字典或引擎升級（引擎以新的版本重新可以使用），或保護詞改變（不影響這段文字的結果）。</summary>
    private void Upgrade(string change)
    {
        switch (change)
        {
            case "dictionary":
                _converter.DictionaryVersion = "dictionary-2";
                _converter.BecomeAvailable();
                break;
            case "engine":
                _converter.EngineVersion = "engine-2";
                _converter.BecomeAvailable();
                break;
            default:
                _display.SetProtectedTerms(["王小明"]);
                break;
        }

        _converter.ClearCalls();
    }

    private async Task<RenderedMessage> RenderAsync(MessageId message)
    {
        RenderedMessage rendered = await _renderer.RenderAsync(
            new MessageRenderRequest(message, [new BodyText("1", BodyTextFormat.Html, Html)], [], RenderingTesting.Context()) { Conversion = ChineseConversionMode.TaiwanPhrases },
            Token);
        await _cache.WhenIdleAsync();
        return rendered;
    }

    private async Task<MessageId> MessageAsync()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage stored = await _mail.WriteAsync(t =>
        {
            StoredMessage written = _mail.Store.WriteMessage(t, account, TestMail.Message("<upgrade@example.com>"));
            _mail.Store.UpsertPlacement(t, written.Id, inbox, 1, 1, PlacementFlagSet.None);
            return written;
        });
        return stored.Id;
    }
}
