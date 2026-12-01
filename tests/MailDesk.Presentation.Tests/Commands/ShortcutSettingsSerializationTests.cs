using System.Text.Json;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutSettingsSerializationTests
{
    [Fact]
    public void Settings_round_trip_through_System_Text_Json()
    {
        ShortcutSettings original = new()
        {
            Template = ShortcutTemplate.Gmail,
            SingleKeyShortcuts = false,
            CustomBindings = new Dictionary<string, IReadOnlyList<string>>
            {
                [CommandIds.Archive] = ["Ctrl+Shift+E", "G A"],
                [CommandIds.Sync] = [],
            },
        };

        string json = JsonSerializer.Serialize(original);
        ShortcutSettings restored = JsonSerializer.Deserialize<ShortcutSettings>(json)!;

        Assert.Equal(original.Template, restored.Template);
        Assert.Equal(original.SingleKeyShortcuts, restored.SingleKeyShortcuts);
        Assert.Equal(original.CustomBindings.Keys.Order(StringComparer.Ordinal), restored.CustomBindings.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Ctrl+Shift+E", "G A"], restored.CustomBindings[CommandIds.Archive]);
        Assert.Empty(restored.CustomBindings[CommandIds.Sync]);
    }

    [Fact]
    public void The_template_is_stored_by_name_and_the_derived_switch_is_not_stored()
    {
        string json = JsonSerializer.Serialize(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        Assert.Contains("\"Gmail\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(ShortcutSettings.SingleKeyShortcutsEnabled), json, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_settings_round_trip_with_the_switch_following_the_template()
    {
        ShortcutSettings restored = JsonSerializer.Deserialize<ShortcutSettings>(JsonSerializer.Serialize(new ShortcutSettings()))!;

        Assert.Equal(ShortcutTemplate.Outlook, restored.Template);
        Assert.Null(restored.SingleKeyShortcuts);
        Assert.False(restored.SingleKeyShortcutsEnabled);
        Assert.Empty(restored.CustomBindings);
    }

    [Fact]
    public void Missing_properties_fall_back_to_the_defaults()
    {
        ShortcutSettings restored = JsonSerializer.Deserialize<ShortcutSettings>("{}")!;

        Assert.Equal(ShortcutTemplate.Outlook, restored.Template);
        Assert.Empty(restored.CustomBindings);
    }
}
