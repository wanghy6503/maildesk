using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class CommandScopeTests
{
    [Theory]
    [InlineData(CommandScope.Navigation)]
    [InlineData(CommandScope.List)]
    [InlineData(CommandScope.Reading)]
    [InlineData(CommandScope.Assistant)]
    [InlineData(CommandScope.Compose)]
    [InlineData(CommandScope.Calendar)]
    public void A_region_chain_runs_from_the_region_through_the_window_to_the_application(CommandScope region)
    {
        Assert.Equal([region, CommandScope.Window, CommandScope.Application], region.Chain());
    }

    [Fact]
    public void The_window_chain_ends_at_the_application()
    {
        Assert.Equal([CommandScope.Window, CommandScope.Application], CommandScope.Window.Chain());
        Assert.Equal([CommandScope.Application], CommandScope.Application.Chain());
    }

    [Theory]
    [InlineData(CommandScope.Application, CommandScope.List, true)]
    [InlineData(CommandScope.Window, CommandScope.List, true)]
    [InlineData(CommandScope.List, CommandScope.List, true)]
    [InlineData(CommandScope.Application, CommandScope.Window, true)]
    [InlineData(CommandScope.List, CommandScope.Window, false)]
    [InlineData(CommandScope.List, CommandScope.Reading, false)]
    [InlineData(CommandScope.Reading, CommandScope.List, false)]
    [InlineData(CommandScope.Window, CommandScope.Application, false)]
    public void Outer_scopes_enclose_inner_scopes_and_regions_do_not_enclose_each_other(CommandScope outer, CommandScope inner, bool expected)
    {
        Assert.Equal(expected, outer.Encloses(inner));
    }
}
