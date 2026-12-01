using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.SampleData;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.SampleData;

public sealed class MailboxRegistrationTests
{
    [Fact]
    public void Without_sample_data_every_reading_interface_reports_no_accounts()
    {
        IServiceProvider provider = new Resolver(new ServiceCollection().AddMailboxReading());

        Assert.IsType<EmptyMailbox>(provider.GetRequiredService<IMailboxDirectory>());
        Assert.IsType<EmptyMailbox>(provider.GetRequiredService<IThreadListSource>());
        Assert.IsType<EmptyMailbox>(provider.GetRequiredService<IThreadReader>());
    }

    [Fact]
    public void Sample_data_replaces_the_default_whatever_the_registration_order()
    {
        var timeProvider = FixedTimeProvider.At(2026, 12, 24, 15, 30);
        IServiceCollection before = new ServiceCollection().AddSingleton<TimeProvider>(timeProvider).AddSampleMailbox().AddMailboxReading();
        IServiceCollection after = new ServiceCollection().AddSingleton<TimeProvider>(timeProvider).AddMailboxReading().AddSampleMailbox();

        foreach (IServiceCollection services in new[] { before, after })
        {
            IServiceProvider provider = new Resolver(services);
            var directory = provider.GetRequiredService<IMailboxDirectory>();
            Assert.IsType<SampleMailbox>(directory);
            Assert.Same(directory, provider.GetRequiredService<IThreadListSource>());
            Assert.Same(directory, provider.GetRequiredService<IThreadReader>());
        }
    }

    [Fact]
    public async Task The_empty_mailbox_has_no_accounts_threads_or_content()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var empty = new EmptyMailbox();

        MailboxDirectory directory = await empty.GetAsync(cancellationToken);
        using IThreadListQuery first = empty.Open(new MailboxView(MailboxViewKind.UnifiedInbox));
        using IThreadListQuery second = empty.Open(new MailboxView(MailboxViewKind.Starred));
        ThreadListPage page = await second.LoadMoreAsync(50, cancellationToken);

        Assert.Empty(directory.Accounts);
        Assert.Empty(page.Items);
        Assert.False(page.HasMore);
        Assert.Equal(second.Generation, page.Generation);
        Assert.True(second.Generation > first.Generation);
        Assert.Null(await empty.GetThreadAsync(new ThreadId(1), cancellationToken));
        Assert.Null(await empty.GetBodyAsync(new MessageId(1), cancellationToken));
    }

    /// <summary>
    /// 依註冊內容解析單例服務的最小容器：同一個服務以最後一筆註冊為準，與正式的容器相同。
    /// 測試只需要確認註冊的結果，不需要引入完整的相依注入實作。
    /// </summary>
    private sealed class Resolver(IServiceCollection services) : IServiceProvider
    {
        private readonly Dictionary<Type, object> _instances = [];

        public object? GetService(Type serviceType)
        {
            if (_instances.TryGetValue(serviceType, out object? existing))
            {
                return existing;
            }

            ServiceDescriptor? descriptor = services.LastOrDefault(d => d.ServiceType == serviceType);
            if (descriptor is null)
            {
                return null;
            }

            object instance = descriptor.ImplementationInstance
                ?? descriptor.ImplementationFactory?.Invoke(this)
                ?? Create(descriptor.ImplementationType!);
            _instances[serviceType] = instance;
            return instance;
        }

        private object Create(Type type)
        {
            var constructor = type.GetConstructors().Single();
            return constructor.Invoke([.. constructor.GetParameters().Select(p => GetService(p.ParameterType))]);
        }
    }
}
