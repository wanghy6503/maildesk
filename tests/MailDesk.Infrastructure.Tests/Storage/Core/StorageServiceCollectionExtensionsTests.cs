using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

public sealed class StorageServiceCollectionExtensionsTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Registered_storage_uses_the_profile_database_and_calls_participants_in_registration_order()
    {
        var order = new List<string>();
        IServiceCollection services = new ServiceCollection()
            .AddSingleton(ProfileLayout.Resolve(_scratch.Root))
            .AddSingleton<ILogger<MigrationRunner>>(NullLogger<MigrationRunner>.Instance)
            .AddSingleton<ILogger<StorageWriter>>(NullLogger<StorageWriter>.Instance)
            .AddSingleton<ITransactionParticipant>(new Participant("first", order))
            .AddSingleton<ITransactionParticipant>(new Participant("second", order))
            .AddStorageCore();
        var provider = new Resolver(services);

        MigrationResult migrated = provider.GetRequiredService<MigrationRunner>().Migrate();
        using var writer = provider.GetRequiredService<StorageWriter>();
        using var reader = provider.GetRequiredService<StorageReader>();
        await provider.GetRequiredService<IStorageWriter>().ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal(StorageSchema.LatestVersion, migrated.CurrentVersion);
        Assert.Equal(_scratch.DatabasePath, provider.GetRequiredService<StorageConnectionFactory>().DatabasePath);
        Assert.Same(writer, provider.GetRequiredService<IStorageWriter>());
        Assert.Same(writer, provider.GetRequiredService<IChangeSetFeed>());
        Assert.Same(reader, provider.GetRequiredService<IStorageReader>());
        Assert.Equal(["first", "second"], order);
    }

    private sealed class Participant(string name, List<string> order) : ITransactionParticipant
    {
        public void BeforeCommit(IWriteTransaction transaction) => order.Add(name);
    }

    /// <summary>只支援單例的實例、工廠與 <see cref="IEnumerable{T}"/> 的最小容器，足以解析儲存核心的註冊。</summary>
    private sealed class Resolver(IServiceCollection services) : IServiceProvider
    {
        private readonly Dictionary<ServiceDescriptor, object> _instances = [];

        public object? GetService(Type serviceType)
        {
            if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                Type element = serviceType.GetGenericArguments()[0];
                ServiceDescriptor[] all = [.. services.Where(descriptor => descriptor.ServiceType == element)];
                var array = Array.CreateInstance(element, all.Length);
                for (int index = 0; index < all.Length; index++)
                {
                    array.SetValue(Resolve(all[index]), index);
                }

                return array;
            }

            ServiceDescriptor? last = services.LastOrDefault(descriptor => descriptor.ServiceType == serviceType);
            return last is null ? null : Resolve(last);
        }

        private object Resolve(ServiceDescriptor descriptor)
        {
            if (!_instances.TryGetValue(descriptor, out object? instance))
            {
                instance = descriptor.ImplementationInstance
                    ?? descriptor.ImplementationFactory?.Invoke(this)
                    ?? throw new NotSupportedException($"{descriptor.ServiceType} is registered by type.");
                _instances[descriptor] = instance;
            }

            return instance;
        }
    }
}
