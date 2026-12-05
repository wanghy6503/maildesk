using System.Globalization;
using System.Text.Json.Nodes;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Feedback;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose.Management;

/// <summary>撰寫檢視中的簽名：切換身分的自動替換與簽名選單；範本的插入與從草稿建立範本的內容。</summary>
public sealed class ComposeSignatureAndTemplateTests
{
    private const string Body = """{"type":"paragraph","content":[{"type":"text","text":"Body text"}]}""";

    private readonly ComposeHarness _harness = new(WorkAccount, WorkAlias, PersonalAccount);
    private readonly FakeSignatureLibrary _signatures = new();
    private readonly FakeTemplateLibrary _templates = new();
    private readonly RecordingConfirmationPresenter _presenter = new();

    public ComposeSignatureAndTemplateTests()
    {
        _signatures.Signatures[new SignatureId(501)] = new SignatureDetails(new SignatureId(501), "Work", "{}", "<div>Work</div>", "Work", []);
        _signatures.Signatures[new SignatureId(502)] = new SignatureDetails(new SignatureId(502), "Sales", "{}", "<div>Sales<img src=\"cid:logo@example.com\"></div>", "Sales", [new ComposeImage(1, "logo@example.com", "logo.png", "image/png", 4)]);
    }

    private FakeDraftService Drafts => _harness.Drafts;

    private static string Doc(params string[] blocks) => "{\"type\":\"doc\",\"content\":[" + string.Join(",", blocks) + "]}";

    private static string Signature(string id) => "{\"type\":\"signature\",\"attrs\":{\"id\":\"" + id + "\",\"html\":\"<p>Sig</p>\",\"text\":\"Sig\"}}";

    private static ComposeEditorContentResult Content(string document) =>
        new(ComposeEditorStatus.Applied, new ComposeEditorContent(1, document, "<div></div>", string.Empty, string.Empty, 0));

    private static readonly DraftAttachment Attachment = new(5, "report.pdf", "application/pdf", 10, DraftAttachmentState.Ready) { Source = DraftAttachmentSource.File };

