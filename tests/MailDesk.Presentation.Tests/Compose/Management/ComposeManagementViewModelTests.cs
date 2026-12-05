using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose.Management;

/// <summary>管理介面的三頁：寄件身分的編輯與規則的說明、簽名與範本的編輯（圖片、未保存的修改）與從草稿建立範本。</summary>
public sealed class ComposeManagementViewModelTests : IDisposable
{
    private const string Text = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hi"}]}]}""";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    private readonly FakeIdentityManager _identities = new(
        new IdentityAccount(Work, "me@example.com", "Me", true, [WorkAccount, WorkAlias]),
        new IdentityAccount(Personal, "me@example.org", string.Empty, false, [PersonalAccount]));

    private readonly FakeSignatureLibrary _signatures = new();
    private readonly FakeTemplateLibrary _templates = new();
    private readonly RecordingConfirmationPresenter _presenter = new();
    private readonly ComposeManagementViewModel _management;

    public ComposeManagementViewModelTests()
    {
        _management = new ComposeManagementViewModel(new ComposeManagementServices(_identities, _signatures, _templates, new InlineSynchronizationContext())
        {
            Random = buffer => buffer.Fill(0xAB),
        })
        {
            Confirmations = new ConfirmationService(_presenter),
        };
    }

    public void Dispose() => _management.Dispose();

    private static ComposeEditorContentResult Content(string document) =>
        new(ComposeEditorStatus.Applied, new ComposeEditorContent(1, document, "<div>html</div>", "text", "text", 0));

    private async Task AnswerAsync(Task work, ConfirmationChoice answer)
    {
        int index = _presenter.Shown.Count(shown => shown.Result.Task.IsCompleted);
        await EventuallyAsync(() => _presenter.Shown.Count > index || work.IsCompleted);
        if (!work.IsCompleted)
        {
            _presenter.Shown[index].Result.SetResult(new ConfirmationResult(answer, false));
        }

        await work;
    }

    private static FakeComposeEditor Attach(ComposeContentPageViewModel page)
    {
        var editor = new FakeComposeEditor();
        page.AttachEditor(editor);
        editor.RaiseReady();
        return editor;
    }

    [Fact]
    public async Task Identities_are_listed_by_account_and_the_account_identity_cannot_change_its_address_or_be_deleted()
    {
        using UiCultureScope culture = new("zh-TW");
        await _management.LoadAsync();
        IdentitiesPageViewModel page = _management.Identities;

        Assert.Equal(["Me <me@example.com>", "Sales <sales@example.com>", "me@example.org"], page.Items.Select(item => item.Text));
        Assert.Equal("me@example.org（已停用）", page.Items[2].AccountText);
        Assert.Same(page.Items[0], page.SelectedItem);
        Assert.False(page.IsAddressEditable);
        Assert.False(page.DeleteCommand.CanExecute(null));
        Assert.Equal("Work", (await LoadSignatureOptionsAsync(page))[^1].Text);
    }

    [Fact]
    public async Task List_items_read_out_their_display_text_because_accessible_names_come_from_it()
    {
        using UiCultureScope culture = new("zh-TW");
        _signatures.Add("Work");
        _templates.Add("Weekly", string.Empty, Text);
        await _management.LoadAsync();

        Assert.Equal("Sales <sales@example.com>", _management.Identities.Items[1].ToString());
        Assert.Equal(["沒有預設簽名", "Work"], _management.Identities.SignatureOptions.Select(option => option.ToString()));
        Assert.Equal("Work", _management.Signatures.Items[0].ToString());
        Assert.Equal("Weekly", _management.Templates.Items[0].ToString());
    }

    [Fact]
    public async Task Opening_for_an_account_selects_its_first_identity()
    {
        await _management.LoadAsync(Personal);

        Assert.Equal(PersonalAccount.Id, _management.Identities.SelectedItem!.Identity!.Id);
    }

