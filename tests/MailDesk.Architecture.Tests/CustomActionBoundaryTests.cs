using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Infrastructure.Ai.Custom;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Ai.Custom;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Compose;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 自訂動作的界線：它的型別（Core 的契約、基礎設施的執行服務、介面的管理分頁，以及在草稿上執行自訂動作的撰寫助手）不定義任何工具、不建立或執行提案、
/// 不參考信箱的工具、存取政策與授權的預設，也不參考任何會造成副作用的服務。自訂動作只是提示詞的範本，結果只是文字或建議回覆。
/// </summary>
public sealed class CustomActionBoundaryTests
{
    private static readonly SideEffectRule[] Rules =
    [
        .. SideEffectRules.All,
        new(typeof(AiToolDefinition)),
        new(typeof(IAiProposalSink)),
        new(typeof(AiProposalExecutor)),
        new(typeof(IMailboxTools)),
        new(typeof(IMailboxAccessPolicy)),
        new(typeof(IMailboxGrantDefaults)),
    ];

    private static readonly ForbiddenReferences Forbidden =
        ForbiddenReferences.From(Rules, typeof(StorageSchema).Assembly, typeof(IComposeLauncher).Assembly);

    public static TheoryData<string, string> Layers() => new()
    {
        { typeof(IAiCustomActionService).Assembly.Location, "MailDesk.Core.Ai.Custom" },
        { typeof(AiCustomActionService).Assembly.Location, "MailDesk.Infrastructure.Ai.Custom" },
        { typeof(AiCustomActionsPageViewModel).Assembly.Location, "MailDesk.Presentation.Ai.Custom" },
        { typeof(AiComposeAssistantViewModel).Assembly.Location, "MailDesk.Presentation.Ai.Compose" },
    };

    [Theory]
    [MemberData(nameof(Layers))]
    public void Custom_actions_have_no_tools_proposals_access_policy_or_side_effects(string assembly, string @namespace)
    {
        Assert.NotEmpty(SideEffectReferenceScanner.TypesInScope(assembly, name => name == @namespace));

        IReadOnlyList<string> violations = SideEffectReferenceScanner.Scan(assembly, name => name == @namespace, Forbidden);

        Assert.True(
            violations.Count == 0,
            "Custom actions must not define tools, create or run proposals, change the access policy or grants, or reach any service with side effects:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_detection_sees_the_tools_and_the_proposals_where_they_are_used()
    {
        // 「詢問信箱」的代理迴圈（反例）定義工具並建立提案：同一套規則在那裡找得到參考，證明規則與掃描有效
        IReadOnlyList<string> found = SideEffectReferenceScanner.Scan(
            typeof(StorageSchema).Assembly.Location,
            name => name == "MailDesk.Infrastructure.Ai.Agent" || name == "MailDesk.Infrastructure.Ai.Access",
            ForbiddenReferences.From([new SideEffectRule(typeof(AiToolDefinition)), new SideEffectRule(typeof(IAiProposalSink))]));

        Assert.Contains(found, violation => violation.Contains(nameof(AiToolDefinition), StringComparison.Ordinal));
        Assert.Contains(found, violation => violation.Contains(nameof(IAiProposalSink), StringComparison.Ordinal));
    }

    [Fact]
    public void The_infrastructure_part_is_also_under_the_rule_for_ai_types()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(typeof(StorageSchema).Assembly.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Ai.Custom.AiCustomActionService", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Prompts.AiCustomActionPrompts", guarded);
    }
}
