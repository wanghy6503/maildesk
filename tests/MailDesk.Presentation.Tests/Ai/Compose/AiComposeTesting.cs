using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Compose.Editor;

namespace MailDesk.Presentation.Tests.Ai.Compose;

/// <summary>一次「準備」的呼叫：動作、草稿與參數。</summary>
internal sealed record PreparedCall(
    AiAction Action,
    AiComposeDraft Draft,
    string? Instruction,
    AiComposeTarget? Target,
    AiRewriteStyle? Style,
    AiOutputLanguage? TranslateTo,
    string? Body,
    string? Subject,
    AiOutputLanguage Language);

/// <summary>
/// 記錄每次準備與開始的撰寫助手：請求以簡單的任務定義建立，任務的結果由 <see cref="Outcome"/> 決定（預設立即完成，建議是 <see cref="SuggestionText"/>）。
/// 準備的失敗以 <see cref="PrepareFailure"/> 擲出。
/// </summary>
internal sealed class FakeComposeAssistant : IAiComposeAssistant
{
    public static readonly AiEndpointDescription Endpoint = new(
        AiProviderId.New(),
        "Local",
        AiProviderKind.OpenAiCompatible,
        "http://127.0.0.1:11434",
        "127.0.0.1",
        "/v1/chat/completions",
        AiModelProfileId.New(),
        1,
        "local-model",
        "Local model",
        IsLocal: true,
        AiConsentState.NotRequired,
        AiKeyState.None,
        null,
        AiModelCapabilities.Streaming,
        100_000,
        1_000);

    public List<PreparedCall> Prepared { get; } = [];

    public List<AiComposeRequest> Started { get; } = [];

    public List<FakeAiTask> Tasks { get; } = [];

    public string SuggestionText { get; set; } = "建議的文字";

    public Exception? PrepareFailure { get; set; }

    /// <summary>任務的結束；為 <see langword="null"/> 時任務停在執行中，直到被取消。</summary>
    public Func<AiComposeRequest, AiTaskSnapshot?> Outcome { get; set; } = _ => null;

    /// <summary>沒有設定 <see cref="Outcome"/> 時立即完成。</summary>
    public bool Hold { get; set; }

    public Task<AiComposeRequest> PrepareDraftAsync(AiComposeDraft draft, string instruction, AiComposeTarget target, AiComposeOptions options, CancellationToken cancellationToken) =>
        Prepare(new PreparedCall(AiAction.Draft, draft, instruction, target, null, null, null, null, options.Language), target.Text, target.IsSelection);

    public Task<AiComposeRequest> PrepareRewriteAsync(
        AiComposeDraft draft,
        AiRewriteStyle style,
        AiComposeTarget target,
        AiComposeOptions options,
        AiOutputLanguage? translateTo,
        CancellationToken cancellationToken) =>
        Prepare(new PreparedCall(AiAction.Rewrite, draft, null, target, style, translateTo, null, null, options.Language), target.Text, target.IsSelection);

    public Task<AiComposeRequest> PrepareSubjectAsync(AiComposeDraft draft, string body, string subject, AiComposeOptions options, CancellationToken cancellationToken) =>
        Prepare(new PreparedCall(AiAction.SuggestSubject, draft, null, null, null, null, body, subject, options.Language), subject, false);

    public Task<IAiTask> StartAsync(AiComposeRequest request, CancellationToken cancellationToken)
    {
        Started.Add(request);
        var task = new FakeAiTask(request.Definition);
        Tasks.Add(task);
        if (Outcome(request) is { } outcome)
        {
            task.Finish(outcome);
        }
        else if (!Hold)
        {
            task.Finish(Completed(SuggestionText));
        }

        return Task.FromResult<IAiTask>(task);
    }

    public AiComposeSuggestion? ParseSuggestion(AiComposeRequest request, AiTaskSnapshot snapshot) =>
        snapshot.State is AiTaskState.Completed && snapshot.Text.Length > 0 ? new AiComposeSuggestion(snapshot.Text) : null;

    public static AiTaskSnapshot Completed(string text) => new()
    {
        Id = new AiTaskId(1),
        State = AiTaskState.Completed,
        Text = text,
        CreatedAt = DateTimeOffset.UnixEpoch,
        Usage = new AiUsageTotals(120, 30, null),
        Model = new AiTaskModel(Endpoint.Model, 1, "local-model", "Local model", "served-model"),
    };