    [Fact]
    public async Task A_new_alias_is_added_to_the_selected_account_and_saved_with_its_fields()
    {
        SignatureId signature = _signatures.Add("Work");
        await _management.LoadAsync();
        IdentitiesPageViewModel page = _management.Identities;

        await page.AddAliasCommand.ExecuteAsync(null);
        Assert.True(page.SelectedItem!.IsNew);
        Assert.True(page.IsAddressEditable);
        page.Address = "support@example.com";
        page.DisplayName = "Support";
        page.ReplyTo = "help@example.com";
        page.DefaultSignature = page.SignatureOptions.Single(option => option.Signature == signature);
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal(("add", new IdentityEdit("support@example.com", "Support", "help@example.com", signature)), _identities.Calls.Single());
        Assert.Equal("Support <support@example.com>", page.SelectedItem!.Text);
        Assert.False(page.IsDirty);
        Assert.Equal(3, page.Items.Count(item => item.Account == Work));
    }

    [Fact]
    public async Task A_rejected_alias_explains_the_problem_and_stays_unsaved()
    {
        using UiCultureScope culture = new("zh-TW");
        await _management.LoadAsync();
        IdentitiesPageViewModel page = _management.Identities;

        await page.AddAliasCommand.ExecuteAsync(null);
        page.Address = "SALES@example.com";
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal("這個帳號已經有相同位址的寄件身分。", page.ErrorText);
        Assert.True(page.SelectedItem!.IsNew);
        Assert.True(page.IsDirty);
    }

    [Fact]
    public async Task Deleting_an_alias_asks_first()
    {
        await _management.LoadAsync();
        IdentitiesPageViewModel page = _management.Identities;
        await page.SelectAsync(page.Items[1]);
        Assert.True(page.DeleteCommand.CanExecute(null));

        await AnswerAsync(page.DeleteCommand.ExecuteAsync(null), ConfirmationChoice.Cancel);
        Assert.Empty(_identities.Calls);

        await AnswerAsync(page.DeleteCommand.ExecuteAsync(null), ConfirmationChoice.Primary);
        Assert.Equal("delete", _identities.Calls.Single().Action);
        Assert.DoesNotContain(page.Items, item => item.Identity?.Id == WorkAlias.Id);
    }

    [Fact]
    public async Task Leaving_an_edited_identity_asks_whether_to_discard_the_changes()
    {
        await _management.LoadAsync();
        IdentitiesPageViewModel page = _management.Identities;
        page.DisplayName = "Changed";

        Task<bool> kept = page.SelectAsync(page.Items[1]);
        await AnswerAsync(kept, ConfirmationChoice.Cancel);
        Assert.False(await kept);
        Assert.Same(page.Items[0], page.SelectedItem);
        Assert.Equal("Changed", page.DisplayName);

        Task<bool> discarded = page.SelectAsync(page.Items[1]);
        await AnswerAsync(discarded, ConfirmationChoice.Primary);
        Assert.True(await discarded);
        Assert.Equal("Sales", page.DisplayName);
    }

