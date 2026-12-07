using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Ai.Compose;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Recipients;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// AI 撰寫助手的界線：它的型別（Core 的契約與差異比較、基礎設施的提示詞與任務、介面的面板模型與桌面的面板檢視）不參考寄送、凍結與寄件副本的命令、
/// 寄送的處理與撰寫命令、草稿服務與開啟撰寫檢視的入口、收件者欄位，也不設定寄件身分。撰寫助手只產生建議，
/// 採用時以編輯器的取代與插入、設定主旨修改草稿。
/// </summary>
public sealed class ComposeAssistantBoundaryTests
{
    private static readonly SideEffectRule[] Rules =
    [
        new(typeof(IComposeSendHandler)),
        new(typeof(ComposeCommands)),
        new(typeof(ISubmissionCommands)),
        new(typeof(ISendFreezer)),
        new(typeof(ISentCopyCommands)),
        new(typeof(IDraftService)),
        new(typeof(IComposeLauncher)),
        new(typeof(RecipientFieldsViewModel)),
        new(typeof(RecipientFieldViewModel)),
        new(typeof(IIdentityManager), [nameof(IIdentityManager.AddAsync), nameof(IIdentityManager.UpdateAsync), nameof(IIdentityManager.DeleteAsync)]),
        new(
            typeof(ComposeViewModel),
            [
                "set_" + nameof(ComposeViewModel.SelectedIdentity),
                "get_" + nameof(ComposeViewModel.Recipients),
                nameof(ComposeViewModel.SetLocked),
                nameof(ComposeViewModel.DiscardAsync),
                nameof(ComposeViewModel.AddFilesAsync),
            ]),
    ];

    private static readonly ForbiddenReferences Forbidden =
        ForbiddenReferences.From(Rules, typeof(StorageSchema).Assembly, typeof(IComposeLauncher).Assembly);

    public static TheoryData<string, string> Layers() => new()
    {
        { typeof(IAiComposeAssistant).Assembly.Location, "MailDesk.Core.Ai.Compose" },
        { typeof(AiComposeAssistant).Assembly.Location, "MailDesk.Infrastructure.Ai.Compose" },
        { typeof(AiComposeAssistantViewModel).Assembly.Location, "MailDesk.Presentation.Ai.Compose" },
        { typeof(Desktop.App).Assembly.Location, "MailDesk.Desktop.Ai.Compose" },
    };

    [Theory]
    [MemberData(nameof(Layers))]
    public void The_writing_assistant_has_no_path_to_sending_recipients_or_the_sending_identity(string assembly, string @namespace)
    {
        Assert.NotEmpty(SideEffectReferenceScanner.TypesInScope(assembly, name => name == @namespace));

        IReadOnlyList<string> violations = SideEffectReferenceScanner.Scan(assembly, name => name == @namespace, Forbidden);

        Assert.True(
            violations.Count == 0,
            "The writing assistant must not send, freeze, open drafts, or change the recipients or the sending identity:"
            + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_detection_sees_the_compose_view_sending_and_changing_its_identity()
    {
        // 撰寫命令本身（反例）會寄送：同一套規則在那裡找得到參考，證明規則與掃描有效
        IReadOnlyList<string> found = SideEffectReferenceScanner.Scan(
            typeof(ComposeCommands).Assembly.Location,
            name => name == "MailDesk.Presentation.Compose",
            ForbiddenReferences.From([new SideEffectRule(typeof(IComposeSendHandler)), new SideEffectRule(typeof(ComposeViewModel), ["set_" + nameof(ComposeViewModel.SelectedIdentity)])]));

        Assert.Contains(found, violation => violation.StartsWith("MailDesk.Presentation.Compose.ComposeCommands", StringComparison.Ordinal));
    }

    [Fact]
    public void The_infrastructure_part_is_also_under_the_rule_for_ai_types()
    {
        IReadOnlyList<string> guarded = SideEffectReferenceScanner.TypesInScope(typeof(StorageSchema).Assembly.Location, SideEffectRules.IsGuarded);

        Assert.Contains("MailDesk.Infrastructure.Ai.Compose.AiComposeAssistant", guarded);
        Assert.Contains("MailDesk.Infrastructure.Ai.Prompts.AiComposePrompts", guarded);
    }
}