    public static AiTaskSnapshot Failed(AiFailureReason reason) => new()
    {
        Id = new AiTaskId(1),
        State = AiTaskState.Failed,
        Failures = [new AiFailure(reason)],
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    private Task<AiComposeRequest> Prepare(PreparedCall call, string original, bool isSelection)
    {
        if (PrepareFailure is { } failure)
        {
            return Task.FromException<AiComposeRequest>(failure);
        }

        Prepared.Add(call);
        var definition = new AiTaskDefinition
        {
            Action = call.Action,
            Source = AiTaskSource.FromDraft(call.Draft.Draft, call.Draft.Revision),
            PromptVersion = "test/1",
            Content = AiOutboundContent.Draft,
            Segments = [new AiTaskSegment("compose", new AiModelRequest { Instructions = "Rewrite.", Messages = [AiMessage.User("<draft>\n" + original + "\n</draft>")] })],
            ReadCache = false,
        };
        return Task.FromResult(new AiComposeRequest
        {
            Action = call.Action,
            Style = call.Style,
            TranslateTo = call.TranslateTo,
            Draft = call.Draft,
            Original = original,
            IsSelection = isSelection,
            Definition = definition,
            Preview = AiRequestPreview.For(Endpoint, definition),
        });
    }
}

/// <summary>
/// 草稿範圍的自訂動作服務的替身：記錄每次準備與開始。請求的任務定義只有一段、沒有工具（與真正的服務相同），預覽以它建立；
/// 任務的結果由 <see cref="Outcome"/> 決定（預設立即完成，文字是 <see cref="Text"/>），建議回覆的解析結果是 <see cref="Replies"/>。
/// 閱讀的範圍不在這些測試中使用。
/// </summary>
internal sealed class FakeDraftCustomActions : IAiCustomActionService
{
    public List<(AiCustomDraftRequest Request, AiOutputLanguage Language)> Prepared { get; } = [];

    public List<AiCustomDraftRequest> Started { get; } = [];

    public string Text { get; set; } = "自訂動作的結果";

    public AiReplySuggestionsResult? Replies { get; set; }

    /// <summary>任務的結束；為 <see langword="null"/> 時以 <see cref="Text"/> 立即完成。</summary>
    public Func<AiCustomDraftRequest, AiTaskSnapshot?> Outcome { get; set; } = _ => null;

    public AiCustomDraftRequest PrepareForDraft(AiCustomAction action, AiCustomDraftInput input, AiOutputLanguage language, AiModelProfileId? model = null)
    {
        var definition = new AiTaskDefinition
        {
            Action = AiAction.CustomAction,
            Account = input.Account,
            Source = AiTaskSource.FromDraft(input.Draft, input.Revision),
            PromptVersion = "custom/test",
            Content = AiOutboundContent.Draft | AiOutboundContent.UserText,
            Segments =
            [
                new AiTaskSegment("draft", new AiModelRequest
                {
                    Instructions = "Fixed rules for custom actions.",
                    Messages = [AiMessage.User("<instructions>\n" + action.Instructions + "\n</instructions>\n\n<draft>\n" + input.Text.Trim() + "\n</draft>")],
                }),
            ],
        };
        var request = new AiCustomDraftRequest { Action = action, Input = input, Definition = definition, Preview = AiRequestPreview.For(FakeComposeAssistant.Endpoint, definition) };
        Prepared.Add((request, language));
        return request;
    }

    public Task<IAiTask> StartAsync(AiCustomDraftRequest request, CancellationToken cancellationToken)
    {
        Started.Add(request);
        var task = new FakeAiTask(request.Definition);
        task.Finish(Outcome(request) ?? FakeComposeAssistant.Completed(Text));
        return Task.FromResult<IAiTask>(task);
    }

    public string? ParseDraftText(AiTaskSnapshot snapshot) => string.IsNullOrWhiteSpace(snapshot.Text) ? null : snapshot.Text.Trim();

    public AiReplySuggestionsResult? ParseReplies(AiTaskSnapshot snapshot) => Replies;

    public Task<AiReadingRequest> PrepareAsync(AiCustomAction action, AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public AiThreadAnswer? ParseText(AiReadingRequest request, AiTaskSnapshot snapshot) => throw new NotSupportedException();

    public AiRequestPreview? PreviewTemplate(AiCustomActionDraft draft, AiCustomActionScopes scope, AiOutputLanguage language, string placeholder) =>
        throw new NotSupportedException();
}

/// <summary>由測試決定何時結束的任務；取消時以「已取消」結束。</summary>
internal sealed class FakeAiTask(AiTaskDefinition definition) : IAiTask
{
    private readonly TaskCompletionSource<AiTaskSnapshot> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event EventHandler<AiTaskSnapshot>? Changed;

    public AiTaskId Id { get; } = new(1);

    public AiTaskDefinition Definition { get; } = definition;

