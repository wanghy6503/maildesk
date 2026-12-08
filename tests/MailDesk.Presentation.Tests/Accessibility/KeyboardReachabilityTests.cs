using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Accessibility;

/// <summary>
/// 沒有預設快捷鍵的命令以純鍵盤經命令選擇區到達：Ctrl+Shift+P 開啟、輸入命令的標題、Enter 執行。
/// 這裡確認輸入標題之後第一個（也就是 Enter 會執行的）項目就是那個命令，而且 Enter 真的執行它。
/// </summary>
public sealed class KeyboardReachabilityTests
{
    public static TheoryData<string> CommandsWithoutShortcut =>
    [
        CommandIds.AttentionOpen,
        CommandIds.AddAccount,
        CommandIds.AiAssistantToggle,
    ];

    [Theory]
    [MemberData(nameof(CommandsWithoutShortcut))]
    public void A_command_without_a_shortcut_is_reached_by_typing_its_title_in_the_palette_and_pressing_enter(string commandId)
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        RecordingPresenter presenter = new();
        CommandPaletteViewModel palette = new(harness.Commands, harness.Shortcuts, presenter);
        palette.BindCommand();

        Assert.Equal(KeyResolutionKind.Executed, harness.Press("Ctrl+Shift+P", CommandScope.List).Kind);
        Assert.True(palette.IsOpen);
        CommandPaletteItem listed = palette.Items.Single(item => item.CommandId == commandId);
        Assert.Equal(string.Empty, listed.ShortcutText);

        palette.FilterText = listed.Title;

        Assert.Equal(commandId, palette.SelectedItem?.CommandId);
        palette.ExecuteSelectedCommand.Execute(null);
        Assert.Contains(commandId, harness.ExecutedIds);
        Assert.False(palette.IsOpen);
    }
}
