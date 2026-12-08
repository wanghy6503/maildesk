using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Accessibility;

/// <summary>
/// 命令選擇區的每個項目都要有螢幕助讀程式念得出來的名稱；清單項目的預設名稱是整個資料物件的文字，對使用者沒有意義。
/// </summary>
public sealed class CommandPaletteNameTests
{
    private readonly CommandHarness _harness = new();
    private readonly RecordingPresenter _presenter = new();
    private readonly CommandPaletteViewModel _palette;

    public CommandPaletteNameTests()
    {
        _palette = new CommandPaletteViewModel(_harness.Commands, _harness.Shortcuts, _presenter);
        _palette.Open();
    }

    [Fact]
    public void Every_item_is_named_by_its_command_title_and_never_by_the_data_object()
    {
        Assert.NotEmpty(_palette.Items);
        Assert.All(_palette.Items, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.AutomationName));
            Assert.Contains(item.Title, item.AutomationName, StringComparison.Ordinal);
            Assert.DoesNotContain('{', item.AutomationName);
            Assert.DoesNotContain(nameof(CommandPaletteItem), item.AutomationName, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void An_item_with_a_shortcut_reads_the_shortcut_as_part_of_its_name()
    {
        CommandPaletteItem item = _palette.Items.First(candidate => !string.IsNullOrEmpty(candidate.ShortcutText));

        Assert.Contains(item.ShortcutText, item.AutomationName, StringComparison.Ordinal);
    }

    [Fact]
    public void An_item_without_a_shortcut_is_named_by_its_title_alone()
    {
        CommandPaletteItem item = _palette.Items.First(candidate => string.IsNullOrEmpty(candidate.ShortcutText));

        Assert.Equal(item.Title, item.AutomationName);
    }
}
