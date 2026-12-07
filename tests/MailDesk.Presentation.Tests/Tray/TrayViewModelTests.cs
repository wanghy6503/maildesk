using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tray;

namespace MailDesk.Presentation.Tests.Tray;

/// <summary>系統匣與工作列徽章的呈現模型：提示文字、徽章的數字與上限，以及右鍵選單的四個動作。</summary>
public sealed class TrayViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly InMemorySettingsStore _store = new();
    private readonly FakeInboxUnreadCount _unread = new();
    private readonly RecordingLaunchShell _shell = new();
    private readonly RecordingShutdown _shutdown = new();
    private readonly CommandHarness _commands = new();
    private readonly TraySettingsService _settings;

    public TrayViewModelTests() => _settings = new TraySettingsService(_store);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Without_unread_mail_the_tooltip_is_the_product_name_and_there_is_no_badge()
    {
        using TrayViewModel view = Create();

        Assert.True(view.IsIconVisible);
        Assert.False(view.HasUnread);
        Assert.Equal("MailDesk", view.ToolTipText);
        Assert.Null(view.BadgeText);
        Assert.Null(view.BadgeDescription);
    }

    [Fact]
    public void The_unread_count_reaches_the_tooltip_the_badge_and_its_description()
    {
        using TrayViewModel view = Create();
        List<string> changed = [];
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        _unread.Unread = 7;

        Assert.True(view.HasUnread);
        Assert.Equal("MailDesk — 7 封未讀", view.ToolTipText);
        Assert.Equal("7", view.BadgeText);
        Assert.Equal("7 封未讀", view.BadgeDescription);
        Assert.Contains(nameof(TrayViewModel.BadgeText), changed);
        Assert.Contains(nameof(TrayViewModel.HasUnread), changed);
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    [InlineData(4321, "99+")]
    public void The_badge_shows_at_most_ninety_nine(int unread, string expected)
    {
        using TrayViewModel view = Create();

        _unread.Unread = unread;

        Assert.Equal(expected, view.BadgeText);
    }

    [Fact]
    public void The_badge_is_removed_when_the_mail_is_read()
    {
        using TrayViewModel view = Create();
        _unread.Unread = 3;

        _unread.Unread = 0;

        Assert.Null(view.BadgeText);
        Assert.Null(view.BadgeDescription);
        Assert.Equal("MailDesk", view.ToolTipText);
    }

    [Fact]
    public void Counting_nothing_hides_the_badge_and_keeps_the_number_out_of_the_tooltip()
    {
        using TrayViewModel view = Create();
        _unread.Unread = 12;

        _settings.SetBadgeCount(UnreadBadgeSource.None);

        Assert.Equal(0, view.UnreadCount);
        Assert.False(view.HasUnread);
        Assert.Null(view.BadgeText);
        Assert.Equal("MailDesk", view.ToolTipText);

        // 改回計數之後數字立刻回來，不必等下一次未讀變動
        _settings.SetBadgeCount(UnreadBadgeSource.InboxUnread);
        Assert.Equal(12, view.UnreadCount);
    }

    [Fact]
    public void Turning_the_icon_off_is_reported_to_the_tray()
    {
        using TrayViewModel view = Create();
        List<string> changed = [];
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        _settings.SetShowIcon(false);

        Assert.False(view.IsIconVisible);
        Assert.Contains(nameof(TrayViewModel.IsIconVisible), changed);
    }

    [Fact]
    public void The_menu_runs_the_existing_commands()
    {
        var center = new RecordingSettingsCenter();
        using TrayViewModel view = Create(center);

        view.ShowMainWindowCommand.Execute(null);
        view.NewMessageCommand.Execute(null);
        view.OpenSettingsCommand.Execute(null);
        view.ExitCommand.Execute(null);

        Assert.Equal(1, _shell.BroughtToFront);
        Assert.Equal([(CommandIds.Compose, null)], _commands.Executed);
        Assert.Equal([((string?)null, (string?)null)], center.Opened);
        Assert.Equal(1, _shutdown.Exits);
        Assert.Equal(_commands.Registry.Get(CommandIds.Compose).Title, view.NewMessageTitle);
    }

    [Fact]
    public void Without_a_settings_centre_the_settings_item_is_unavailable()
    {
        using TrayViewModel view = Create();

        Assert.False(view.OpenSettingsCommand.CanExecute(null));
    }

    [Fact]
    public void The_disposed_view_no_longer_follows_the_settings_or_the_unread_count()
    {
        TrayViewModel view = Create();
        List<string> changed = [];
        view.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        view.Dispose();

        _unread.Unread = 5;
        _settings.SetBadgeCount(UnreadBadgeSource.None);

        Assert.Equal(0, view.UnreadCount);
        Assert.Empty(changed);
    }

    private TrayViewModel Create(RecordingSettingsCenter? center = null) =>
        new(_settings, _unread, _shell, _shutdown, _commands.Commands, center);
}
