using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class CommandRegistryTests
{
    private static CommandDefinition Define(string id, string category = "General", bool mail = false) =>
        new(id, id, category, null, CommandScope.Window, CommandTargetKind.None, mail);

    [Fact]
    public void Command_identifiers_must_be_unique()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new CommandRegistry([Define("a.one"), Define("a.one")]));

        Assert.Contains("a.one", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Commands_are_listed_in_registration_order_and_found_by_identifier()
    {
        CommandRegistry registry = new([Define("a.one"), Define("a.two")]);

        Assert.Equal(["a.one", "a.two"], registry.All.Select(definition => definition.Id));
        Assert.Equal("a.two", registry.Get("a.two").Id);
        Assert.True(registry.Contains("a.one"));
        Assert.False(registry.Contains("a.three"));
        Assert.Throws<KeyNotFoundException>(() => registry.Get("a.three"));
    }

    [Fact]
    public void Commands_are_grouped_by_category_in_order_of_first_appearance()
    {
        CommandRegistry registry = new([Define("a", "View"), Define("b", "Mail"), Define("c", "View")]);

        IReadOnlyList<CommandCategory> groups = registry.GroupByCategory();

        Assert.Equal(["View", "Mail"], groups.Select(group => group.Title));
        Assert.Equal(["a", "c"], groups[0].Commands.Select(definition => definition.Id));
    }

    [Fact]
    public void Binding_an_executor_again_replaces_the_previous_one()
    {
        CommandRegistry registry = new([Define("a.one")]);
        CommandDispatcher commands = new(registry, new FakeCommandContext());
        List<string> calls = [];

        registry.Bind("a.one", _ => calls.Add("first"));
        registry.Bind("a.one", _ => calls.Add("second"));
        commands.Execute("a.one");

        Assert.Equal(["second"], calls);
    }

    [Fact]
    public void Binding_an_unknown_command_is_an_error()
    {
        CommandRegistry registry = new([Define("a.one")]);

        Assert.Throws<KeyNotFoundException>(() => registry.Bind("a.missing", _ => { }));
    }

    [Fact]
    public void Completeness_check_lists_commands_with_neither_an_executor_nor_an_availability_rule()
    {
        CommandRegistry registry = new([Define("a.bound"), Define("a.unbound"), Define("mail.rule", mail: true)]);
        registry.Bind("a.bound", _ => { });

        Assert.Equal(["a.unbound"], registry.FindIncompleteCommands().Select(definition => definition.Id));

        registry.Bind("a.unbound", _ => { });

        Assert.Empty(registry.FindIncompleteCommands());
    }

    [Fact]
    public void Workspace_commands_are_complete_once_the_shell_binds_every_non_mail_command()
    {
        CommandRegistry registry = new(WorkspaceCommands.Create());

        Assert.All(registry.FindIncompleteCommands(), definition => Assert.False(definition.IsMailOperation));

        foreach (CommandDefinition definition in registry.FindIncompleteCommands())
        {
            registry.Bind(definition.Id, _ => { });
        }

        Assert.Empty(registry.FindIncompleteCommands());
    }
}
