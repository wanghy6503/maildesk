using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Snooze;

// 架構規則的反例：這些型別只供規則的偵測邏輯本身的測試掃描，不在產品中使用。
// 每個型別以一種不同的方式參考禁止的服務，偵測邏輯必須每一種都找到。

namespace MailDesk.Architecture.Tests.SideEffectSamples.Violating;

/// <summary>直接呼叫稍後處理的寫入方法。</summary>
public sealed class CallsSnoozeWrite(ISnoozeService snooze)
{
    public Task<SnoozeChange> RunAsync(ThreadId thread) => snooze.SnoozeAsync([thread], DateTimeOffset.MaxValue, CancellationToken.None);
}

/// <summary>只把草稿服務保存在屬性中（簽章與欄位的參考）。</summary>
public sealed class HoldsDraftService(IDraftService drafts)
{
    public IDraftService Drafts { get; } = drafts;
}

/// <summary>以 <c>typeof</c> 從容器取得復原的服務。</summary>
public static class ResolvesUndoHistory
{
    public static object? Resolve(IServiceProvider services) => services.GetService(typeof(IUndoHistory));
}

/// <summary>以泛型的型別引數取得資料夾管理。</summary>
public static class ResolvesFolderManagementGenerically
{
    public static T? Resolve<T>(IServiceProvider services)
        where T : class => services.GetService(typeof(T)) as T;

    public static object? Run(IServiceProvider services) => Resolve<IFolderManagement>(services);
}

/// <summary>在非同步方法中（編譯器產生的巢狀狀態機）呼叫聯絡人的寫入方法。</summary>
public sealed class DeletesContactInAsyncMethod(IContactBook contacts)
{
    public async Task<bool> RunAsync(ContactId contact)
    {
        await Task.Yield();
        return await contacts.DeleteAsync(contact);
    }
}

/// <summary>在 lambda 中取得郵件操作（編譯器產生的巢狀閉包型別）。</summary>
public static class CapturesMailOperationsInLambda
{
    public static Func<IServiceProvider, object?> Later() => services => services.GetService(typeof(IMailOperations));
}