    private async Task<(ComposeViewModel Compose, FakeComposeEditor Editor)> OpenAsync(DraftEditState state, bool withLibraries = true)
    {
        Drafts.Add(state);
        ComposeServices services = withLibraries
            ? _harness.Services with { SignatureLibrary = _signatures, Signatures = _signatures, Templates = _templates }
            : _harness.Services;
        var compose = new ComposeViewModel(state.Id, services) { Confirmations = new ConfirmationService(_presenter) };
        Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));
        var editor = new FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count > 0);
        return (compose, editor);
    }

    private async Task<T> AnswerAsync<T>(Task<T> work, params ConfirmationChoice[] answers)
    {
        // 之前的對話框已經回答過；這次的從目前的數量開始
        int answered = _presenter.Shown.Count(shown => shown.Result.Task.IsCompleted);
        for (int i = 0; i < answers.Length; i++)
        {
            int index = answered + i;
            await EventuallyAsync(() => _presenter.Shown.Count > index || work.IsCompleted);
            if (work.IsCompleted)
            {
                break;
            }

            _presenter.Shown[index].Result.SetResult(new ConfirmationResult(answers[i], false));
        }

        return await work;
    }

    [Fact]
    public async Task Switching_identity_swaps_only_the_default_signature_and_brings_its_images()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));
        editor.ContentResult = Content(Doc(Body, Signature("501")));

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == WorkAlias);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        // 只送出替換簽名的命令：內文的其他節點沒有被重新設定或改寫
        ComposeEditorCommand command = Assert.Single(editor.Commands);
        Assert.Equal("setSignature", command.Name);
        Assert.Contains("\"id\":\"502\"", command.ArgumentsJson, StringComparison.Ordinal);
        Assert.Single(editor.Documents);
        Assert.Equal([(new SignatureId(502), new DraftId(1))], _signatures.Copies);

        // 換寄件者本身是使用者的修改；簽名的替換是主機的命令，不另外標記
        Assert.True(Drafts.Saves[0].UserModified);
    }

    [Fact]
    public async Task A_signature_the_user_chose_is_kept_and_no_images_are_copied_when_switching_identity()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));
        editor.ContentResult = Content(Doc(Body, Signature("777")));

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == WorkAlias);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        Assert.Empty(editor.Commands);
        Assert.Empty(_signatures.Copies);
    }

    [Fact]
    public async Task The_signature_menu_lists_every_signature_marks_the_current_one_and_offers_no_signature()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel compose, _) = await OpenAsync(State(1, identity: WorkAccount.Id) with { Document = Doc(Body, Signature("502")) });

        IReadOnlyList<ComposeSignatureChoice> choices = await compose.SignatureChoicesAsync();

        Assert.Equal([("Sales", true), ("Work", false), ("不使用簽名", false)], choices.Select(choice => (choice.Text, choice.IsCurrent)));
        Assert.Null(choices[^1].Signature);
        Assert.True(compose.CanChooseSignature);
    }

    [Fact]
    public async Task Choosing_a_signature_replaces_it_brings_its_images_and_is_a_user_change()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));

        await compose.SelectSignatureAsync(new SignatureId(502));
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        Assert.Equal("setSignature", Assert.Single(editor.Commands).Name);
        Assert.Equal([(new SignatureId(502), new DraftId(1))], _signatures.Copies);
        Assert.True(Drafts.Saves[0].UserModified);
    }

    [Fact]
    public async Task Choosing_no_signature_removes_it_and_is_a_user_change()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));

        await compose.SelectSignatureAsync(null);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        Assert.Equal([ComposeEditorCommand.RemoveSignature], editor.Commands);
        Assert.True(Drafts.Saves[0].UserModified);
    }

    [Fact]
    public async Task Plain_text_drafts_and_composes_without_a_library_offer_no_signature_menu()
    {
        (ComposeViewModel plain, _) = await OpenAsync(State(1, identity: WorkAccount.Id, format: DraftFormat.Plain));
        (ComposeViewModel bare, _) = await OpenAsync(State(2, identity: WorkAccount.Id), withLibraries: false);

        Assert.False(plain.CanChooseSignature);
        Assert.Empty(await plain.SignatureChoicesAsync());
        Assert.False(bare.CanChooseSignature);
        Assert.False(bare.CanInsertTemplate);
    }

    [Fact]
    public async Task Inserting_a_template_keeps_recipients_identity_and_attachments_and_fills_the_built_in_variables()
    {
        using UiCultureScope culture = new("zh-TW");
        TemplateId template = _templates.Add("Hello", string.Empty, Doc("""{"type":"paragraph","content":[{"type":"text","text":"Hi {{收件者名稱}}, {{我的名稱}} on {{Today}} about {{Project}}"}]}"""));
        DraftAddresses addresses = new([new EmailAddress("Alice", "alice@example.com")], [new EmailAddress(null, "carol@example.com")], []);
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id, addresses: addresses) with { Attachments = [Attachment] });
        ComposeIdentityOption identity = compose.SelectedIdentity!;

        Assert.True(await compose.InsertTemplateAsync(template));

        ComposeEditorCommand command = Assert.Single(editor.Commands);
        Assert.Equal("applyTemplate", command.Name);
        JsonArray inline = (JsonArray)JsonNode.Parse(command.ArgumentsJson!)!["content"]![0]!["content"]!;
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_harness.Time.GetUtcNow(), _harness.Time.LocalTimeZone).DateTime);
        Assert.Equal(
            ["Hi ", "Alice", ", ", "Me", " on ", today.ToString(CultureInfo.CurrentCulture.DateTimeFormat.LongDatePattern, CultureInfo.CurrentCulture), " about ", "Project"],
            inline.Select(node => (string?)node!["text"] ?? (string?)node["attrs"]!["name"]));
        Assert.Equal("templateVariable", (string?)inline[^1]!["type"]);

        // 收件者、身分與附件完全相同；範本沒有主旨，主旨也不變
        Assert.Equal(addresses.To, compose.Recipients.Addresses.To);
        Assert.Equal(addresses.Cc, compose.Recipients.Addresses.Cc);
        Assert.Same(identity, compose.SelectedIdentity);
        Assert.Equal([Attachment.Id], compose.Attachments.Select(item => item.Id));
        Assert.Equal(string.Empty, compose.Subject);
        Assert.Empty(_templates.Copies);
        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public async Task A_new_message_with_an_empty_subject_takes_the_template_subject()
    {
        TemplateId template = _templates.Add("Weekly", "Weekly report", Doc(Body));
        (ComposeViewModel compose, _) = await OpenAsync(State(1, identity: WorkAccount.Id));

        await compose.InsertTemplateAsync(template);

        Assert.Equal("Weekly report", compose.Subject);
        Assert.Empty(_presenter.Shown);
    }

    [Theory]
    [InlineData(ConfirmationChoice.Primary, "Weekly report")]
    [InlineData(ConfirmationChoice.Cancel, "Mine")]
    public async Task A_new_message_with_a_subject_is_asked_before_the_subject_is_replaced(ConfirmationChoice answer, string expected)
    {
        TemplateId template = _templates.Add("Weekly", "Weekly report", Doc(Body));
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id, subject: "Mine"));

        Assert.True(await AnswerAsync(compose.InsertTemplateAsync(template), answer));

        Assert.Equal(expected, compose.Subject);
        Assert.Equal("applyTemplate", Assert.Single(editor.Commands).Name);
    }

    [Theory]
    [InlineData(DraftKind.Reply)]
    [InlineData(DraftKind.Forward)]
    public async Task A_reply_or_forward_keeps_its_subject(DraftKind kind)
    {
        TemplateId template = _templates.Add("Weekly", "Weekly report", Doc(Body));
        (ComposeViewModel compose, _) = await OpenAsync(State(1, kind, WorkAccount.Id, To("alice@example.com"), "Re: Hello"));

        await compose.InsertTemplateAsync(template);

        Assert.Equal("Re: Hello", compose.Subject);
        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public async Task A_modified_draft_with_content_to_replace_is_confirmed_first_and_cancelling_changes_nothing()
    {
        TemplateId template = _templates.Add("Weekly", "Weekly report", Doc(Body));
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id) with { IsPristine = false });
        editor.ContentResult = Content(Doc(Body, Signature("501")));

        Assert.False(await AnswerAsync(compose.InsertTemplateAsync(template), ConfirmationChoice.Cancel));
        Assert.Empty(editor.Commands);
        Assert.Equal(string.Empty, compose.Subject);

        Assert.True(await AnswerAsync(compose.InsertTemplateAsync(template), ConfirmationChoice.Primary));
        Assert.Equal("applyTemplate", Assert.Single(editor.Commands).Name);
    }

    [Fact]
    public async Task An_untouched_draft_or_one_with_only_a_signature_is_not_confirmed()
    {
        TemplateId template = _templates.Add("Weekly", string.Empty, Doc(Body));
        (ComposeViewModel pristine, FakeComposeEditor first) = await OpenAsync(State(1, identity: WorkAccount.Id));
        first.ContentResult = Content(Doc(Body));
        (ComposeViewModel empty, FakeComposeEditor second) = await OpenAsync(State(2, identity: WorkAccount.Id) with { IsPristine = false });
        second.ContentResult = Content(Doc("""{"type":"paragraph"}""", Signature("501")));

        Assert.True(await pristine.InsertTemplateAsync(template));
        Assert.True(await empty.InsertTemplateAsync(template));

        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public async Task A_plain_text_draft_gets_the_template_as_plain_paragraphs()
    {
        TemplateId template = _templates.Add("Weekly", string.Empty, Doc("""{"type":"paragraph","content":[{"type":"text","text":"Hello","marks":[{"type":"bold"}]}]}"""));
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id, format: DraftFormat.Plain));

        await compose.InsertTemplateAsync(template);

        Assert.Equal("""{"content":[{"type":"paragraph","content":[{"type":"text","text":"Hello"}]}]}""", Assert.Single(editor.Commands).ArgumentsJson);
    }

    [Fact]
    public async Task Template_images_are_copied_into_the_draft_and_images_over_the_limit_are_reported()
    {
        TemplateId template = _templates.Add("Chart", string.Empty, Doc(Body), new ComposeImage(3, "chart@example.com", "chart.png", "image/png", 3));
        _templates.CopyResult = new ComposeImageCopyResult(0, 1, DraftEditable: true);
        (ComposeViewModel compose, _) = await OpenAsync(State(1, identity: WorkAccount.Id));

        await compose.InsertTemplateAsync(template);

        Assert.Equal([(template, new DraftId(1))], _templates.Copies);
        Assert.NotNull(_harness.Toasts.CurrentToast);
    }

    [Fact]
    public async Task A_template_that_no_longer_exists_is_reported()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.False(await compose.InsertTemplateAsync(new TemplateId(12345)));

        Assert.Empty(editor.Commands);
        Assert.NotNull(_harness.Toasts.CurrentToast);
    }

    [Fact]
    public async Task The_insert_template_command_asks_the_view_for_the_template_menu()
    {
        (ComposeViewModel compose, _) = await OpenAsync(State(1, identity: WorkAccount.Id));
        int requested = 0;
        compose.TemplateMenuRequested += (_, _) => requested++;

        compose.RequestTemplateMenu();

        Assert.Equal(1, requested);
        Assert.True(compose.CanInsertTemplate);
    }

    [Fact]
    public async Task A_template_from_a_reply_drops_the_signature_quote_and_subject_and_carries_the_referenced_images()
    {
        const string image = """{"type":"image","attrs":{"cid":"pasted@example.com","alt":"","width":null,"height":null}}""";
        const string quote = """{"type":"quote","attrs":{"sourceMessageId":"<a@example.com>","kind":"reply","attribution":"A wrote:","html":"<p>Q</p>","text":"Q","collapsed":true}}""";
        DraftAttachment inline = new(8, "pasted.png", "image/png", 4, DraftAttachmentState.Ready) { ContentId = "pasted@example.com", Source = DraftAttachmentSource.Paste };
        DraftAttachment unused = new(9, "old.png", "image/png", 4, DraftAttachmentState.Ready) { ContentId = "old@example.com", Source = DraftAttachmentSource.Paste };
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(
            State(1, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hello") with { Attachments = [inline, unused, Attachment] });
        editor.ContentResult = Content(Doc(Body, image, Signature("501"), quote));

        ComposeTemplateCapture capture = await compose.CaptureTemplateAsync();

        Assert.Equal(string.Empty, capture.Subject);
        Assert.Equal(Doc(Body, image), capture.Document);
        ComposeImageInput copied = Assert.Single(capture.Images);
        Assert.Equal(("pasted@example.com", "pasted.png", "image/png"), (copied.ContentId, copied.FileName, copied.ContentType));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], copied.Content.ToArray());
    }

    [Fact]
    public async Task A_template_from_a_new_message_keeps_its_subject()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await OpenAsync(State(1, identity: WorkAccount.Id, subject: " Weekly report "));
        editor.ContentResult = Content(Doc(Body));

        Assert.Equal("Weekly report", (await compose.CaptureTemplateAsync()).Subject);
    }

    [Fact]
    public async Task When_the_selected_alias_is_deleted_elsewhere_the_sender_falls_back_to_the_account_identity_without_saving()
    {
        var manager = new FakeIdentityManager();
        Drafts.Add(State(1, identity: WorkAlias.Id));
        var compose = new ComposeViewModel(new DraftId(1), _harness.Services with { IdentityManager = manager });
        Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));

        _harness.Identities.All.Remove(WorkAlias);
        manager.RaiseChanged();
        await EventuallyAsync(() => compose.SelectedIdentity?.Identity == WorkAccount);

        Assert.DoesNotContain(compose.IdentityOptions, option => option.Identity == WorkAlias);
        Assert.Empty(Drafts.Saves);
    }
}
