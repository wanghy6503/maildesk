using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthRegistrationTests
{
    [Fact]
    public void Registration_provides_the_OAuth_components_as_singletons_sharing_one_token_manager()
    {
        using var storage = new TestStorage();
        ServiceCollection services = Prerequisites(storage);

        services.AddOAuth();
        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.IsType<OAuthAuthorizer>(provider.GetRequiredService<IOAuthAuthorizer>());
        Assert.IsType<OAuthClientRegistry>(provider.GetRequiredService<IOAuthClientRegistry>());
        Assert.IsType<MailCredentialSource>(provider.GetRequiredService<IMailCredentialSource>());
        Assert.IsType<ShellSystemBrowser>(provider.GetRequiredService<ISystemBrowser>());
        Assert.Same(provider.GetRequiredService<OAuthTokenManager>(), provider.GetRequiredService<OAuthTokenManager>());
        Assert.Same(provider.GetRequiredService<IMailCredentialSource>(), provider.GetRequiredService<IMailCredentialSource>());
    }

    [Fact]
    public void Browser_registered_beforehand_is_kept()
    {
        using var storage = new TestStorage();
        ServiceCollection services = Prerequisites(storage);
        var browser = new FakeBrowser();
        services.AddSingleton<ISystemBrowser>(browser);

        services.AddOAuth();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(browser, provider.GetRequiredService<ISystemBrowser>());
    }

    private static ServiceCollection Prerequisites(TestStorage storage)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        services.AddSingleton<IStorageWriter>(storage);
        services.AddSingleton<IStorageReader>(storage);
        return services;
    }
}
