using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Identities;

/// <summary>以郵件資料庫實作的寄件身分管理；每個寫入是一個互動優先級、來源為本機操作的交易。</summary>
public sealed class StorageIdentityManager : IIdentityManager
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly IdentityStore _store;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="store">身分的寫入。</param>
    public StorageIdentityManager(IStorageReader reader, IStorageWriter writer, IdentityStore store)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        _reader = reader;
        _writer = writer;
        _store = store;
    }

    public event EventHandler? Changed;

    public Task<IReadOnlyList<IdentityAccount>> ListAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(IdentityStore.List, cancellationToken);

    public Task<IdentityChangeResult> AddAsync(AccountId account, IdentityEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return WriteAsync(t => _store.Add(t, account, edit), cancellationToken);
    }

    public Task<IdentityChangeResult> UpdateAsync(IdentityId identity, IdentityEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return WriteAsync(t => _store.Update(t, identity, edit), cancellationToken);
    }

    public Task<IdentityChangeResult> DeleteAsync(IdentityId identity, CancellationToken cancellationToken = default) =>
        WriteAsync(t => _store.Delete(t, identity), cancellationToken);

    private async Task<IdentityChangeResult> WriteAsync(Func<IWriteTransaction, IdentityChangeResult> work, CancellationToken cancellationToken)
    {
        IdentityChangeResult result = await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }
}

/// <summary>寄件身分管理的相依注入註冊。</summary>
public static class IdentityManagementServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IdentityStore"/> 與 <see cref="IIdentityManager"/>（單一實例）。需要容器中已有郵件儲存的註冊
    /// （<see cref="MailStore"/>、<see cref="IStorageReader"/>、<see cref="IStorageWriter"/>）。已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddIdentityManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new IdentityStore(provider.GetRequiredService<MailStore>(), provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IIdentityManager>(provider => new StorageIdentityManager(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IdentityStore>()));
        return services;
    }
}
