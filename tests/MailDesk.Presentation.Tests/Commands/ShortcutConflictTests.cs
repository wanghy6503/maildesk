using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutConflictTests
{
    private static ScopedShortcut Bind(string commandId, CommandScope scope, string shortcut) => new(commandId, scope, Shortcut.Parse(shortcut));

    [Fact]
    public void Two_commands_with_the_same_key_in_the_same_scope_are_an_error()
    {
        ScopedShortcut first = Bind("a", CommandScope.Window, "Ctrl+K");
        ScopedShortcut second = Bind("b", CommandScope.Window, "Ctrl+K");

        ShortcutConflict conflict = Assert.Single(ShortcutConflicts.Find([first, second]));

        Assert.Equal(ShortcutConflictKind.SameScope, conflict.Kind);
        Assert.True(conflict.IsError);
        Assert.Equal((first, second), (conflict.Binding, conflict.Other));
    }

    [Fact]
    public void Two_commands_with_the_same_sequence_in_the_same_scope_are_an_error()
    {
        ShortcutConflict conflict = Assert.Single(ShortcutConflicts.Find([Bind("a", CommandScope.List, "G I"), Bind("b", CommandScope.List, "G I")]));

        Assert.Equal(ShortcutConflictKind.SameScope, conflict.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_single_key_equal_to_the_first_key_of_another_sequence_in_the_same_scope_is_an_error(bool singleFirst)
    {
        ScopedShortcut single = Bind("a", CommandScope.Window, "G");
        ScopedShortcut sequence = Bind("b", CommandScope.Window, "G I");

        ShortcutConflict conflict = Assert.Single(ShortcutConflicts.Find(singleFirst ? [single, sequence] : [sequence, single]));

        Assert.Equal(ShortcutConflictKind.SingleKeyStartsSequence, conflict.Kind);
        Assert.True(conflict.IsError);
        Assert.Equal((single, sequence), (conflict.Binding, conflict.Other));
    }

    [Theory]
    [InlineData(CommandScope.Window, CommandScope.List)]
    [InlineData(CommandScope.Application, CommandScope.List)]
    [InlineData(CommandScope.Application, CommandScope.Window)]
    public void The_same_key_in_an_inner_and_an_outer_scope_shadows_the_outer_command(CommandScope outer, CommandScope inner)
    {
        ScopedShortcut outerBinding = Bind("outer", outer, "J");
        ScopedShortcut innerBinding = Bind("inner", inner, "J");

        ShortcutConflict conflict = Assert.Single(ShortcutConflicts.Find([outerBinding, innerBinding]));

        Assert.Equal(ShortcutConflictKind.Shadowed, conflict.Kind);
        Assert.False(conflict.IsError);
        Assert.Equal((innerBinding, outerBinding), (conflict.Binding, conflict.Other));
    }

    [Fact]
    public void The_same_key_in_sibling_regions_is_not_a_conflict()
    {
        Assert.Empty(ShortcutConflicts.Find([Bind("list", CommandScope.List, "J"), Bind("reading", CommandScope.Reading, "J")]));
    }

    [Fact]
    public void Different_keys_and_the_same_command_bound_twice_are_not_conflicts()
    {
        IReadOnlyList<ShortcutConflict> conflicts = ShortcutConflicts.Find(
        [
            Bind("a", CommandScope.Window, "Ctrl+K"),
            Bind("b", CommandScope.Window, "Ctrl+J"),
            Bind("c", CommandScope.Window, "G I"),
            Bind("d", CommandScope.Window, "G S"),
            Bind("e", CommandScope.List, "Ctrl+K"),
            Bind("e", CommandScope.List, "Ctrl+K"),
        ]);

        // 只有內層的 e 遮蔽外層的 a；同一個命令重複的綁定不算衝突
        Assert.Equal(2, conflicts.Count);
        Assert.All(conflicts, conflict => Assert.Equal(ShortcutConflictKind.Shadowed, conflict.Kind));
    }

    [Fact]
    public void A_single_key_in_one_scope_and_a_sequence_in_another_is_not_an_error()
    {
        Assert.DoesNotContain(
            ShortcutConflicts.Find([Bind("a", CommandScope.List, "G"), Bind("b", CommandScope.Window, "G I")]),
            conflict => conflict.IsError);
    }
}
