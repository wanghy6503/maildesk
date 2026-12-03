using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.SampleData;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.SampleData;

public sealed class MailboxRegistrationTests
{
    [Fact]
    public void Sample_data_serves_every_reading_interface_from_one_instance()
    {
        var timeProvider = FixedTimeProvider.At(2026, 12, 24, 15, 30);
        IServiceProvider provider = new Resolver(new ServiceCollection().AddSingleton<TimeProvider>(timeProvider).AddSampleMailbox());

        var directory = provider.GetRequiredService<IMailboxDirectory>();
        Assert.IsType<SampleMailbox>(directory);
        Assert.Same(directory, provider.GetRequiredService<IThreadListSource>());
        Assert.Same(directory, provider.GetRequiredService<IThreadReader>());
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