    [Fact]
    public async Task A_signature_is_shown_in_the_editor_and_saved_with_the_pasted_images_it_still_references()
    {
        _signatures.Add("Work");
        await _management.LoadAsync();
        SignaturesPageViewModel page = _management.Signatures;
        FakeComposeEditor editor = Attach(page);
        await EventuallyAsync(() => editor.Documents.Count == 1);
        Assert.Equal([ComposeEditorFormat.Html], editor.Starts);

        editor.RaiseImagePasted(new ComposePastedImage("logo.png", "image/png", Png));
        await EventuallyAsync(() => editor.Commands.Count == 1);
        string contentId = string.Concat(Enumerable.Repeat("ab", 16)) + "@compose.maildesk.invalid";
        Assert.Equal("insertImage", editor.Commands[0].Name);
        Assert.Contains(contentId, editor.Commands[0].ArgumentsJson, StringComparison.Ordinal);
        Assert.Contains(contentId, editor.ImageSources[^1].Keys);
        Assert.True(page.IsDirty);

        editor.ContentResult = Content("{\"type\":\"doc\",\"content\":[{\"type\":\"image\",\"attrs\":{\"cid\":\"" + contentId + "\",\"alt\":\"logo\",\"width\":null,\"height\":null}}]}");
        page.Name = "Work 2";
        await page.SaveCommand.ExecuteAsync(null);

        SignatureEdit saved = Assert.Single(_signatures.Saves);
        Assert.Equal(("Work 2", "<div>html</div>", "text"), (saved.Name, saved.Html, saved.Text));
        Assert.Equal(contentId, Assert.Single(saved.NewImages).ContentId);
        Assert.False(page.IsDirty);
        Assert.Equal("Work 2", page.SelectedItem!.Name);
    }

    [Fact]
    public async Task Images_no_longer_in_the_document_are_not_saved()
    {
        _signatures.Add("Work");
        await _management.LoadAsync();
        SignaturesPageViewModel page = _management.Signatures;
        FakeComposeEditor editor = Attach(page);
        await EventuallyAsync(() => editor.Documents.Count == 1);
        await page.InsertImageAsync("logo.png", Png);

        editor.ContentResult = Content(Text);
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Empty(Assert.Single(_signatures.Saves).NewImages);
    }

    [Fact]
    public async Task A_new_signature_needs_a_name_and_unsupported_images_are_refused()
    {
        using UiCultureScope culture = new("zh-TW");
        await _management.LoadAsync();
        SignaturesPageViewModel page = _management.Signatures;
        FakeComposeEditor editor = Attach(page);

        await page.NewCommand.ExecuteAsync(null);
        Assert.Equal("新簽名", page.Name);
        Assert.False(await page.InsertImageAsync("notes.txt", "hello"u8.ToArray()));
        page.Name = "  ";
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Equal("請輸入名稱。", page.ErrorText);
        Assert.Empty(_signatures.Saves);

        page.Name = "Personal";
        editor.ContentResult = Content(Text);
        await page.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Personal", Assert.Single(_signatures.Saves).Name);
        Assert.False(page.SelectedItem!.IsNew);
    }

    [Fact]
    public async Task Leaving_an_edited_signature_asks_first_and_keeps_the_selection_when_cancelled()
    {
        _signatures.Add("A");
        _signatures.Add("B");
        await _management.LoadAsync();
        SignaturesPageViewModel page = _management.Signatures;
        FakeComposeEditor editor = Attach(page);
        await EventuallyAsync(() => editor.Documents.Count == 1);
        editor.RaiseChanged();
        Assert.True(page.IsDirty);

        Task<bool> kept = page.SelectAsync(page.Items[1]);
        await AnswerAsync(kept, ConfirmationChoice.Cancel);

        Assert.False(await kept);
        Assert.Equal("A", page.SelectedItem!.Name);
        Assert.Single(editor.Documents);
    }

    [Fact]
    public async Task Deleting_a_signature_asks_first_and_removes_it_from_the_identity_options()
    {
        SignatureId signature = _signatures.Add("Work");
        await _management.LoadAsync();
        SignaturesPageViewModel page = _management.Signatures;

        await AnswerAsync(page.DeleteCommand.ExecuteAsync(null), ConfirmationChoice.Primary);

        Assert.False(_signatures.Signatures.ContainsKey(signature));
        Assert.Empty(page.Items);
        Assert.DoesNotContain(_management.Identities.SignatureOptions, option => option.Signature == signature);
    }

