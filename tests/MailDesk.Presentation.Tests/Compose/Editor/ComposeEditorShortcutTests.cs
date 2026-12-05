using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Compose.Editor;

/// <summary>
/// 以測試用的命令驗證按鍵到編輯器命令的路徑：焦點在編輯器（撰寫作用域、文字輸入）時，命令系統解析到的格式命令
/// 由命令的執行者以 <see cref="IComposeEditor.RunCommandAsync"/> 下發，文字編輯的組合鍵交還給頁面。
/// </summary>
public sealed class ComposeEditorShortcutTests
{
    private readonly FakeComposeEditor _editor = new();
    private readonly List<string> _windowCommands = [];
    private readonly ShortcutResolver _resolver;

    public ComposeEditorShortcutTests()
    {
        var registry = new CommandRegistry(
        [
            new CommandDefinition("test.bold", "Bold", "Test", null, CommandScope.Compose, CommandTargetKind.None),
            new CommandDefinition("test.underline", "Underline", "Test", null, CommandScope.Compose, CommandTargetKind.None),
            new CommandDefinition("test.markUnread", "Mark unread", "Test", null, CommandScope.Window, CommandTargetKind.None),
        ]);
        registry.Bind("test.bold", target => _ = _editor.RunCommandAsync(ComposeEditorCommand.ToggleBold));
        registry.Bind("test.underline", target => _ = _editor.RunCommandAsync(ComposeEditorCommand.ToggleUnderline));
        registry.Bind("test.markUnread", _ => _windowCommands.Add("test.markUnread"));
        var settings = new ShortcutSettings
        {
            CustomBindings = new Dictionary<string, IReadOnlyList<string>>
            {
                ["test.bold"] = ["Ctrl+B"],
                ["test.underline"] = ["Ctrl+U"],
                ["test.markUnread"] = ["Ctrl+U"],
            },
        };
        _resolver = new ShortcutResolver(
            new ShortcutService(registry, new InMemoryShortcutSettingsStore(settings)),
            new CommandDispatcher(registry, new FakeCommandContext()),
            TimeProvider.System);
        _editor.Start(ComposeEditorFormat.Html);
    }

    private KeyResolution Press(string chord, CommandScope scope) =>
        _resolver.Resolve(new KeyInput(KeyChord.Parse(chord), scope, IsTextInput: true));

    [Fact]
    public void A_format_shortcut_in_the_editor_runs_the_editor_command_and_is_not_passed_to_the_page()
    {
        KeyResolution resolution = Press("Ctrl+B", CommandScope.Compose);

        Assert.Equal(new KeyResolution(KeyResolutionKind.Executed, "test.bold"), resolution);
        Assert.True(resolution.IsHandled);
        Assert.Equal([ComposeEditorCommand.ToggleBold], _editor.Commands);
    }

    [Fact]
    public void A_compose_binding_shadows_the_same_key_of_the_window()
    {
        Assert.Equal("test.underline", Press("Ctrl+U", CommandScope.Compose).CommandId);
        Assert.Equal("test.markUnread", Press("Ctrl+U", CommandScope.List).CommandId);
        Assert.Equal([ComposeEditorCommand.ToggleUnderline], _editor.Commands);
        Assert.Equal(["test.markUnread"], _windowCommands);
    }

    [Theory]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+A")]
    [InlineData("Shift+Left")]
    [InlineData("B")]
    public void Text_editing_keys_are_passed_to_the_page(string chord)
    {
        Assert.Equal(KeyResolution.Unhandled, Press(chord, CommandScope.Compose));
        Assert.Empty(_editor.Commands);
    }
}
