using System.Text.Json.Nodes;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Tests.Compose.Editor;

public sealed class ComposeEditorConnectionTests
{
    private const string Document = """{"type":"doc","content":[{"type":"paragraph"}]}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Starting_loads_the_page_with_a_new_session_and_initializes_it_when_the_page_is_ready()
    {
        using var harness = new EditorHarness();

        harness.Connection.Start(ComposeEditorFormat.Plain);

        string session = Assert.Single(harness.Page.Loads);
        Assert.True(ComposeEditorProtocol.IsSession(session));
        Assert.Equal(session, harness.Connection.Session);
        Assert.False(harness.Connection.IsReady);

        harness.Page.Ready();
        harness.Page.Flush();

        JsonObject init = Assert.Single(harness.Page.ReceivedOfType("init"));
        Assert.Equal(session, (string?)init["session"]);
        Assert.Equal("plain", (string?)init["format"]);
        Assert.Equal("zh-TW", (string?)init["language"]);
        Assert.True((bool)init["spellcheck"]!);
        Assert.Equal(["--md-surface-content"], init["tokens"]!.AsObject().Select(token => token.Key));
        Assert.True(harness.Connection.IsReady);
        Assert.Equal(1, harness.ReadyCount);
    }

    [Fact]
    public async Task Requests_made_before_the_page_is_ready_are_sent_in_order_after_initialization()
    {
        using var harness = new EditorHarness();
        harness.Connection.Start(ComposeEditorFormat.Html);

        Task<ComposeEditorStatus> set = harness.Connection.SetDocumentAsync(Document, Token);
        harness.Connection.Focus(ComposeEditorFocusPosition.End);
        Assert.Empty(harness.Page.Received);

        harness.Page.LoadAndInitialize();

        Assert.Equal(ComposeEditorStatus.Applied, await set);
        Assert.Equal(["init", "setDocument", "focus"], harness.Page.Received.Select(message => (string)message["type"]!).Where(type => !type.StartsWith("barrier-", StringComparison.Ordinal)));
        Assert.Equal(1, harness.Page.FocusRequests);
    }

    [Fact]
    public async Task Setting_the_document_declares_a_revision_above_every_revision_the_host_knows()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.UserEdit();
        harness.Page.UserEdit();
        harness.Page.Flush();
        Assert.Equal(2, harness.Connection.Revision);

        Task<ComposeEditorStatus> set = harness.Connection.SetDocumentAsync(Document, Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await set);
        Assert.Equal(3, (long)harness.Page.ReceivedOfType("setDocument").Single()["revision"]!);
        Assert.Equal(3, harness.Connection.Revision);
        Assert.Equal(new ComposeEditorChange(3, ComposeEditorChangeOrigin.Host), harness.Changes[^1]);
    }

    [Fact]
    public async Task A_document_the_editor_refuses_ends_as_rejected_and_is_reported()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.AcceptDocument = _ => false;

        Task<ComposeEditorStatus> set = harness.Connection.SetDocumentAsync(Document, Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Rejected, await set);
        Assert.Contains(new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.EditorRejected, "setDocument", nameof(ComposeEditorRejectReason.InvalidPayload)), harness.Diagnostics);
    }

    [Fact]
    public async Task A_command_that_does_not_change_the_document_completes_when_its_barrier_is_answered()
    {
        using var harness = new EditorHarness();
        harness.StartReady();

        Task<ComposeEditorStatus> bold = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        Assert.False(bold.IsCompleted);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await bold);
        JsonObject command = Assert.Single(harness.Page.ReceivedOfType("runCommand"));
        Assert.Equal("toggleBold", (string?)command["command"]);
        Assert.Equal(0, (long)command["revision"]!);
    }

    [Fact]
    public async Task Requests_are_sent_one_at_a_time_in_the_order_they_were_made()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        int before = harness.Page.Received.Count;

        Task<ComposeEditorStatus> first = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        Task<ComposeEditorStatus> second = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleItalic, Token);

        Assert.Equal(2, harness.Page.Received.Count - before);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await first);
        Assert.Equal(ComposeEditorStatus.Applied, await second);
        Assert.Equal(["toggleBold", "toggleItalic"], harness.Page.ReceivedOfType("runCommand").Select(message => (string)message["command"]!));
    }

    [Fact]
    public async Task While_the_input_method_is_composing_a_command_is_retried_until_composition_ends()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.Composing = true;

        Task<ComposeEditorStatus> bold = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        harness.Page.Flush();
        harness.Time.Advance(TimeSpan.FromMilliseconds(50));
        harness.Page.Flush();
        Assert.False(bold.IsCompleted);
        Assert.Equal(2, harness.Page.ReceivedOfType("runCommand").Count());

        harness.Page.Composing = false;
        harness.Page.UserEdit();
        harness.Page.Flush();
        harness.Time.Advance(TimeSpan.FromMilliseconds(50));
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await bold);
        JsonObject[] sent = [.. harness.Page.ReceivedOfType("runCommand")];
        Assert.Equal(3, sent.Length);
        Assert.Equal(1, (long)sent[^1]["revision"]!);
    }

    [Fact]
    public async Task A_command_gives_up_with_composing_after_the_retry_limit()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.Composing = true;

        Task<ComposeEditorStatus> bold = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        for (int step = 0; step < 120; step++)
        {
            harness.Page.Flush();
            harness.Time.Advance(TimeSpan.FromMilliseconds(50));
        }

        // 每 50 毫秒重送一次：0 到 5 秒共 101 次，5 秒那一次被拒絕之後放棄，不再重送
        Assert.Equal(ComposeEditorStatus.Composing, await bold);
        Assert.Equal(101, harness.Page.ReceivedOfType("runCommand").Count());
    }

    [Fact]
    public async Task A_stale_command_is_handed_back_to_the_caller_with_the_new_revision_known()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.Revision = 4;

        Task<ComposeEditorStatus> stale = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        harness.Page.Send(new { type = "changed", revision = 4, origin = "user" });
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.StaleRevision, await stale);
        Assert.Single(harness.Page.ReceivedOfType("runCommand"));
        Assert.Equal(4, harness.Connection.Revision);

        Task<ComposeEditorStatus> again = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await again);
        Assert.Equal(4, (long)harness.Page.ReceivedOfType("runCommand").Last()["revision"]!);
    }

    [Fact]
    public async Task Reading_the_content_matches_the_reply_by_request_id_and_resends_when_stale()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.Revision = 2;
        harness.Page.Send(new { type = "changed", revision = 2, origin = "user" });

        Task<ComposeEditorContentResult> read = harness.Connection.RequestContentAsync(Token);
        harness.Page.Flush();

        ComposeEditorContentResult result = await read;
        Assert.Equal(ComposeEditorStatus.Applied, result.Status);
        Assert.Equal(2, result.Content!.Revision);
        Assert.Equal("""{"type":"doc","content":[{"type":"paragraph"}]}""", result.Content.DocumentJson);
        JsonObject[] requests = [.. harness.Page.ReceivedOfType("requestContent")];
        Assert.Equal(2, requests.Length);
        Assert.Equal([0L, 2L], requests.Select(request => (long)request["revision"]!));
        Assert.NotEqual((string?)requests[0]["requestId"], (string?)requests[1]["requestId"]);
    }

    [Fact]
    public async Task Reading_the_selection_returns_the_range_under_the_request_id_and_resends_when_stale()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.SelectionText = "第一段\n第二段";
        harness.Page.SelectionWhole = true;
        harness.Page.Revision = 3;
        harness.Page.Send(new { type = "changed", revision = 3, origin = "user" });

        Task<ComposeEditorTextRangeResult> read = harness.Connection.RequestSelectionAsync(Token);
        harness.Page.Flush();

        ComposeEditorTextRangeResult result = await read;
        Assert.Equal(ComposeEditorStatus.Applied, result.Status);
        JsonObject[] requests = [.. harness.Page.ReceivedOfType("requestSelection")];
        Assert.Equal([0L, 3L], requests.Select(request => (long)request["revision"]!));
        Assert.Equal(new ComposeEditorTextRange(3, (string)requests[^1]["requestId"]!, 1, 8, "第一段\n第二段", true), result.Range);
    }

    [Fact]
    public async Task Replacing_a_range_and_inserting_text_are_sent_as_commands_and_a_refused_replacement_ends_as_rejected()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.CommandOutcome = message => (string?)message["command"] == "replaceRange" && (string?)message["args"]!["range"] == "r9" ? "invalid-payload" : null;

        Task<ComposeEditorStatus> replaced = harness.Connection.RunCommandAsync(ComposeEditorCommand.ReplaceRange("r1", "舊的", "新的\n第二行"), Token);
        Task<ComposeEditorStatus> refused = harness.Connection.RunCommandAsync(ComposeEditorCommand.ReplaceRange("r9", "舊的", "新的"), Token);
        Task<ComposeEditorStatus> inserted = harness.Connection.RunCommandAsync(ComposeEditorCommand.InsertText("插入"), Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await replaced);
        Assert.Equal(ComposeEditorStatus.Rejected, await refused);
        Assert.Equal(ComposeEditorStatus.Applied, await inserted);
        JsonObject[] commands = [.. harness.Page.ReceivedOfType("runCommand")];
        Assert.Equal("""{"range":"r1","expected":"舊的","text":"新的\n第二行"}""", commands[0]["args"]!.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.Equal("insertText", (string?)commands[2]["command"]);
        Assert.Equal("插入", (string?)commands[2]["args"]!["text"]);
    }

    [Fact]
    public void The_composition_state_follows_the_editor_and_clears_when_the_page_is_lost_or_the_draft_ends()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        int notifications = 0;
        harness.Connection.CompositionChanged += (_, _) => notifications++;

        harness.Page.Composition(true);
        harness.Page.Flush();
        Assert.True(harness.Connection.IsComposing);
        harness.Page.Composition(true);
        harness.Page.Flush();
        Assert.Equal(1, notifications);

        harness.Page.Composition(false);
        harness.Page.Flush();
        Assert.False(harness.Connection.IsComposing);

        harness.Page.Composition(true);
        harness.Page.Flush();
        harness.Page.RaiseLost(ComposeEditorPageLossReason.ProcessFailed);
        Assert.False(harness.Connection.IsComposing);

        harness.Page.RaiseAvailable();
        harness.Page.LoadAndInitialize();
        harness.Page.Composition(true);
        harness.Page.Flush();
        harness.Connection.EndDraft();
        Assert.False(harness.Connection.IsComposing);
        Assert.Equal(6, notifications);
    }

    [Fact]
    public async Task A_read_without_an_answer_times_out_and_the_late_answer_does_not_reach_the_next_read()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Page.Silent = true;

        Task<ComposeEditorContentResult> first = harness.Connection.RequestContentAsync(Token);
        harness.Time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(new ComposeEditorContentResult(ComposeEditorStatus.TimedOut, null), await first);
        Assert.Contains(harness.Diagnostics, diagnostic => diagnostic.Kind == ComposeEditorDiagnosticKind.TimedOut);

        Task<ComposeEditorContentResult> second = harness.Connection.RequestContentAsync(Token);
        Assert.Single(harness.Page.ReceivedOfType("requestContent"));

        // 第一個要求遲到的回應與界線：回應被忽略，界線抵達之後才送出第二個要求
        JsonObject late = harness.Page.ReceivedOfType("requestContent").Single();
        string barrier = (string)harness.Page.Received[harness.Page.Received.IndexOf(late) + 1]["type"]!;
        harness.Page.Silent = false;
        harness.Page.Send(new { type = "content", requestId = (string)late["requestId"]!, revision = 0, doc = new { type = "doc" }, html = "", text = "", userText = "", unfilledVariables = 0 });
        harness.Page.Send(new { type = "rejected", reason = "unknown-type", rejectedType = barrier });
        harness.Page.Flush();

        Assert.Contains(new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.UnexpectedResponse, "content", null), harness.Diagnostics);
        Assert.Equal(2, harness.Page.ReceivedOfType("requestContent").Count());
        Assert.Equal(ComposeEditorStatus.Applied, (await second).Status);
    }

    [Fact]
    public async Task Losing_the_page_ends_every_pending_request_and_a_new_page_is_initialized_with_the_state_restored()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Connection.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["a@example.com"] = ComposeEditorImage.FromBytes(new byte[] { 1 }) });
        harness.Connection.SetQuoteDisplay("m@example.com", "<p>q</p>");
        harness.Connection.SetLocked(true);
        harness.Page.Flush();
        harness.Page.Silent = true;
        Task<ComposeEditorStatus> pending = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        Task<ComposeEditorContentResult> queued = harness.Connection.RequestContentAsync(Token);
        string firstSession = harness.Connection.Session!;

        harness.Page.RaiseLost(ComposeEditorPageLossReason.ProcessFailed);

        Assert.Equal(ComposeEditorStatus.PageLost, await pending);
        Assert.Equal(ComposeEditorStatus.PageLost, (await queued).Status);
        Assert.Equal([ComposeEditorPageLossReason.ProcessFailed], harness.Losses);
        Assert.False(harness.Connection.IsReady);

        harness.Page.Silent = false;
        harness.Page.Received.Clear();
        harness.Page.RaiseAvailable();
        harness.Page.LoadAndInitialize();

        string secondSession = harness.Connection.Session!;
        Assert.NotEqual(firstSession, secondSession);
        Assert.Equal(2, harness.ReadyCount);
        string[] types = [.. harness.Page.Received.Select(message => (string)message["type"]!).Where(type => !type.StartsWith("barrier-", StringComparison.Ordinal))];
        Assert.Equal(["init", "setImageSources", "setQuoteDisplay", "setLocked"], types);
        string address = (string)harness.Page.ReceivedOfType("setImageSources").Single()["sources"]!["a@example.com"]!;
        Assert.StartsWith($"https://compose-images.maildesk.invalid/{secondSession}/", address, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_that_reloads_by_itself_is_reported_and_initialized_again()
    {
        using var harness = new EditorHarness();
        harness.StartReady();

        harness.Page.Ready();
        harness.Page.Flush();

        Assert.Equal([ComposeEditorPageLossReason.Reloaded], harness.Losses);
        Assert.Equal(2, harness.Page.ReceivedOfType("init").Count());
        Assert.Equal(2, harness.ReadyCount);
        Assert.True(harness.Connection.IsReady);
    }

    [Fact]
    public async Task A_refused_initialization_is_reported_and_requests_end_without_waiting()
    {
        using var harness = new EditorHarness();
        harness.Connection.Start(ComposeEditorFormat.Html);
        harness.Page.Silent = true;
        harness.Page.Ready();
        harness.Page.Flush();
        Task<ComposeEditorStatus> set = harness.Connection.SetDocumentAsync(Document, Token);

        // 依協定的順序模擬編輯器拒絕 init：先是 init 的拒絕，再是界線的拒絕
        JsonObject init = harness.Page.ReceivedOfType("init").Single();
        string barrier = (string)harness.Page.Received[harness.Page.Received.IndexOf(init) + 1]["type"]!;
        harness.Page.Send(new { type = "rejected", reason = "invalid-payload", rejectedType = "init" });
        harness.Page.Send(new { type = "rejected", reason = "unknown-type", rejectedType = barrier });
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.PageLost, await set);
        Assert.Empty(harness.Page.ReceivedOfType("setDocument"));
        Assert.Equal([ComposeEditorPageLossReason.InitializationRejected], harness.Losses);
        Assert.False(harness.Connection.IsReady);
        Assert.Contains(new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.InitializationRejected, "init", nameof(ComposeEditorRejectReason.InvalidPayload)), harness.Diagnostics);
    }

    [Fact]
    public async Task Starting_another_draft_ends_the_previous_session_and_ignores_its_late_messages()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Connection.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["a@example.com"] = ComposeEditorImage.FromBytes(new byte[] { 1 }) });
        string oldSession = harness.Connection.Session!;
        string oldToken = ((string)harness.Page.ReceivedOfType("setImageSources").Single()["sources"]!["a@example.com"]!).Split('/')[^1];
        harness.Page.Silent = true;
        Task<ComposeEditorContentResult> pending = harness.Connection.RequestContentAsync(Token);

        harness.Connection.Start(ComposeEditorFormat.Plain);
        harness.Page.SendRaw($$"""{"type":"changed","session":"{{oldSession}}","revision":9,"origin":"user"}""");

        Assert.Equal(ComposeEditorStatus.PageLost, (await pending).Status);
        Assert.NotEqual(oldSession, harness.Connection.Session);
        Assert.Equal(2, harness.Page.Loads.Count);
        Assert.DoesNotContain(harness.Changes, change => change.Revision == 9);
        Assert.Contains(new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.PageMessageRejected, "changed", nameof(ComposeEditorMessageProblem.WrongSession)), harness.Diagnostics);
        Assert.False(harness.Connection.TryGetImage(oldSession, oldToken, out _));
        Assert.False(harness.Connection.TryGetImage(harness.Connection.Session!, oldToken, out _));
        Assert.Equal(ComposeEditorFormat.Plain, harness.Connection.Format);
    }

    [Fact]
    public void Switching_drafts_and_disposing_never_leaves_extra_handlers_or_duplicate_events()
    {
        var harness = new EditorHarness();
        for (int draft = 0; draft < 5; draft++)
        {
            harness.StartReady();
            harness.Connection.EndDraft();
        }

        harness.StartReady();
        harness.Page.UserEdit();
        harness.Page.Flush();

        Assert.Equal(1, harness.Page.MessageHandlerCount);
        Assert.Equal(1, harness.Page.AvailableHandlerCount);
        Assert.Equal(1, harness.Page.LostHandlerCount);
        Assert.Single(harness.Changes);
        Assert.Equal(6, harness.ReadyCount);

        harness.Dispose();

        Assert.Equal(0, harness.Page.MessageHandlerCount);
        Assert.Equal(0, harness.Page.AvailableHandlerCount);
        Assert.Equal(0, harness.Page.LostHandlerCount);
    }

    [Fact]
    public async Task After_ending_the_draft_requests_are_not_started()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        harness.Connection.EndDraft();

        Assert.Equal(ComposeEditorStatus.NotStarted, await harness.Connection.RunCommandAsync(ComposeEditorCommand.Undo, Token));
        Assert.Null(harness.Connection.Session);
    }

    [Fact]
    public void Images_are_served_only_for_the_current_session_and_registration()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        ComposeEditorImage image = ComposeEditorImage.FromBytes(new byte[] { 1, 2 });

        harness.Connection.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["a@example.com"] = image });
        harness.Page.Flush();
        string address = (string)harness.Page.ReceivedOfType("setImageSources").Single()["sources"]!["a@example.com"]!;
        string[] parts = new Uri(address).AbsolutePath.Split('/');

        Assert.Equal(harness.Connection.Session, parts[1]);
        Assert.True(harness.Connection.TryGetImage(parts[1], parts[2], out ComposeEditorImage? served));
        Assert.Same(image, served);
        Assert.False(harness.Connection.TryGetImage("fedcba9876543210", parts[2], out _));
        Assert.False(harness.Connection.TryGetImage(parts[1], "unknown", out _));

        harness.Connection.SetImageSources(new Dictionary<string, ComposeEditorImage>());
        Assert.False(harness.Connection.TryGetImage(parts[1], parts[2], out _));
        Assert.Throws<ArgumentException>(() => harness.Connection.SetImageSources(new Dictionary<string, ComposeEditorImage> { ["has space"] = image }));
    }

    [Fact]
    public async Task Converting_the_format_is_tracked_for_later_initializations()
    {
        using var harness = new EditorHarness();
        harness.StartReady();

        Task<ComposeEditorStatus> convert = harness.Connection.RunCommandAsync(ComposeEditorCommand.ConvertToPlain, Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await convert);
        Assert.Equal(ComposeEditorFormat.Plain, harness.Connection.Format);

        harness.Page.RaiseLost(ComposeEditorPageLossReason.ProcessFailed);
        harness.Page.RaiseAvailable();
        harness.Page.LoadAndInitialize();
        Assert.Equal("plain", (string?)harness.Page.ReceivedOfType("init").Last()["format"]);
    }

    [Fact]
    public async Task Importing_html_completes_after_the_change_and_the_report()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        List<ComposeEditorReport> reports = [];
        harness.Connection.ContentReported += (_, report) => reports.Add(report);

        Task<ComposeEditorStatus> import = harness.Connection.ImportHtmlAsync("<table><tr><td>x</td></tr></table>", Token);
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await import);
        Assert.Equal([new ComposeEditorReport(ComposeEditorReportKind.Import, 1, 0, 2)], reports);
    }

    [Fact]
    public async Task A_cancelled_request_that_was_not_sent_never_reaches_the_editor()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        using var cancellation = new CancellationTokenSource();

        Task<ComposeEditorStatus> first = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleBold, Token);
        Task<ComposeEditorStatus> second = harness.Connection.RunCommandAsync(ComposeEditorCommand.ToggleItalic, cancellation.Token);
        await cancellation.CancelAsync();
        harness.Page.Flush();

        Assert.Equal(ComposeEditorStatus.Applied, await first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.Equal(["toggleBold"], harness.Page.ReceivedOfType("runCommand").Select(message => (string)message["command"]!));
    }

    [Fact]
    public void Page_events_are_raised_with_their_values()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        List<object> raised = [];
        harness.Connection.SelectionChanged += (_, e) => raised.Add(e);
        harness.Connection.ImagePasted += (_, e) => raised.Add(e);
        harness.Connection.FilesDropped += (_, e) => raised.Add(e);
        harness.Connection.FocusLeft += (_, e) => raised.Add(e);
        harness.Connection.ConfirmationRequested += (_, e) => raised.Add(e);
        harness.Connection.ContentReported += (_, e) => raised.Add(e);
        string session = harness.Connection.Session!;

        harness.Page.Send(new { type = "focusLeave", direction = "next" });
        harness.Page.Send(new { type = "requestConfirm", action = "makeQuoteEditable" });
        harness.Page.Send(new { type = "pasteReport", flattenedTables = 0, droppedImages = 2, droppedElements = 1 });
        harness.Page.Send(new { type = "imagePasted", name = "p.png", mimeType = "image/png", data = "iVBORw0KGgo=" });
        harness.Page.Flush();
        harness.Page.SendRaw($$"""{"type":"filesDropped","session":"{{session}}"}""", @"C:\Users\a\report.pdf", @"C:\Users\a\b.txt");
        harness.Page.SendRaw($$"""{"type":"filesDropped","session":"{{session}}"}""");

        Assert.Equal(ComposeEditorFocusDirection.Next, raised[0]);
        Assert.Equal(ComposeEditorConfirmation.MakeQuoteEditable, raised[1]);
        Assert.Equal(new ComposeEditorReport(ComposeEditorReportKind.Paste, 0, 2, 1), raised[2]);
        ComposePastedImage image = Assert.IsType<ComposePastedImage>(raised[3]);
        Assert.Equal(("p.png", "image/png", 8), (image.Name, image.MimeType, image.Data.Length));
        Assert.Equal([@"C:\Users\a\report.pdf", @"C:\Users\a\b.txt"], Assert.IsType<ComposeDroppedFiles>(raised[4]).Paths);
        Assert.Equal(5, raised.Count);
        Assert.Contains(new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.PageMessageRejected, "filesDropped", nameof(ComposeEditorMessageProblem.InvalidField)), harness.Diagnostics);
    }

    [Fact]
    public void Messages_that_break_the_protocol_are_ignored_and_reported()
    {
        using var harness = new EditorHarness();
        harness.StartReady();
        string session = harness.Connection.Session!;

        harness.Page.SendRaw($$"""{"type":"changed","session":"{{session}}","revision":1,"origin":"user","extra":true}""");
        harness.Page.SendRaw($$"""{"type":"changed","session":"{{session}}","revision":"1","origin":"user"}""");
        harness.Page.SendRaw($$"""{"type":"navigate","session":"{{session}}"}""");
        harness.Page.SendRaw("{");

        Assert.Empty(harness.Changes);
        Assert.Equal(
            [ComposeEditorMessageProblem.UnexpectedFields, ComposeEditorMessageProblem.InvalidField, ComposeEditorMessageProblem.UnknownType, ComposeEditorMessageProblem.Malformed],
            harness.Diagnostics.Select(diagnostic => Enum.Parse<ComposeEditorMessageProblem>(diagnostic.Detail!)));
    }

    [Fact]
    public void A_rejection_of_a_state_message_is_reported()
    {
        using var harness = new EditorHarness();
        harness.StartReady();

        harness.Page.Send(new { type = "rejected", reason = "invalid-payload", rejectedType = "setQuoteDisplay" });
        harness.Page.Flush();

        Assert.Equal([new ComposeEditorDiagnostic(ComposeEditorDiagnosticKind.EditorRejected, "setQuoteDisplay", nameof(ComposeEditorRejectReason.InvalidPayload))], harness.Diagnostics);
    }

    [Fact]
    public void Refreshing_the_appearance_sends_init_again_with_the_same_format()
    {
        using var harness = new EditorHarness();
        harness.StartReady(ComposeEditorFormat.Plain);

        harness.Connection.RefreshAppearance();
        harness.Page.Flush();

        Assert.Equal(["plain", "plain"], harness.Page.ReceivedOfType("init").Select(message => (string)message["format"]!));
        Assert.Equal(1, harness.ReadyCount);
    }

    [Fact]
    public async Task Requests_wait_for_a_browser_that_is_not_available_yet_and_time_out_if_it_never_comes()
    {
        using var harness = new EditorHarness();
        harness.Page.IsAvailable = false;
        harness.Connection.Start(ComposeEditorFormat.Html);
        Assert.Empty(harness.Page.Loads);

        Task<ComposeEditorStatus> set = harness.Connection.SetDocumentAsync(Document, Token);
        harness.Time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(ComposeEditorStatus.TimedOut, await set);

        harness.Page.IsAvailable = true;
        harness.Page.RaiseAvailable();
        Assert.Single(harness.Page.Loads);
        Assert.Equal(0, harness.Time.ActiveTimers);
    }
}