    [Fact]
    public async Task A_template_from_the_current_draft_starts_unsaved_and_is_saved_with_its_subject_and_images()
    {
        await _management.LoadAsync();
        TemplatesPageViewModel page = _management.Templates;
        FakeComposeEditor editor = Attach(page);
        Assert.False(page.CreateFromDraftCommand.CanExecute(null));
        var image = new ComposeImageInput("pasted@example.com", "pasted.png", "image/png", Png);
        const string document = """{"type":"doc","content":[{"type":"image","attrs":{"cid":"pasted@example.com","alt":"","width":null,"height":null}}]}""";
        page.DraftSource = () => Task.FromResult<ComposeTemplateCapture?>(new ComposeTemplateCapture("Weekly report", document, [image]));

        await page.CreateFromDraftCommand.ExecuteAsync(null);

        Assert.True(page.SelectedItem!.IsNew);
        Assert.Equal(("Weekly report", "Weekly report", true), (page.Name, page.Subject, page.IsDirty));
        Assert.Equal(document, editor.Documents[^1]);
        Assert.Contains("pasted@example.com", editor.ImageSources[^1].Keys);

        editor.ContentResult = Content(document);
        await page.SaveCommand.ExecuteAsync(null);

        TemplateEdit saved = Assert.Single(_templates.Saves);
        Assert.Equal(("Weekly report", "Weekly report"), (saved.Name, saved.Subject));
        Assert.Equal("pasted@example.com", Assert.Single(saved.NewImages).ContentId);
    }

    [Fact]
    public async Task Saving_a_template_shows_the_typed_fields_as_variables()
    {
        _templates.Add("Hello", string.Empty, Text);
        await _management.LoadAsync();
        TemplatesPageViewModel page = _management.Templates;
        FakeComposeEditor editor = Attach(page);
        await EventuallyAsync(() => editor.Documents.Count == 1);
        editor.ContentResult = Content("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Dear {{Name}}"}]}]}""");

        page.Subject = "Greeting";
        await page.SaveCommand.ExecuteAsync(null);

        Assert.Contains("templateVariable", editor.Documents[^1], StringComparison.Ordinal);
        Assert.Equal("Greeting", page.Subject);
        Assert.False(page.IsDirty);
    }

    [Fact]
    public void The_variables_help_shows_the_braces_and_the_built_in_names()
    {
        using UiCultureScope culture = new("en");

        Assert.Equal(
            "Type {{name}} to add a field that is filled in after inserting. Built-in fields are filled automatically: {{Recipient name}}, {{My name}}, {{Today}}.",
            _management.Templates.VariablesHelp);
    }

    [Fact]
    public void Built_in_variables_are_recognized_by_their_names_in_every_language()
    {
        IReadOnlyDictionary<string, BuiltInVariable> names = ComposeManagementStrings.BuiltInVariableNames;

        Assert.Equal(BuiltInVariable.RecipientName, names["收件者名稱"]);
        Assert.Equal(BuiltInVariable.RecipientName, names["Recipient name"]);
        Assert.Equal(BuiltInVariable.MyName, names["我的名稱"]);
        Assert.Equal(BuiltInVariable.Today, names["Today"]);
    }

    [Fact]
    public async Task Changes_made_elsewhere_refresh_the_lists()
    {
        await _management.LoadAsync();

        await _signatures.CreateAsync(new SignatureEdit("Elsewhere", Text, string.Empty, string.Empty), TestContext.Current.CancellationToken);
        await _templates.CreateAsync(new TemplateEdit("Elsewhere", string.Empty, Text, string.Empty, string.Empty), TestContext.Current.CancellationToken);

        await EventuallyAsync(() => _management.Signatures.Items.Count == 1 && _management.Templates.Items.Count == 1);
        await EventuallyAsync(() => _management.Identities.SignatureOptions.Any(option => option.Text == "Elsewhere"));
    }

    private async Task<IReadOnlyList<SignatureOption>> LoadSignatureOptionsAsync(IdentitiesPageViewModel page)
    {
        _signatures.Add("Work");
        await page.RefreshSignaturesAsync();
        return page.SignatureOptions;
    }
}
