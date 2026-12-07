using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Conversion;

namespace MailDesk.Infrastructure.Tests.Storage.Reading;

/// <summary>遠端內容的放行清單：加入、列出、移除與變更通知，位址不分大小寫與前後空白。</summary>
public sealed class SettingsRemoteContentAllowListTests
{
    private readonly MemorySettingsStore _store = new();

    [Fact]
    public void Allowed_senders_are_listed_in_the_order_they_were_added_and_each_addition_notifies_once()
    {
        var list = new SettingsRemoteContentAllowList(_store);
        int changes = 0;
        list.Changed += (_, _) => changes++;

        list.Allow(" News@Example.com ");
        list.Allow("news@example.com");
        list.Allow("team@example.org");

        Assert.Equal(["news@example.com", "team@example.org"], list.AllowedSenders);
        Assert.Equal(2, changes);
        Assert.Equal(2, _store.Writes);
    }

    [Fact]
    public void Removing_a_sender_stops_allowing_it_notifies_and_is_kept_in_the_settings()
    {
        var list = new SettingsRemoteContentAllowList(_store);
        list.Allow("news@example.com");
        list.Allow("team@example.org");
        int changes = 0;
        list.Changed += (_, _) => changes++;

        Assert.True(list.Remove("NEWS@example.com "));

        Assert.False(list.Allows("news@example.com"));
        Assert.True(list.Allows("team@example.org"));
        Assert.Equal(1, changes);
        Assert.Equal(["team@example.org"], ((IRemoteContentAllowListEntries)new SettingsRemoteContentAllowList(_store)).AllowedSenders);
    }

    [Fact]
    public void Removing_a_sender_that_is_not_allowed_writes_nothing_and_does_not_notify()
    {
        var list = new SettingsRemoteContentAllowList(_store);
        list.Allow("team@example.org");
        int writes = _store.Writes;
        int changes = 0;
        list.Changed += (_, _) => changes++;

        Assert.False(list.Remove("other@example.net"));
        Assert.False(list.Remove("   "));

        Assert.Equal(writes, _store.Writes);
        Assert.Equal(0, changes);
    }
}
