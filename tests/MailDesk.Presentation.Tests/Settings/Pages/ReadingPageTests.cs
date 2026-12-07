using MailDesk.Core.Reading;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>「閱讀」頁：自動標為已讀的延遲經由主視窗閱讀區的擁有者保存；兩份放行清單可以檢視與移除，閱讀區加入的項目立即出現。</summary>
public sealed class ReadingPageTests : IDisposable
{
    private readonly InMemorySettingsStore _store = new();
    private readonly FakeAllowList _remote = new();
    private readonly TrustedLinkDomains _links;
    private readonly OperationHarness _operations = new(Ops.FolderView(Ops.Inbox));
    private readonly ReadingViewModel _reading;
    private readonly AutoMarkRead _autoMarkRead;

    public ReadingPageTests()
    {
        _links = new TrustedLinkDomains(_store);
        _reading = new ReadingViewModel(
            _operations.Workspace,
            _operations.List,
            new FakeThreadReader(),
            _operations.Directory,
            new FakeBodySource(),
            new FakeRenderer(),
            new FakeWatcher(),
            new FakeRemoteContent(),
            _operations.Confirmations,
            new FakeAttachmentFiles(),
            TimeProvider.System,
            new InlineSynchronizationContext());
        _autoMarkRead = new AutoMarkRead(_reading, _operations.Service, _operations.Settings, TimeProvider.System, new InlineSynchronizationContext(), _operations.Workspace, _operations.Failures.Add);
    }

    public void Dispose()
    {
        _autoMarkRead.Dispose();
        _reading.Dispose();
        _operations.Dispose();
    }

    [Fact]
    public void Choosing_a_delay_saves_it_through_the_automatic_marking_and_shows_it()
    {
        using var page = new ReadingPage(_autoMarkRead, _remote, _links);
        Assert.True(page.AutoMarkReadAvailable);
        Assert.Null(page.AutoMarkReadNote);
        Assert.Equal(AutoMarkReadDelay.HalfSecond, page.SelectedAutoMarkRead?.Value);

        page.SelectedAutoMarkRead = page.AutoMarkReadChoices.Single(option => option.Value == AutoMarkReadDelay.Manual);

        Assert.Equal(AutoMarkReadDelay.Manual, _autoMarkRead.Setting);
        Assert.Equal(AutoMarkReadDelay.Manual, _operations.Settings.Read(ReadingPreferences.SectionName, ReadingPreferences.Default).AutoMarkRead);
        Assert.Equal(AutoMarkReadDelay.Manual, page.SelectedAutoMarkRead?.Value);
    }

    [Fact]
    public void Allowed_senders_and_trusted_domains_are_listed_and_removing_one_removes_it_from_the_owner()
    {
        _remote.Allow("news@example.com");
        _remote.Allow("team@example.org");
        _links.Add("example.com");
        using var page = new ReadingPage(_autoMarkRead, _remote, _links);

        Assert.Equal(["news@example.com", "team@example.org"], page.AllowedSenders.Select(entry => entry.Value));
        Assert.Equal(["example.com"], page.TrustedDomains.Select(entry => entry.Value));
        Assert.True(page.HasAllowedSenders);
        Assert.Null(page.TrustedDomainsEmptyText);
        Assert.All(page.AllowedSenders, entry => Assert.Contains(entry.Value, entry.RemoveName, StringComparison.Ordinal));

        page.AllowedSenders[0].Remove.Execute(null);
        page.TrustedDomains[0].Remove.Execute(null);

        Assert.Equal(["team@example.org"], _remote.AllowedSenders);
        Assert.False(_links.Contains("example.com"));
        Assert.Equal(["team@example.org"], page.AllowedSenders.Select(entry => entry.Value));
        Assert.Empty(page.TrustedDomains);
        Assert.False(page.HasTrustedDomains);
        Assert.NotNull(page.TrustedDomainsEmptyText);
    }

    [Fact]
    public void A_sender_or_domain_allowed_from_the_reading_pane_appears_on_the_open_page()
    {
        using var page = new ReadingPage(_autoMarkRead, _remote, _links);
        Assert.Empty(page.AllowedSenders);

        _remote.Allow("news@example.com");
        _links.Add("example.org");

        Assert.Equal(["news@example.com"], page.AllowedSenders.Select(entry => entry.Value));
        Assert.Equal(["example.org"], page.TrustedDomains.Select(entry => entry.Value));
    }

    [Fact]
    public void With_sample_data_the_delay_is_unavailable_and_says_so_while_the_lists_still_work()
    {
        using var page = new ReadingPage(null, _remote, _links);

        Assert.False(page.AutoMarkReadAvailable);
        Assert.Null(page.SelectedAutoMarkRead);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, page.AutoMarkReadNote);
        Assert.True(page.RemoteContentAvailable);
    }

    [Fact]
    public void A_released_page_stops_listening_to_the_lists()
    {
        var page = new ReadingPage(_autoMarkRead, _remote, _links);
        page.Dispose();

        _remote.Allow("news@example.com");
        _links.Add("example.org");

        Assert.Empty(page.AllowedSenders);
        Assert.Equal(0, _remote.Subscribers);
    }

    private sealed class FakeAllowList : IRemoteContentAllowListEntries
    {
        private readonly List<string> _senders = [];
        private EventHandler? _changed;

        public event EventHandler? Changed
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public int Subscribers => _changed?.GetInvocationList().Length ?? 0;

        public IReadOnlyList<string> AllowedSenders => [.. _senders];

        public void Allow(string sender)
        {
            _senders.Add(sender);
            _changed?.Invoke(this, EventArgs.Empty);
        }

        public bool Remove(string senderAddress)
        {
            bool removed = _senders.Remove(senderAddress);
            _changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }
    }
}
