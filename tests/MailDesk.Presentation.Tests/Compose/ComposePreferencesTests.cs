using MailDesk.Core.Compose;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Compose;

/// <summary>撰寫的偏好：預設值（含拼字檢查）、讀取與保存都經由同一組方法。</summary>
public sealed class ComposePreferencesTests
{
    private readonly InMemorySettingsStore _store = new();

    [Fact]
    public void Without_a_section_replies_are_inline_drafts_are_html_there_is_no_default_identity_and_spellcheck_is_on()
    {
        ComposePreferences preferences = ComposePreferences.Read(_store);

        Assert.False(preferences.ReplyInNewWindow);
        Assert.Equal(DraftFormat.Html, preferences.Format);
        Assert.Null(preferences.DefaultIdentity);
        Assert.True(preferences.Spellcheck);
    }

    [Fact]
    public void A_section_written_before_spellcheck_existed_keeps_spellcheck_on()
    {
        _store.Write(ComposePreferences.SectionName, new { ReplyInNewWindow = true });

        ComposePreferences preferences = ComposePreferences.Read(_store);

        Assert.True(preferences.ReplyInNewWindow);
        Assert.True(preferences.Spellcheck);
    }

    [Fact]
    public void Saving_writes_only_a_change_and_the_compose_entry_reads_the_saved_value()
    {
        Assert.True(ComposePreferences.Save(_store, ComposePreferences.Default with { Spellcheck = false, Format = DraftFormat.Plain }));
        Assert.False(ComposePreferences.Save(_store, ComposePreferences.Default with { Spellcheck = false, Format = DraftFormat.Plain }));

        Assert.Equal(1, _store.Writes[ComposePreferences.SectionName]);
        Assert.False(ComposePreferences.Read(_store).Spellcheck);
        Assert.Equal(DraftFormat.Plain, ComposePreferences.Read(_store).Format);
    }
}
