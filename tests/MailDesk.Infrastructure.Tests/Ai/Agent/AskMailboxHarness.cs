using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Agent;
using MailDesk.Infrastructure.Ai.Agent;
using MailDesk.Infrastructure.Tests.Ai.Access;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Agent;

/// <summary>工具呼叫的腳本：呼叫識別碼、工具名稱與參數的 JSON。</summary>
internal sealed record ScriptedCall(string Id, string Tool, string Arguments);

/// <summary>
/// 「詢問信箱」的測試環境：真正的閘道（本機端點、不需要同意）與可以編寫回應的假的模型用戶端，加上真正的信箱工具
/// （記憶體中的郵件資料庫、記錄提案的假的提案入口）。模型設定檔預設宣告工具呼叫。
/// </summary>
internal sealed class AskMailboxHarness : IDisposable
{
    public AskMailboxHarness(AiModelCapabilities capabilities = AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting | AiModelCapabilities.ToolUse)
    {
        Model = Gateway.AddLocalModel(maxOutput: 1000, capabilities: capabilities);
    }

    public static CultureInfo English { get; } = CultureInfo.GetCultureInfo("en-US");

    public AiGatewayFixture Gateway { get; } = new();

    public MailboxAccessFixture Mailbox { get; } = new();

    public AiModelProfile Model { get; }

    /// <summary>假的模型用戶端（OpenAI 相容的配接器）；每一輪取出一個排好的回應。</summary>
    public FakeAiAdapter Client => Gateway.Adapter;

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public AskMailboxAgent Agent(AskMailboxLimits? limits = null) =>
        new(Gateway.Gateway, Mailbox.Tools, limits ?? AskMailboxLimits.Default, NullLogger<AskMailboxAgent>.Instance);

    /// <summary>以英文提問並收集進行中的通知。</summary>
    public static async Task<(AskMailboxAnswer Answer, List<AskMailboxProgress> Progress)> AskAsync(
        IAskMailboxConversation conversation,
        string question,
        CancellationToken? cancellationToken = null,
        Action<AskMailboxProgress>? also = null)
    {
        var progress = new List<AskMailboxProgress>();
        AskMailboxAnswer answer = await conversation.AskAsync(
            question,
            English,
            update =>
            {
                lock (progress)
                {
                    progress.Add(update);
                }

                also?.Invoke(update);
            },
            cancellationToken ?? Token);
        return (answer, progress);
    }

    /// <summary>模型要求呼叫工具（一輪中可以多個），回報用量並以「工具」結束；助手訊息另帶 <paramref name="extra"/>。</summary>
    public static FakeBehavior Calls(IReadOnlyList<ScriptedCall> calls, AiUsage? usage = null, IReadOnlyList<AiContent>? extra = null, AiFinishReason reason = AiFinishReason.ToolUse)
    {
        List<AiStreamEvent> events = [.. calls.Select(call => new AiToolCallRequested(call.Id, call.Tool, call.Arguments))];
        if (usage is not null)
        {
            events.Add(new AiUsageReported(usage));
        }

        events.Add(new AiResponseCompleted(
            reason,
            new AiMessage(AiRole.Assistant, [.. extra ?? [], .. calls.Select(call => new AiToolCallContent(call.Id, call.Tool, call.Arguments))])));
        return FakeAiAdapter.Sequence([.. events]);
    }

    /// <summary>一輪只要求一個工具。</summary>
    public static FakeBehavior Call(string id, string tool, string arguments = "{}", AiUsage? usage = null) =>
        Calls([new ScriptedCall(id, tool, arguments)], usage ?? new AiUsage(100, 10));

    /// <summary>以文字正常結束。</summary>
    public static FakeBehavior Answer(string text, AiUsage? usage = null) => FakeAiAdapter.Reply(text, usage ?? new AiUsage(100, 20));

    public void Dispose()
    {
        Gateway.Dispose();
        Mailbox.Dispose();
    }
}
