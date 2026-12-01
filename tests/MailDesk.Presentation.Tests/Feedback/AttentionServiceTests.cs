using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class AttentionServiceTests
{
    private readonly AttentionService _attention = new();

    [Fact]
    public void With_no_items_the_count_is_zero_and_nothing_is_shown()
    {
        Assert.Equal(0, _attention.Count);
        Assert.False(_attention.IsVisible);
    }

    [Fact]
    public void The_count_is_the_number_of_distinct_items()
    {
        _attention.Add("outbox", "message-1");
        _attention.Add("outbox", "message-1");
        _attention.Add("sync", "message-1");
        _attention.Add("sync", "folder-7");

        Assert.Equal(2, _attention.Count);
        Assert.True(_attention.IsVisible);
    }

    [Fact]
    public void An_item_registered_by_two_sources_counts_until_both_remove_it()
    {
        _attention.Add("outbox", "message-1");
        _attention.Add("sync", "message-1");

        _attention.Remove("outbox", "message-1");
        Assert.Equal(1, _attention.Count);

        _attention.Remove("sync", "message-1");
        Assert.Equal(0, _attention.Count);
        Assert.False(_attention.IsVisible);
    }

    [Fact]
    public void Removing_an_item_a_source_never_added_changes_nothing()
    {
        _attention.Add("outbox", "message-1");

        _attention.Remove("sync", "message-1");
        _attention.Remove("outbox", "message-2");

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void The_text_states_the_count_and_changes_are_reported_only_when_the_count_changes()
    {
        using var culture = new UiCultureScope("en");
        List<string?> changed = [];
        _attention.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _attention.Add("outbox", "message-1");
        _attention.Add("sync", "message-1");

        Assert.Equal("Needs attention: 1", _attention.Text);
        Assert.Equal([nameof(AttentionService.Count), nameof(AttentionService.IsVisible), nameof(AttentionService.Text)], changed);
    }
}
