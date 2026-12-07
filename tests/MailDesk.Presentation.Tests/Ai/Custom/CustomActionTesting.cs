using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Tests.Ai.Reading;

namespace MailDesk.Presentation.Tests.Ai.Custom;

/// <summary>
/// 自訂動作的服務的替身：記錄每一次準備與預覽。閱讀範圍的準備得到只有一封來源郵件的請求（由閱讀助手的替身開始任務），
/// 解析的結果由測試指定；範本的預覽以閘道描述的端點建構（AI 尚未設定時為 <see langword="null"/>，與真正的服務相同）。
/// 草稿的範圍不在這些測試中使用。
/// </summary>
internal sealed class FakeCustomActionService(IAiGateway? gateway = null) : IAiCustomActionService
{
    public List<string> Calls { get; } = [];

    public List<(AiCustomAction Action, AiReadingScope Scope, AiReadingOptions Options)> Prepared { get; } = [];

    public List<(AiCustomActionDraft Draft, AiCustomActionScopes Scope, string Placeholder)> Previews { get; } = [];

    /// <summary>預覽時擲出的例外；為 <see langword="null"/> 時預覽成功。</summary>
    public Exception? PreviewFailure { get; set; }

    public AiThreadAnswer? Text { get; set; }

    public AiReplySuggestionsResult? Replies { get; set; }

    public Task<AiReadingRequest> PrepareAsync(AiCustomAction action, AiReadingScope scope, AiReadingOptions options, CancellationToken cancellationToken)
    {
        Calls.Add("prepare " + action.Name);
        Prepared.Add((action, scope, options));
        MessageId message = scope.Message ?? ReadingData.MessageOf(scope.Thread);
        return Task.FromResult(ReadingData.Request(
            AiAction.CustomAction,
            scope,
            options.Language,
            new AiReadingSource("m1", message, new EmailAddress("林小姐", "lin@example.com"), ReadingData.Sent, "Hello")));
    }

    public AiCustomDraftRequest PrepareForDraft(AiCustomAction action, AiCustomDraftInput input, AiOutputLanguage language, AiModelProfileId? model = null) =>
        throw new NotSupportedException();

    public Task<IAiTask> StartAsync(AiCustomDraftRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

    public AiThreadAnswer? ParseText(AiReadingRequest request, AiTaskSnapshot snapshot)
    {
        Calls.Add("parseText");
        return Text;
    }

    public AiReplySuggestionsResult? ParseReplies(AiTaskSnapshot snapshot)
    {
        Calls.Add("parseReplies");
        return Replies;
    }

    public string? ParseDraftText(AiTaskSnapshot snapshot) => throw new NotSupportedException();

    public AiRequestPreview? PreviewTemplate(AiCustomActionDraft draft, AiCustomActionScopes scope, AiOutputLanguage language, string placeholder)
    {
        Calls.Add("preview " + scope);
        Previews.Add((draft, scope, placeholder));
        if (PreviewFailure is { } failure)
        {
            throw failure;
        }

        if (gateway?.DescribeEndpoint(AiAction.CustomAction, draft.Model) is not { } endpoint)
        {
            return null;
        }

        var request = new AiModelRequest
        {
            Instructions = "Fixed rules for custom actions.",
            Messages = [AiMessage.User("<instructions>\n" + draft.Instructions.Trim() + "\n</instructions>\n\n<data>\n" + placeholder + "\n</data>")],
        };
        var definition = new AiTaskDefinition
        {
            Action = AiAction.CustomAction,
            Source = AiTaskSource.None,
            PromptVersion = "custom/test",
            Segments = [new AiTaskSegment("m1", request)],
        };
        return AiRequestPreview.For(endpoint, definition);
    }
}
