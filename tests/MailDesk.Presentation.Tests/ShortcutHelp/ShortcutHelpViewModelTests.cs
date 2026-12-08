using MailDesk.Presentation.Commands;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.ShortcutHelp;

public sealed class ShortcutHelpViewModelTests
{
    private static ShortcutHelpEntry Entry(ShortcutHelpViewModel help, string category, string title) =>
        help.Groups.Single(group => group.Category == category).Entries.Single(entry => entry.Title == title);

    [Fact]
    public void The_shortcut_opens_the_help_through_the_presenter()
    {
        CommandHarness harness = new();
        RecordingPresenter presenter = new();
        ShortcutHelpViewModel help = new(harness.Registry, harness.Shortcuts, presenter);
        help.BindCommand();

        harness.Press("Ctrl+/", CommandScope.Reading);

        Assert.True(help.IsOpen);
        Assert.Same(help, Assert.Single(presenter.Shown));
    }

    [Fact]
    public void Bindings_are_listed_by_category_with_every_active_key()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });
        ShortcutHelpViewModel help = new(harness.Registry, harness.Shortcuts, new RecordingPresenter());

        help.Open();

        Assert.Equal(["一般", "檢視", "工作區", "導覽", "清單", "閱讀", "編輯", "郵件", "撰寫", "格式", "行事曆"], help.Groups.Select(group => group.Category));
        Assert.Equal(["Delete", "Shift+3"], Entry(help, "郵件", "刪除").Shortcuts);
        Assert.Equal(["Ctrl+Shift+I", "G I"], Entry(help, "導覽", "前往收件匣").Shortcuts);
        Assert.Equal(["Down", "J"], Entry(help, "清單", "下一個討論串").Shortcuts);
    }

    [Fact]
    public void Commands_without_an_active_binding_are_not_listed()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        ShortcutHelpViewModel help = new(harness.Registry, harness.Shortcuts, new RecordingPresenter());

        help.Open();

        Assert.DoesNotContain(help.Groups.SelectMany(group => group.Entries), entry => entry.Title == "外觀：深色");
        Assert.DoesNotContain(help.Groups.SelectMany(group => group.Entries), entry => entry.Shortcuts.Count == 0);
        Assert.DoesNotContain(help.Groups, group => group.Entries.Count == 0);
    }

    [Fact]
    public void The_list_reflects_custom_bindings_and_the_single_key_switch_at_the_time_it_opens()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });
        ShortcutHelpViewModel help = new(harness.Registry, harness.Shortcuts, new RecordingPresenter());
        harness.Shortcuts.SetSingleKeyShortcuts(false);
        harness.Shortcuts.SetCustomBindings(CommandIds.ThemeDark, [Shortcut.Parse("Ctrl+Alt+D")]);

        help.Open();

        Assert.Equal(["Delete"], Entry(help, "郵件", "刪除").Shortcuts);
        Assert.Equal(["Ctrl+Alt+D"], Entry(help, "檢視", "外觀：深色").Shortcuts);
    }

    [Fact]
    public void The_title_comes_from_the_resources()
    {
        using UiCultureScope culture = new("en-US");
        CommandHarness harness = new();

        Assert.Equal("Keyboard shortcuts", new ShortcutHelpViewModel(harness.Registry, harness.Shortcuts, new RecordingPresenter()).Title);
    }
}
