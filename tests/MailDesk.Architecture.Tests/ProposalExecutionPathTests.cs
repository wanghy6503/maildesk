using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Compose;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 提案的執行路徑：介面層的 AI 型別中只有提案的執行者（與它的服務清單）參考會造成副作用的服務；
/// 執行者的採用只由提案卡片（使用者按下「採用」）與「在本次對話內記住」的自動採用呼叫。
/// </summary>
public sealed class ProposalExecutionPathTests
{
    private const string Executor = "MailDesk.Presentation.Ai.Proposals.AiProposalExecutor";
    private const string ExecutionServices = "MailDesk.Presentation.Ai.Proposals.AiProposalExecutionServices";

    private static readonly string Presentation = typeof(AiProposalExecutor).Assembly.Location;

    [Fact]
    public void Only_the_proposal_executor_references_services_with_side_effects_among_the_ai_interface_types()
    {
        ForbiddenReferences forbidden = ForbiddenReferences.From(SideEffectRules.All, typeof(StorageSchema).Assembly, typeof(IComposeLauncher).Assembly);

        IReadOnlyList<string> violations = SideEffectReferenceScanner.Scan(Presentation, IsAiInterface, forbidden);

        Assert.Contains(violations, violation => violation.StartsWith(Executor, StringComparison.Ordinal));
        Assert.DoesNotContain(violations, violation => !IsExecutor(violation));
    }

    [Fact]
    public void Only_the_card_and_the_remembered_auto_apply_run_proposals()
    {
        ForbiddenReferences running = ForbiddenReferences.From(
            [new SideEffectRule(typeof(AiProposalExecutor), [nameof(AiProposalExecutor.AcceptAsync), nameof(AiProposalExecutor.ApplyRememberedAsync)])]);
        string desktop = typeof(Desktop.App).Assembly.Location;

        IReadOnlyList<string> callers =
        [
            .. SideEffectReferenceScanner.Scan(Presentation, _ => true, running),
            .. SideEffectReferenceScanner.Scan(desktop, _ => true, running),
        ];

        Assert.NotEmpty(callers);
        Assert.All(callers, caller => Assert.True(
            caller.StartsWith("MailDesk.Presentation.Ai.Proposals.AiProposalCardViewModel", StringComparison.Ordinal)
                || caller.StartsWith("MailDesk.Presentation.Ai.Proposals.AiProposalAutoApply", StringComparison.Ordinal),
            caller));
    }

    private static bool IsAiInterface(string @namespace) =>
        @namespace == "MailDesk.Presentation.Ai" || @namespace.StartsWith("MailDesk.Presentation.Ai.", StringComparison.Ordinal);

    private static bool IsExecutor(string violation) =>
        violation.StartsWith(Executor + ":", StringComparison.Ordinal)
        || violation.StartsWith(Executor + "+", StringComparison.Ordinal)
        || violation.StartsWith(ExecutionServices + ":", StringComparison.Ordinal)
        || violation.StartsWith(ExecutionServices + "+", StringComparison.Ordinal);
}
