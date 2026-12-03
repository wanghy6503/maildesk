using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Reading;

public sealed class RemoteImageRegistrationTests
{
    [Fact]
    public async Task The_registration_provides_one_fetcher_for_the_whole_process()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddRemoteImages();
        await using ServiceProvider provider = services.BuildServiceProvider();

        IRemoteImageFetcher fetcher = provider.GetRequiredService<IRemoteImageFetcher>();

        Assert.IsType<RemoteImageFetcher>(fetcher);
        Assert.Same(fetcher, provider.GetRequiredService<IRemoteImageFetcher>());
    }

    [Fact]
    public async Task An_existing_fetcher_is_kept()
    {
        var services = new ServiceCollection();
        var existing = new NeverFetches();
        services.AddSingleton<IRemoteImageFetcher>(existing);
        services.AddRemoteImages();
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(existing, provider.GetRequiredService<IRemoteImageFetcher>());
    }

    private sealed class NeverFetches : IRemoteImageFetcher
    {
        public Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteImageResult(RemoteImageOutcome.Refused));
    }
}
