using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Sending;

/// <summary>送出前倒數的設定：預設 5 秒、只接受 0、5、10、20、30 秒，設定檔中的其他值退回預設。</summary>
public sealed class SendingPreferencesTests
{
    [Fact]
    public void Without_a_section_the_countdown_is_five_seconds()
    {
        Assert.Equal(5, SendingPreferences.Read(new InMemorySettingsStore()).EffectiveUndoSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(30)]
    public void Each_choice_is_saved_and_read_back(int seconds)
    {
        var settings = new InMemorySettingsStore();

        SendingPreferences.WriteUndoSeconds(settings, seconds);

        Assert.Equal(seconds, SendingPreferences.Read(settings).EffectiveUndoSeconds);
        Assert.Equal(1, settings.Writes[SendingPreferences.SectionName]);
    }

    [Fact]
    public void Other_values_are_refused_when_saving_and_ignored_when_reading()
    {
        var settings = new InMemorySettingsStore();
        settings.Write(SendingPreferences.SectionName, new SendingPreferences { UndoSeconds = 7 });

        Assert.Throws<ArgumentOutOfRangeException>(() => SendingPreferences.WriteUndoSeconds(settings, 7));
        Assert.Equal(5, SendingPreferences.Read(settings).EffectiveUndoSeconds);
    }
}
