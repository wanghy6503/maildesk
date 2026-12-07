using MailDesk.Core.Integration;
using MailDesk.Presentation.Integration;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Integration;

/// <summary>設定中心的「預設郵件程式」頁面：登錄的資料、現況的顯示、設為預設、移除註冊與失敗的說明。</summary>
public sealed class DefaultMailProgramPageTests
{
    private readonly FakeDefaultMailProgram _program = new();

    [Fact]
    public void The_page_is_registered_in_general_at_order_200_with_searchable_items()
    {
        using UiCultureScope culture = new("zh-TW");
        SettingsCenterPageDescriptor descriptor = DefaultMailProgramPage.Descriptor;

        Assert.Equal("defaultMailProgram", descriptor.Id);
        Assert.Equal(SettingsCategory.General, descriptor.Category);
        Assert.Equal(200, descriptor.Order);
        Assert.Equal("預設郵件程式", descriptor.Title());
        IReadOnlyList<SettingsSearchEntry> entries = descriptor.SearchEntries();
        Assert.Equal([DefaultMailProgramPage.StatusItemId, DefaultMailProgramPage.UnregisterItemId], entries.Select(entry => entry.ItemId));
        Assert.All(entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
            Assert.False(string.IsNullOrWhiteSpace(entry.Description));
        });
        Assert.Contains("mailto", entries[0].Keywords);
    }

    [Theory]
    [InlineData(DefaultMailProgramState.NotRegistered, "MailDesk 還沒有註冊為郵件程式。")]
    [InlineData(DefaultMailProgramState.RegisteredNotDefault, "MailDesk 已註冊為郵件程式，但不是預設的郵件程式。")]
    [InlineData(DefaultMailProgramState.Default, "MailDesk 是預設的郵件程式。")]
    public async Task Loading_shows_the_current_state(DefaultMailProgramState state, string expected)
    {
        using UiCultureScope culture = new("zh-TW");
        _program.Status = new DefaultMailProgramStatus(state, IsCurrentProfile: state != DefaultMailProgramState.NotRegistered);
        using var page = new DefaultMailProgramPage(_program);

        await page.LoadAsync();

        Assert.Equal(expected, page.StatusText);
        Assert.Null(page.ProfileNote);
        Assert.Equal(state != DefaultMailProgramState.NotRegistered, page.UnregisterCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_registration_for_another_profile_is_explained()
    {
        using UiCultureScope culture = new("zh-TW");
        _program.Status = new DefaultMailProgramStatus(DefaultMailProgramState.Default, IsCurrentProfile: false);
        using var page = new DefaultMailProgramPage(_program);

        await page.LoadAsync();

        Assert.Contains("另一個設定檔", page.ProfileNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Making_it_the_default_registers_then_opens_the_system_settings_and_refreshes()
    {
        using UiCultureScope culture = new("zh-TW");
        using var page = new DefaultMailProgramPage(_program);
        await page.LoadAsync();
        _program.StatusAfterRegister = new DefaultMailProgramStatus(DefaultMailProgramState.RegisteredNotDefault, IsCurrentProfile: true);

        page.RegisterCommand.Execute(null);

        Assert.Equal(["register", "settings"], _program.Calls);
        Assert.Equal(DefaultMailProgramState.RegisteredNotDefault, page.Status.State);
        Assert.Contains("選擇 MailDesk", page.Message, StringComparison.Ordinal);
        Assert.True(page.UnregisterCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failed_registration_does_not_open_the_system_settings()
    {
        using UiCultureScope culture = new("zh-TW");
        _program.RegisterResult = false;
        using var page = new DefaultMailProgramPage(_program);
        await page.LoadAsync();

        page.RegisterCommand.Execute(null);

        Assert.Equal(["register"], _program.Calls);
        Assert.Equal("無法寫入註冊，MailDesk 沒有成為郵件程式。", page.Message);
    }

    [Fact]
    public async Task When_the_system_settings_cannot_open_the_page_says_where_to_choose()
    {
        using UiCultureScope culture = new("zh-TW");
        _program.SettingsResult = false;
        using var page = new DefaultMailProgramPage(_program);
        await page.LoadAsync();

        page.RegisterCommand.Execute(null);

        Assert.Contains("預設應用程式", page.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_registration_refreshes_the_state()
    {
        using UiCultureScope culture = new("zh-TW");
        _program.Status = new DefaultMailProgramStatus(DefaultMailProgramState.Default, IsCurrentProfile: true);
        using var page = new DefaultMailProgramPage(_program);
        await page.LoadAsync();

        page.UnregisterCommand.Execute(null);

        Assert.Equal(["unregister"], _program.Calls);
        Assert.Equal(DefaultMailProgramState.NotRegistered, page.Status.State);
        Assert.Equal("已移除註冊。", page.Message);
        Assert.False(page.UnregisterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Checking_again_reads_a_choice_made_in_the_system_settings()
    {
        _program.Status = new DefaultMailProgramStatus(DefaultMailProgramState.RegisteredNotDefault, IsCurrentProfile: true);
        using var page = new DefaultMailProgramPage(_program);
        await page.LoadAsync();

        _program.Status = new DefaultMailProgramStatus(DefaultMailProgramState.Default, IsCurrentProfile: true);
        page.RefreshCommand.Execute(null);

        Assert.Equal(DefaultMailProgramState.Default, page.Status.State);
        Assert.True(await page.ConfirmLeaveAsync());
    }

    private sealed class FakeDefaultMailProgram : IDefaultMailProgram
    {
        public DefaultMailProgramStatus Status { get; set; } = new(DefaultMailProgramState.NotRegistered, IsCurrentProfile: false);

        public DefaultMailProgramStatus? StatusAfterRegister { get; set; }

        public bool RegisterResult { get; set; } = true;

        public bool SettingsResult { get; set; } = true;

        public List<string> Calls { get; } = [];

        public DefaultMailProgramStatus GetStatus() => Status;

        public bool Register()
        {
            Calls.Add("register");
            if (RegisterResult && StatusAfterRegister is { } status)
            {
                Status = status;
            }

            return RegisterResult;
        }

        public bool Unregister()
        {
            Calls.Add("unregister");
            Status = new DefaultMailProgramStatus(DefaultMailProgramState.NotRegistered, IsCurrentProfile: false);
            return true;
        }

        public bool OpenSystemSettings()
        {
            Calls.Add("settings");
            return SettingsResult;
        }
    }
}
