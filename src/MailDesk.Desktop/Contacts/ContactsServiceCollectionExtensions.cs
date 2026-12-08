using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Contacts;

/// <summary>把聯絡人的介面註冊進相依注入容器。</summary>
internal static partial class ContactsServiceCollectionExtensions
{
    /// <summary>註冊 <see cref="ContactsViewModel"/> 與檔案對話框。</summary>
    /// <remarks>
    /// 通訊錄（<c>AddContacts</c> 或 <c>AddContactSync</c>）在容器中時才有聯絡人；以範例資料啟動時沒有郵件資料庫，<see cref="ContactsViewModel"/> 解析為
    /// <see langword="null"/>，導覽軌不顯示聯絡人。容器中必須另有工作脈絡、回饋服務、介面執行緒的同步內容與獨立閱讀視窗
    /// （近期往來的討論串在獨立閱讀視窗開啟）。通訊錄的同步與帳號的名稱是選用的：沒有時不顯示同步的狀態與帳號。
    /// </remarks>
    public static IServiceCollection AddContactsInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IContactFiles, WpfContactFiles>();
        services.AddSingleton(provider =>
        {
            if (provider.GetService<IContactBook>() is not { } book || provider.GetService<IAddressBookContacts>() is not { } addressBooks)
            {
                return null!;
            }

            ILogger<ContactsViewModel> logger = provider.GetRequiredService<ILogger<ContactsViewModel>>();
            StandaloneReaderWindows readers = provider.GetRequiredService<StandaloneReaderWindows>();
            return new ContactsViewModel(new ContactsServices(
                addressBooks,
                book,
                provider.GetRequiredService<IContactFiles>(),
                provider.GetRequiredService<WorkspaceContext>(),
                provider.GetRequiredService<ConfirmationService>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetRequiredService<SynchronizationContext>())
            {
                ReportFailure = exception => ContactsWorkFailed(logger, exception),
                OpenThread = thread => readers.Open(thread),
                Sync = provider.GetService<IContactSync>(),
                Accounts = provider.GetService<IAccountProfiles>(),
            });
        });
        return services;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading the contacts or running a contacts action failed unexpectedly")]
    private static partial void ContactsWorkFailed(ILogger logger, Exception exception);
}
