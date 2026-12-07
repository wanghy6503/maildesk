using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Settings;

/// <summary>介面語言的擁有者：保存、變更通知，以及保存的偏好與這次執行生效的不同時需要重新啟動。</summary>
public sealed class LanguageSettingsTests
{
    private readonly InMemorySettingsStore _store = new();

    [Fact]
    public void Changing_the_language_saves_it_notifies_and_requires_a_restart_until_it_is_changed_back()
    {
        _store.Write(LanguagePreferences.SectionName, new LanguagePreferences { Language = InterfaceLanguage.English });
        var settings = new LanguageSettings(_store);
        int changes = 0;
        settings.Changed += (_, _) => changes++;

        Assert.Equal(InterfaceLanguage.English, settings.StartupLanguage);
        Assert.False(settings.RestartRequired);

        settings.Set(InterfaceLanguage.TraditionalChinese);
        Assert.Equal(InterfaceLanguage.TraditionalChinese, LanguagePreferences.Read(_store).Language);
        Assert.Equal(InterfaceLanguage.TraditionalChinese, settings.Current);
        Assert.True(settings.RestartRequired);
        Assert.Equal(InterfaceLanguage.English, settings.StartupLanguage);

        settings.Set(InterfaceLanguage.English);
        Assert.False(settings.RestartRequired);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Choosing_the_saved_language_again_writes_nothing()
    {
        var settings = new LanguageSettings(_store);
        int changes = 0;
        settings.Changed += (_, _) => changes++;

        settings.Set(InterfaceLanguage.System);

        Assert.Equal(InterfaceLanguage.System, settings.Current);
        Assert.False(_store.Writes.ContainsKey(LanguagePreferences.SectionName));
        Assert.Equal(0, changes);
    }
}
