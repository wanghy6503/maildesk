using System.Text.Json;
using MailDesk.Core.Settings;

namespace MailDesk.Core.Tests.Settings;

public sealed class OperationPreferencesTests
{
    [Fact]
    public void Auto_mark_read_waits_half_a_second_by_default()
    {
        Assert.Equal(AutoMarkReadDelay.HalfSecond, ReadingPreferences.Default.AutoMarkRead);
        Assert.Equal(TimeSpan.FromSeconds(0.5), ReadingPreferences.Default.AutoMarkReadDelay);
    }

    [Theory]
    [InlineData(AutoMarkReadDelay.Immediate, 0)]
    [InlineData(AutoMarkReadDelay.HalfSecond, 0.5)]
    [InlineData(AutoMarkReadDelay.TwoSeconds, 2)]
    public void Each_delay_setting_names_the_time_to_wait(AutoMarkReadDelay setting, double seconds)
    {
        var preferences = new ReadingPreferences { AutoMarkRead = setting };

        Assert.Equal(TimeSpan.FromSeconds(seconds), preferences.AutoMarkReadDelay);
    }

    [Fact]
    public void Manual_has_no_delay_because_nothing_is_marked_automatically()
    {
        var preferences = new ReadingPreferences { AutoMarkRead = AutoMarkReadDelay.Manual };

        Assert.Null(preferences.AutoMarkReadDelay);
    }

    [Fact]
    public void The_reading_section_is_serialized_with_the_setting_name_alone()
    {
        string json = JsonSerializer.Serialize(new ReadingPreferences { AutoMarkRead = AutoMarkReadDelay.TwoSeconds });

        Assert.Equal("""{"AutoMarkRead":"TwoSeconds"}""", json);
        Assert.Equal(AutoMarkReadDelay.TwoSeconds, JsonSerializer.Deserialize<ReadingPreferences>(json)!.AutoMarkRead);
    }

    [Fact]
    public void Quick_actions_default_to_archive_delete_read_and_star()
    {
        Assert.Equal(
            [QuickAction.Archive, QuickAction.Delete, QuickAction.ToggleRead, QuickAction.ToggleStar],
            QuickActionPreferences.Default.Resolve());
    }

    [Fact]
    public void Quick_actions_keep_the_chosen_order()
    {
        var preferences = new QuickActionPreferences { Actions = [QuickAction.Move, QuickAction.MarkJunk] };

        Assert.Equal([QuickAction.Move, QuickAction.MarkJunk], preferences.Resolve());
    }

    [Fact]
    public void A_row_shows_at_most_four_quick_actions_and_never_the_same_one_twice()
    {
        var preferences = new QuickActionPreferences
        {
            Actions =
            [
                QuickAction.Archive,
                QuickAction.Archive,
                QuickAction.Delete,
                QuickAction.MarkJunk,
                QuickAction.Move,
                QuickAction.RemoveFromView,
            ],
        };

        Assert.Equal(
            [QuickAction.Archive, QuickAction.Delete, QuickAction.MarkJunk, QuickAction.Move],
            preferences.Resolve());
        Assert.Equal(4, QuickActionPreferences.Limit);
    }

    [Fact]
    public void The_quick_actions_section_is_serialized_with_action_names_and_round_trips()
    {
        var preferences = new QuickActionPreferences { Actions = [QuickAction.RemoveFromView, QuickAction.ToggleStar] };

        string json = JsonSerializer.Serialize(preferences);

        Assert.Equal("""{"Actions":["RemoveFromView","ToggleStar"]}""", json);
        Assert.Equal(preferences.Actions, JsonSerializer.Deserialize<QuickActionPreferences>(json)!.Actions);
    }
}
