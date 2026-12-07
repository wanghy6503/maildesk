using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Tests.Backup;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>「語言」頁：選擇立即保存、說明需要重新啟動、「立即重新啟動」呼叫重新啟動的服務。</summary>
public sealed class LanguagePageTests
{
    private readonly InMemorySettingsStore _store = new();
    private readonly FakeApplicationRestart _restart = new();

    [Fact]
    public void Choosing_a_language_saves_it_at_once_and_asks_for_a_restart_only_while_it_differs_from_this_session()
    {
        var settings = new LanguageSettings(_store);
        using var page = new LanguagePage(settings, _restart);
        List<string?> changes = [];
        page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.Equal(InterfaceLanguage.System, page.SelectedLanguage.Value);
        Assert.False(page.RestartRequired);
        Assert.False(page.CanRestartNow);
        Assert.False(page.RestartNowCommand.CanExecute(null));

        page.SelectedLanguage = page.Languages.Single(option => option.Value == InterfaceLanguage.English);

        Assert.Equal(InterfaceLanguage.English, LanguagePreferences.Read(_store).Language);
        Assert.True(page.RestartRequired);
        Assert.True(page.CanRestartNow);
        Assert.True(page.RestartNowCommand.CanExecute(null));
        Assert.NotEmpty(changes);
        Assert.Equal(0, _restart.Restarts);

        page.SelectedLanguage = page.Languages.Single(option => option.Value == InterfaceLanguage.System);
        Assert.False(page.RestartRequired);
    }

    [Fact]
    public void Restart_now_calls_the_restart_service_and_explains_when_it_cannot_restart()
    {
        using var page = new LanguagePage(new LanguageSettings(_store), _restart);
        page.SelectedLanguage = page.Languages.Single(option => option.Value == InterfaceLanguage.TraditionalChinese);

        page.RestartNowCommand.Execute(null);
        Assert.Equal(1, _restart.Restarts);
        Assert.Null(page.Message);

        _restart.Succeeds = false;
        page.RestartNowCommand.Execute(null);
        Assert.Equal(2, _restart.Restarts);
        Assert.Equal(SettingsStrings.Get("Language.RestartFailed"), page.Message);
    }

    [Fact]
    public void Without_a_restart_service_the_page_only_explains_that_the_change_applies_after_restarting()
    {
        using var page = new LanguagePage(new LanguageSettings(_store), restart: null);

        page.SelectedLanguage = page.Languages.Single(option => option.Value == InterfaceLanguage.English);

        Assert.True(page.RestartRequired);
        Assert.False(page.CanRestartNow);
        Assert.False(page.RestartNowCommand.CanExecute(null));
    }

    [Fact]
    public void Every_language_option_is_named_and_the_page_is_described_for_search()
    {
        using var page = new LanguagePage(new LanguageSettings(_store), _restart);

        Assert.Equal([InterfaceLanguage.System, InterfaceLanguage.TraditionalChinese, InterfaceLanguage.English], page.Languages.Select(option => option.Value));
        Assert.All(page.Languages, option => Assert.False(string.IsNullOrWhiteSpace(option.Text)));
        Assert.Equal([LanguagePage.InterfaceLanguageItem], LanguagePage.Descriptor.SearchEntries().Select(entry => entry.ItemId));
    }
}
