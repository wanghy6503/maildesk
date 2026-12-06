using System.Reflection;
using MailDesk.Architecture.Tests.SideEffectSamples.Violating;
using MailDesk.Core.Operations;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Compose;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 沒有旁路：AI 的工具、代理迴圈、閘道與 MCP 伺服器的型別不參考任何會造成副作用的服務，
/// 模型唯一能造成變更的路徑是使用者確認的提案。另以測試組件中的反例確認偵測邏輯本身有效。
/// </summary>
public sealed class NoSideEffectBypassTests
{
    private const string ViolatingNamespace = "MailDesk.Architecture.Tests.SideEffectSamples.Violating";
    private const string AllowedNamespace = "MailDesk.Architecture.Tests.SideEffectSamples.Allowed";

    private static readonly Assembly Infrastructure = typeof(StorageSchema).Assembly;

    private static readonly ForbiddenReferences Forbidden =
        ForbiddenReferences.From(SideEffectRules.All, Infrastructure, typeof(IComposeLauncher).Assembly);

    public static TheoryData<string> ViolatingSamples =>
    [
        nameof(CallsSnoozeWrite),
        nameof(HoldsDraftService),
        nameof(ResolvesUndoHistory),
        nameof(ResolvesFolderManagementGenerically),
        nameof(DeletesContactInAsyncMethod),
        nameof(CapturesMailOperationsInLambda),
    ];

    [Fact]
    public void Ai_and_mcp_types_reference_no_service_with_side_effects()
    {
        IReadOnlyList<string> violations = SideEffectReferenceScanner.Scan(Infrastructure.Location, SideEffectRules.IsGuarded, Forbidden);

        Assert.True(
            violations.Count == 0,
            "Types in " + string.Join(" and ", SideEffectRules.GuardedNamespaces)
            + " must not reference services with side effects; only a proposal confirmed by the user may change the mailbox:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_rule_applies_to_the_mailbox_tools_and_policy()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(Infrastructure.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Ai.Access.MailboxTools", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Access.MailboxAccessPolicy", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Access.AiAccessAuditStore", guarded);
        Assert.Contains(guarded, name => name.StartsWith("MailDesk.Infrastructure.Ai.Access.MailboxTools+", StringComparison.Ordinal));
    }

    [Fact]
    public void The_rule_applies_to_the_ask_mailbox_agent_loop()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(Infrastructure.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Ai.Agent.AskMailboxAgent", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Agent.AskMailboxConversation", guarded);
        Assert.Contains(guarded, name => name.StartsWith("MailDesk.Infrastructure.Ai.Agent.AskMailboxConversation+", StringComparison.Ordinal));
    }

    [Fact]
    public void The_rule_applies_to_the_mcp_server_and_its_stdio_mode()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(Infrastructure.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Mcp.McpHttpHost", guarded);
        Assert.Contains("MailDesk.Infrastructure.Mcp.McpServerControl", guarded);
        Assert.Contains("MailDesk.Infrastructure.Mcp.McpStdioBridge", guarded);
        Assert.Contains(guarded, name => name.StartsWith("MailDesk.Infrastructure.Mcp.McpHttpHost+", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("MailDesk.Infrastructure.Ai", true)]
    [InlineData("MailDesk.Infrastructure.Ai.Access", true)]
    [InlineData("MailDesk.Infrastructure.Mcp.Server", true)]
    [InlineData("MailDesk.Infrastructure.AiTools", false)]
    [InlineData("MailDesk.Infrastructure.Storage", false)]
    [InlineData("", false)]
    public void Guarded_namespaces_include_their_sub_namespaces_only(string name, bool guarded) =>
        Assert.Equal(guarded, SideEffectRules.IsGuarded(name));

    [Fact]
    public void Implementations_of_the_services_are_forbidden_too()
    {
        Type[] types = Infrastructure.GetTypes();
        Type[] operations = [.. types.Where(type => !type.IsInterface && typeof(IMailOperations).IsAssignableFrom(type))];
        Type[] snooze = [.. types.Where(type => !type.IsInterface && typeof(ISnoozeService).IsAssignableFrom(type))];

        Assert.NotEmpty(operations);
        Assert.All(operations, type => Assert.Contains(ForbiddenReferences.NameOf(type), Forbidden.Types));
        Assert.NotEmpty(snooze);
        Assert.All(snooze, type =>
        {
            Assert.DoesNotContain(ForbiddenReferences.NameOf(type), Forbidden.Types);
            Assert.Contains(nameof(ISnoozeService.SnoozeAsync), Forbidden.Members[ForbiddenReferences.NameOf(type)]);
            Assert.DoesNotContain(nameof(ISnoozeService.GetAsync), Forbidden.Members[ForbiddenReferences.NameOf(type)]);
        });
    }

    [Theory]
    [MemberData(nameof(ViolatingSamples))]
    public void The_detection_finds_each_way_of_reaching_a_forbidden_service(string sample)
    {
        IReadOnlyList<string> violations = ScanSamples(ViolatingNamespace);

        Assert.Contains(violations, violation => violation.StartsWith($"{ViolatingNamespace}.{sample}", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_violating_sample_is_listed()
    {
        IEnumerable<string> topLevel = SideEffectReferenceScanner
            .TypesInScope(typeof(NoSideEffectBypassTests).Assembly.Location, name => name == ViolatingNamespace)
            .Where(name => !name.Contains('+', StringComparison.Ordinal))
            .Select(name => name[(ViolatingNamespace.Length + 1)..]);

        Assert.Equal(ViolatingSamples.Select(row => (string)row.Data).Order(StringComparer.Ordinal), topLevel.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Reading_members_of_a_partly_restricted_service_is_not_a_violation()
    {
        Assert.NotEmpty(SideEffectReferenceScanner.TypesInScope(typeof(NoSideEffectBypassTests).Assembly.Location, name => name == AllowedNamespace));
        Assert.Empty(ScanSamples(AllowedNamespace));
    }

    private static IReadOnlyList<string> ScanSamples(string @namespace) =>
        SideEffectReferenceScanner.Scan(typeof(NoSideEffectBypassTests).Assembly.Location, name => name == @namespace, Forbidden);
}
