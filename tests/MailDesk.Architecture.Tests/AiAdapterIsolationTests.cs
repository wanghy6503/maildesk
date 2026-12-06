using System.Reflection;
using MailDesk.Architecture.Tests.AdapterFixtures;
using MailDesk.Architecture.Tests.AdapterFixtures.Gateway;
using MailDesk.Core.Ai;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// AI 的配接器只由閘道呼叫：產品組件中閘道的命名空間以外的型別，不得呼叫 <see cref="IAiProviderAdapter"/> 的成員
/// （也不得直接呼叫配接器實作它們的方法）。建構配接器的註冊不受限制。
/// </summary>
public sealed class AiAdapterIsolationTests
{
    private const string GatewayNamespace = "MailDesk.Infrastructure.Ai.Gateway";

    [Fact]
    public void Only_the_gateway_calls_the_ai_provider_adapters()
    {
        Assembly[] products = [.. DependencyRules.All.Select(rule => Assembly.Load(rule.AssemblyName))];

        List<string> violations = AiAdapterIsolation.FindViolations(products, GatewayNamespace);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_rule_reports_every_way_of_calling_an_adapter_outside_the_allowed_namespace()
    {
        List<string> violations = AiAdapterIsolation.FindViolations([typeof(AiAdapterIsolationTests).Assembly], typeof(AllowedCaller).Namespace!);

        string bypass = typeof(AdapterBypass).FullName!;
        Assert.Contains($"{bypass}.ThroughTheInterface uses {typeof(IAiProviderAdapter).FullName}.StreamAsync", violations);
        Assert.Contains($"{bypass}.ThroughTheKind uses {typeof(IAiProviderAdapter).FullName}.get_Kind", violations);
        Assert.Contains($"{bypass}.ThroughTheConcreteType uses {typeof(BypassAdapter).FullName}.ListModelsAsync", violations);
        Assert.Contains(violations, v => v.StartsWith($"{bypass}.ThroughAMethodGroup uses ", StringComparison.Ordinal) && v.EndsWith(".ListModelsAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("<ThroughAnAsyncMethod>", StringComparison.Ordinal) && v.EndsWith(".StreamAsync", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.StartsWith(typeof(AllowedCaller).FullName!, StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.StartsWith(typeof(BypassAdapter).FullName!, StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains(nameof(AdapterBypass.Construct), StringComparison.Ordinal));
    }
}
