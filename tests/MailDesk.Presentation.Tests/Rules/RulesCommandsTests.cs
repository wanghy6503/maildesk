using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>「管理規則」命令：開啟目前帳號的規則，沒有規則時說明原因。</summary>
public sealed class RulesCommandsTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Manage_rules_opens_the_rules_of_the_account_of_the_current_view()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var launcher = new RecordingLauncher();
        AccountId? current = Mail.Personal;
        RulesCommands.Bind(registry, launcher, () => current, _ => throw new InvalidOperationException("Unexpected reason."));

        var dispatcher = new CommandDispatcher(registry, new Commands.FakeCommandContext());
        Assert.True(dispatcher.Execute(CommandIds.ManageRules).IsAvailable);
        current = null;
        dispatcher.Execute(CommandIds.ManageRules);

        Assert.Equal([(Mail.Personal, (RuleId?)null), (null, null)], launcher.Opened);
        Assert.Equal("管理規則", registry.Get(CommandIds.ManageRules).Title);
    }

    [Fact]
    public void Without_rules_the_command_explains_that_sample_data_has_none()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var reasons = new List<string>();
        RulesCommands.Bind(registry, null, () => null, reasons.Add);

        new CommandDispatcher(registry, new Commands.FakeCommandContext()).Execute(CommandIds.ManageRules);

        Assert.Equal(["以範例資料啟動時沒有規則。"], reasons);
    }

    private sealed class RecordingLauncher : IRulesLauncher
    {
        public List<(AccountId? Account, RuleId? Rule)> Opened { get; } = [];

        public void Open(AccountId? account = null, RuleId? rule = null) => Opened.Add((account, rule));
    }
}
