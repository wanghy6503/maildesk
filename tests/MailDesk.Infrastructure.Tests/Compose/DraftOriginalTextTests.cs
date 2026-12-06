using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Conversion;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Conversion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Compose;

/// <summary>
/// 台灣繁體顯示開啟時，回覆與轉寄的主旨與引文仍然是原文：撰寫從原件與資料庫中的主旨取得內容，不經過顯示的轉換。
/// </summary>
public sealed class DraftOriginalTextTests : IAsyncDisposable
{
    private const string Subject = "软件更新";
    private const string SourceHtml = "<p>请下载新的软件</p>";

    private readonly ComposeFixture _fixture = new();
    private readonly DisplayConversionService _display = new(new MemorySettingsStore(), new FakeChineseConverter(), NullLogger<DisplayConversionService>.Instance);

    private static CancellationToken Token => ComposeFixture.Token;

    public async ValueTask DisposeAsync()
    {
        _display.Dispose();
        await _fixture.DisposeAsync();
    }

    [Theory]
    [InlineData(DraftKind.Reply, "Re: 软件更新")]
    [InlineData(DraftKind.ReplyAll, "Re: 软件更新")]
    [InlineData(DraftKind.Forward, "Fwd: 软件更新")]
    public async Task Replies_and_forwards_quote_the_original_text_while_the_display_is_converted(DraftKind kind, string expectedSubject)
    {
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        ComposeAccount account = await _fixture.AccountAsync();
        StoredMessage source = await _fixture.ReceivedAsync(account, SourceHtml, subject: Subject);

        // 顯示的主旨是轉換過的文字
        Assert.Equal("軟體更新", _display.ConvertText(Subject, _display.ModeFor(account.Id)));

        DraftCreateResult result = await _fixture.Service.CreateAsync(new DraftCreateRequest(kind, DraftFormat.Html) { Source = source.Id }, Token);
        DraftEditState state = (await _fixture.Service.GetAsync(result.Draft!.Value, Token))!;

        Assert.Equal(expectedSubject, state.Subject);
        Dictionary<string, string> quote = EditorDocument.Attributes(state.Document, "quote")!;
        Assert.Equal("请下载新的软件", quote["text"]);
        Assert.Contains("请下载新的软件", quote["html"], StringComparison.Ordinal);
        Assert.DoesNotContain("軟體", state.Document, StringComparison.Ordinal);
        Assert.Equal(Subject, _fixture.Scalar<string>("SELECT subject FROM message WHERE id = @id", new { id = source.Id.Value }));
    }
}