    public AiTaskSnapshot Current { get; private set; } = new() { Id = new AiTaskId(1), State = AiTaskState.Running, CreatedAt = DateTimeOffset.UnixEpoch };

    public Task<AiTaskSnapshot> Completion => _completion.Task;

    public int Cancels { get; private set; }

    public void Finish(AiTaskSnapshot snapshot)
    {
        Current = snapshot;
        Changed?.Invoke(this, snapshot);
        _completion.TrySetResult(snapshot);
    }

    public void Cancel()
    {
        Cancels++;
        Finish(Current with { State = AiTaskState.Cancelled, CancelReason = AiCancelReason.User });
    }

    public void ReportSourceChanged()
    {
    }
}

/// <summary>可以切換狀態的 AI 可用性。</summary>
internal sealed class SwitchableAvailability : IAiAvailability
{
    private AiAvailabilityState _state = AiAvailabilityState.Configured;

    public event EventHandler? Changed;

    public AiAvailabilityState State
    {
        get => _state;
        set
        {
            _state = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsConfigured => State == AiAvailabilityState.Configured;

    public string? UnavailableReason => IsConfigured ? null : AiStrings.Get("NotConfigured");

    public string SetUpLabel => AiStrings.Get("SetUp");

    public bool CanOpenSettings => true;

    public int SettingsOpened { get; private set; }

    public void OpenSettings() => SettingsOpened++;

    public string? FindUnavailableReason(string commandId) => UnavailableReason;

    public FeedbackAction? CreateSetUpAction() => null;

    public FeedbackAction? SetUpActionFor(string reason) => null;
}

/// <summary>記錄寄送的呼叫；撰寫助手的任何路徑都不得呼叫它。</summary>
internal sealed class RecordingSendHandler : IComposeSendHandler
{
    public List<(ComposeViewModel Compose, ComposeSendAction Action)> Calls { get; } = [];

    public Task<bool> SendAsync(ComposeViewModel compose, ComposeSendAction action, CancellationToken cancellationToken)
    {
        Calls.Add((compose, action));
        return Task.FromResult(false);
    }
}

/// <summary>
/// 撰寫檢視加上撰寫助手：記憶體中的草稿服務、假的編輯器、假的撰寫助手、可以切換的 AI 可用性、記憶體中的 AI 設定，
/// 以及草稿範圍的自訂動作服務（可以不註冊）。
/// </summary>
internal sealed class AssistantHarness
{
    /// <param name="customActions">註冊自訂動作的服務；為否時撰寫助手的服務中沒有它。</param>
    public AssistantHarness(bool customActions = true)
    {
        Compose = new ComposeHarness(ComposeTest.WorkAccount, ComposeTest.WorkAlias);
        Services = Compose.Services with
        {
            Ai = new AiComposeServices(Assistant, Availability)
            {
                Language = () => AiOutputLanguage.TraditionalChinese,
                CustomActions = customActions ? CustomActions : null,
                Settings = Settings,
            },
        };
    }

    public ComposeHarness Compose { get; }

    public FakeComposeAssistant Assistant { get; } = new();

    public SwitchableAvailability Availability { get; } = new();

    public FakeDraftCustomActions CustomActions { get; } = new();

    public FakeAiSettingsService Settings { get; } = new();

    public ComposeServices Services { get; }

    public FakeDraftService Drafts => Compose.Drafts;

    /// <summary>載入草稿並接上一個已就緒、已載入文件的假編輯器。</summary>
    public async Task<(ComposeViewModel Compose, FakeComposeEditor Editor, AiComposeAssistantViewModel Assistant)> OpenAsync(DraftEditState state)
    {
        Drafts.Add(state);
        var compose = new ComposeViewModel(state.Id, Services);
        Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));
        var editor = new FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await ComposeTest.EventuallyAsync(() => editor.Documents.Count > 0);
        return (compose, editor, compose.Assistant!);
    }

    /// <summary>讓自動儲存保存目前的改變。</summary>
    public void SaveNow() => Compose.Time.Advance(ComposeTest.Quiet);
}

internal static class AssistantTest
{
    public static ComposeEditorTextRangeResult Selection(string text, string rangeId = "r7", long revision = 3, bool whole = false) =>
        new(ComposeEditorStatus.Applied, new ComposeEditorTextRange(revision, rangeId, 1, 1 + text.Length, text, whole));

    /// <summary>取代或插入命令的參數。</summary>
    public static System.Text.Json.Nodes.JsonObject Arguments(ComposeEditorCommand command) =>
        System.Text.Json.Nodes.JsonNode.Parse(command.ArgumentsJson!)!.AsObject();
}
