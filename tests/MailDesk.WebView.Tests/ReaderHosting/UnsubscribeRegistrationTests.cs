using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>閱讀窗格的「退訂」的註冊：取得主視窗的服務，一鍵退訂是選用的。</summary>
public sealed class UnsubscribeRegistrationTests
{
    private static readonly ThreadMessage Newsletter = new(
        new MessageId(1),
        new EmailAddress(null, "news@lists.example.com"),
        [],
        [],
        DateTimeOffset.UnixEpoch,
        IsUnread: false,
        IsDraft: false,
        [],
        BodyAvailability.Available)
    {
        ListUnsubscribe = "<https://lists.example.com/u>, <mailto:leave@lists.example.com>",
        ListUnsubscribePost = "List-Unsubscribe=One-Click",
    };

    [Fact]
    public void The_registration_provides_one_shared_instance_that_uses_one_click_when_it_is_registered()
    {
        ServiceCollection services = Services();
        services.AddSingleton<IOneClickUnsubscriber>(new NeverUsedUnsubscriber());
        services.AddUnsubscribeInterface();
        using ServiceProvider provider = services.BuildServiceProvider();

        UnsubscribeActions actions = provider.GetRequiredService<UnsubscribeActions>();

        Assert.Same(actions, provider.GetRequiredService<UnsubscribeActions>());
        Assert.Equal(UnsubscribeMethodKind.OneClick, actions.MethodFor(Newsletter).Kind);
    }

    [Fact]
    public void Without_one_click_the_next_method_is_offered()
    {
        ServiceCollection services = Services();
        services.AddUnsubscribeInterface();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(UnsubscribeMethodKind.Mail, provider.GetRequiredService<UnsubscribeActions>().MethodFor(Newsletter).Kind);
    }

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        var confirmations = new ConfirmationService(new RecordingConfirmationPresenter());
        services.AddSingleton(confirmations);
        services.AddSingleton(new ToastService(TimeProvider.System, new SilentAnnouncer()));
        services.AddSingleton(new LinkConfirmation(confirmations, new RecordingOpener(), new RecordingClipboard(), new TrustedLinkDomains(new InMemorySettingsStore())));
        return services;
    }

    private sealed class SilentAnnouncer : IAnnouncer
    {
        public void Announce(string text)
        {
        }
    }

    private sealed class NeverUsedUnsubscriber : IOneClickUnsubscriber
    {
        public Task<OneClickUnsubscribeResult> UnsubscribeAsync(Uri target, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The registration test never unsubscribes.");
    }
}
