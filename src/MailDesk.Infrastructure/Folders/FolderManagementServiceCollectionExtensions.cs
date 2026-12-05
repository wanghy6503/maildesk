using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Folders;

/// <summary>把資料夾與標籤管理註冊進相依注入容器。</summary>
public static class FolderManagementServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IFolderManagement"/> 與它送出資料夾命令的入口。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有郵件儲存（<c>AddMailboxStorage</c>）、郵件操作（<c>AddMailOperations</c>）與帳號同步（<c>AddMailSync</c>）：
    /// 建立、更名與刪除由同步的監督者交給帳號的執行者，清空與全部標為已讀寫入操作日誌。
    /// 以範例資料啟動時不要註冊它，資料夾管理的命令會因為沒有執行者而不可用。
    /// </remarks>
    public static IServiceCollection AddFolderManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<FolderCommandRunner>(provider =>
            new SupervisorFolderCommandRunner(provider.GetRequiredService<MailSyncSupervisor>()));
        services.TryAddSingleton<IFolderManagement>(provider => new FolderManagement(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<MailStore>(),
            provider.GetRequiredService<IMailOperations>(),
            provider.GetRequiredService<OperationLog>(),
            provider.GetRequiredService<IMailSyncService>(),
            provider.GetRequiredService<FolderCommandRunner>(),
            provider.GetRequiredService<ILogger<FolderManagement>>()));
        return services;
    }
}
