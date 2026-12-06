using System.Reflection;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Compose;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 智慧整理不自動搬動、標記或刪除任何郵件：背景的處理、資料表與每日簡報在受約束的命名空間中，
/// 介面的清單列、卡片、設定分頁與簡報同樣不參考任何會造成副作用的服務。
/// </summary>
public sealed class SmartTriageSideEffectTests
{
    private const string PresentationNamespace = "MailDesk.Presentation.Ai.Triage";

    private static readonly Assembly Infrastructure = typeof(StorageSchema).Assembly;

    private static readonly Assembly Presentation = typeof(SmartTriageListDecorator).Assembly;

    private static readonly ForbiddenReferences Forbidden =
        ForbiddenReferences.From(SideEffectRules.All, Infrastructure, typeof(IComposeLauncher).Assembly);

    [Fact]
    public void The_background_triage_and_the_briefing_are_covered_by_the_side_effect_rule()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(Infrastructure.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Ai.Triage.SmartTriageWorker", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Triage.SmartTriageStore", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Triage.SmartTriageArrivalRecorder", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Triage.DailyBriefingService", guarded);
    }

    [Fact]
    public void The_triage_interface_references_no_service_with_side_effects()
    {
        Assert.NotEmpty(SideEffectReferenceScanner.TypesInScope(Presentation.Location, IsTriage));

        IReadOnlyList<string> violations = SideEffectReferenceScanner.Scan(Presentation.Location, IsTriage, Forbidden);

        Assert.True(
            violations.Count == 0,
            "The smart triage interface must not move, mark or delete mail:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    private static bool IsTriage(string @namespace) =>
        @namespace == PresentationNamespace || @namespace.StartsWith(PresentationNamespace + ".", StringComparison.Ordinal);
}
