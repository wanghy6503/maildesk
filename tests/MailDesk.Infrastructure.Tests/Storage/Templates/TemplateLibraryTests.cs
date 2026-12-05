using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Infrastructure.Storage.Templates;
using MailDesk.Infrastructure.Tests.Compose;

namespace MailDesk.Infrastructure.Tests.Storage.Templates;

/// <summary>範本的保存（範本變數的辨識）、刪除、圖片，以及插入時圖片複製成草稿的內嵌附件。</summary>
public sealed class TemplateLibraryTests : IAsyncDisposable
{
    private const string Document = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Dear {{Name}},"}]}]}""";

    private readonly ComposeFixture _fixture = new();
    private readonly StorageTemplateLibrary _library;
    private int _changed;

    public TemplateLibraryTests()
    {
        _library = new StorageTemplateLibrary(_fixture.Storage, _fixture.Storage, _fixture.Content, _fixture.Feed, _fixture.Time);
        _library.Changed += (_, _) => _changed++;
    }

    private static CancellationToken Token => ComposeFixture.Token;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task A_template_is_saved_with_its_variables_as_nodes_listed_updated_and_deleted()
    {
        TemplateId id = await _library.CreateAsync(new TemplateEdit(" Weekly ", " Weekly report ", Document, "<div>Dear {{Name}},</div>", "Dear {{Name}},"), Token);

        TemplateSummary summary = Assert.Single(await _library.ListAsync(Token));
        Assert.Equal((id, "Weekly", "Weekly report"), (summary.Id, summary.Name, summary.Subject));
        TemplateDetails details = (await _library.GetAsync(id, Token))!;
        Assert.Equal(["Name"], TemplateDocument.VariableNames(details.Document));
        Assert.Contains("templateVariable", details.Document, StringComparison.Ordinal);

        Assert.True(await _library.UpdateAsync(id, new TemplateEdit("Weekly", string.Empty, Document, "<div/>", string.Empty), Token));
        Assert.Equal(string.Empty, (await _library.GetAsync(id, Token))!.Subject);

        Assert.True(await _library.DeleteAsync(id, Token));
        Assert.Empty(await _library.ListAsync(Token));
        Assert.Equal(3, _changed);
    }

    [Fact]
    public async Task A_template_needs_a_name()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _library.CreateAsync(new TemplateEdit(string.Empty, "s", Document, string.Empty, string.Empty), Token));
    }

    [Fact]
    public async Task Inserting_a_template_copies_its_images_and_marks_the_draft_modified()
    {
        await _fixture.AccountAsync();
        const string withImage = """{"type":"doc","content":[{"type":"image","attrs":{"cid":"chart@example.com","alt":"chart","width":null,"height":null}}]}""";
        TemplateId id = await _library.CreateAsync(
            new TemplateEdit("Chart", string.Empty, withImage, "<div><img src=\"cid:chart@example.com\"></div>", "[chart]")
            {
                NewImages = [new ComposeImageInput("chart@example.com", "chart.png", "image/png", new byte[] { 1, 2, 3 })],
            },
            Token);
        DraftId draft = (await _fixture.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token)).Draft!.Value;

        ComposeImageCopyResult result = await _library.CopyImagesToDraftAsync(id, draft, Token);

        Assert.Equal(1, result.Copied);
        DraftEditState state = (await _fixture.Service.GetAsync(draft, Token))!;
        Assert.Equal("chart@example.com", Assert.Single(state.Attachments).ContentId);
        Assert.False(state.IsPristine);
        Assert.Equal([1, 2, 3], await _library.ReadImageAsync((await _library.GetAsync(id, Token))!.Images[0].Id, Token));
    }
}
