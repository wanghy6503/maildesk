using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Reading.Links;

/// <summary>「這個網域不再詢問」的清單：列出、移除與變更通知。</summary>
public sealed class TrustedLinkDomainsTests
{
    private readonly InMemorySettingsStore _store = new();

    [Fact]
    public void Domains_are_listed_in_the_order_they_were_added_and_each_addition_notifies_once()
    {
        var domains = new TrustedLinkDomains(_store);
        int changes = 0;
        domains.Changed += (_, _) => changes++;

        domains.Add("example.com");
        domains.Add("example.com");
        domains.Add("xn--fiqs8s.example");

        Assert.Equal(["example.com", "xn--fiqs8s.example"], domains.Domains);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Removing_a_domain_asks_again_for_it_notifies_and_keeps_the_others()
    {
        var domains = new TrustedLinkDomains(_store);
        domains.Add("example.com");
        domains.Add("example.org");
        int changes = 0;
        domains.Changed += (_, _) => changes++;

        Assert.True(domains.Remove("example.com"));

        Assert.False(domains.Contains("example.com"));
        Assert.True(new TrustedLinkDomains(_store).Contains("example.org"));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Removing_a_domain_that_is_not_trusted_writes_nothing()
    {
        var domains = new TrustedLinkDomains(_store);
        domains.Add("example.com");
        int writes = _store.Writes[TrustedLinkDomains.SectionName];

        Assert.False(domains.Remove("example.net"));
        Assert.False(domains.Remove("EXAMPLE.COM"));

        Assert.Equal(writes, _store.Writes[TrustedLinkDomains.SectionName]);
    }
}
