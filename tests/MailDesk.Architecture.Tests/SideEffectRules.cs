using System.Reflection;
using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Contacts;
using MailDesk.Core.Invites;
using MailDesk.Core.Operations;
using MailDesk.Core.Reading;
using MailDesk.Core.Reminders;
using MailDesk.Core.Rules;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Reminders;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Invites.Calendar;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Presentation.Compose;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 一個會造成副作用的服務。<paramref name="Members"/> 為 <see langword="null"/> 時整個型別都不得參考（包含注入、欄位與 <c>typeof</c>）；
/// 否則只有列出的成員（寫入的方法）不得呼叫或取用，讀取的成員可以使用。
/// </summary>
/// <param name="Service">服務的介面。實作它的類別一併套用同樣的規則。</param>
/// <param name="Members">不得使用的成員名稱；<see langword="null"/> 表示整個型別。</param>
internal sealed record SideEffectRule(Type Service, IReadOnlyList<string>? Members = null);

/// <summary>
/// AI 的工具、代理迴圈、閘道與 MCP 伺服器不得參考的服務：模型只能經由「提案加上使用者確認」造成副作用，
/// 執行提案的型別必須放在這些命名空間之外，由介面的確認命令使用。新增有副作用的服務時加進 <see cref="All"/>。
/// </summary>
internal static class SideEffectRules
{
    /// <summary>受規則約束的命名空間（含子命名空間）。</summary>
    public static readonly IReadOnlyList<string> GuardedNamespaces = ["MailDesk.Infrastructure.Ai", "MailDesk.Infrastructure.Mcp"];

    public static readonly IReadOnlyList<SideEffectRule> All =
    [
        // 郵件操作、復原與資料夾管理：封存、刪除、搬移、標記、標籤與它們的復原
        new(typeof(IMailOperations)),
        new(typeof(IUndoHistory)),
        new(typeof(IFolderManagement)),

        // 草稿的寫入與撰寫視窗
        new(typeof(IDraftService)),
        new(typeof(IComposeLauncher)),

        // 寄送、提交與寄件副本的命令
        new(typeof(ISubmissionCommands)),
        new(typeof(ISendFreezer)),
        new(typeof(ISentCopyCommands)),

        // 對外送出的動作與會改變郵件或帳號的服務
        new(typeof(IOneClickUnsubscriber)),
        new(typeof(IRuleRunner)),
        new(typeof(IAccountUseCases)),

        // 讀取可以使用、寫入不可以的服務
        new(
            typeof(ISnoozeService),
            [
                nameof(ISnoozeService.SetWakesOnReply),
                nameof(ISnoozeService.SnoozeAsync),
                nameof(ISnoozeService.UnsnoozeAsync),
                nameof(ISnoozeService.UndoAsync),
                nameof(ISnoozeService.ClearWakeOrderAsync),
            ]),
        new(
            typeof(IContactBook),
            [
                nameof(IContactBook.CreateAsync),
                nameof(IContactBook.UpdateAsync),
                nameof(IContactBook.DeleteAsync),
                nameof(IContactBook.HideAsync),
                nameof(IContactBook.UnhideAsync),
                nameof(IContactBook.ImportVCardAsync),
            ]),
        new(
            typeof(IAddressBookContacts),
            [
                nameof(IAddressBookContacts.CreateContactAsync),
                nameof(IAddressBookContacts.UpdateContactAsync),
                nameof(IAddressBookContacts.DeleteContactAsync),
                nameof(IAddressBookContacts.CreateGroupAsync),
                nameof(IAddressBookContacts.RenameGroupAsync),
                nameof(IAddressBookContacts.DeleteGroupAsync),
                nameof(IAddressBookContacts.AddToGroupAsync),
                nameof(IAddressBookContacts.RemoveFromGroupAsync),
                nameof(IAddressBookContacts.MergeContactsAsync),
                nameof(IAddressBookContacts.ImportAsync),
                nameof(IAddressBookContacts.CopyToThisComputerAsync),
            ]),
        new(
            typeof(IContactSync),
            [
                nameof(IContactSync.EnableAsync),
                nameof(IContactSync.DisableAsync),
                nameof(IContactSync.SyncNow),
                nameof(IContactSync.RetryAsync),
                nameof(IContactSync.DiscardAsync),
                nameof(IContactSync.RecreateOnThisComputerAsync),
            ]),
        new(
            typeof(IReminderService),
            [
                nameof(IReminderService.SetAsync),
                nameof(IReminderService.CancelAsync),
                nameof(IReminderService.MarkSeenAsync),
                nameof(IReminderService.ClearOrderAsync),
            ]),
        new(typeof(IMessageInvites), [nameof(IMessageInvites.ReplyAsync), nameof(IMessageInvites.AddToCalendarAsync)]),

        // 邀請卡片在回覆之後新增行事曆的寫入意圖（加入行事曆、寫回回覆狀態）
        new(typeof(InviteCalendarPlanner), [nameof(InviteCalendarPlanner.RecordAnswerAsync), nameof(InviteCalendarPlanner.AddToDefaultAsync)]),
        new(
            typeof(IMailRules),
            [nameof(IMailRules.CreateAsync), nameof(IMailRules.UpdateAsync), nameof(IMailRules.DeleteAsync), nameof(IMailRules.ReorderAsync)]),
        new(typeof(IIdentityManager), [nameof(IIdentityManager.AddAsync), nameof(IIdentityManager.UpdateAsync), nameof(IIdentityManager.DeleteAsync)]),

        // 通訊錄與行事曆在伺服器上的寫入：DAV 核心與 CardDAV 用戶端的建立、修改與刪除（讀取與同步可以使用）
        new(typeof(DavClient), [nameof(DavClient.CreateAsync), nameof(DavClient.UpdateAsync), nameof(DavClient.DeleteAsync)]),
        new(typeof(CardDavClient), [nameof(CardDavClient.CreateAsync), nameof(CardDavClient.UpdateAsync), nameof(CardDavClient.DeleteAsync)]),

        // 通訊錄供應者把意圖送到伺服器
        new(typeof(IAddressBookSession), [nameof(IAddressBookSession.ApplyAsync)]),
        new(typeof(ContactSyncCoordinator), [nameof(ContactSyncCoordinator.SyncOnceAsync), nameof(ContactSyncCoordinator.SetGrantedScopesAsync)]),

        // OAuth 的漸進同意（開啟瀏覽器、取代 refresh token）、已授予範圍的保存，以及以 access token 送出的 REST 請求（通訊錄的寫入經由它）
        new(typeof(IOAuthScopeConsent), [nameof(IOAuthScopeConsent.RequestAsync)]),
        new(typeof(IOAuthScopeGrants), [nameof(IOAuthScopeGrants.SaveAsync)]),
        new(typeof(OAuthRestClient), [nameof(OAuthRestClient.SendAsync)]),
        // 行事曆：加入行事曆與寫回回覆狀態的意圖、送出它們的元件、開啟與關閉同步、本機的顯示設定（讀取與查詢可以使用）
        new(
            typeof(ICalendarWrites),
            [nameof(ICalendarWrites.AddToCalendarAsync), nameof(ICalendarWrites.WriteBackAnswerAsync), nameof(ICalendarWrites.RetryAsync), nameof(ICalendarWrites.DiscardAsync)]),
        new(typeof(ICalendarSync), [nameof(ICalendarSync.EnableAsync), nameof(ICalendarSync.DisableAsync)]),
        new(typeof(ICalendarDisplaySettings)),
        new(typeof(CalendarChangeSender)),

        // 行事曆提醒：稍後提醒與提醒的記錄（讀取與重新計算可以使用）
        new(typeof(ICalendarReminders), [nameof(ICalendarReminders.SnoozeAsync)]),
        new(typeof(CalendarAlarmStore), [nameof(CalendarAlarmStore.RecordFiredAsync), nameof(CalendarAlarmStore.SnoozeAsync), nameof(CalendarAlarmStore.PurgeAsync)]),
        // 事件的建立、修改、刪除、以我的修改覆寫、移除被取消的事件，以及復原與重做（讀出事件與可寫入的行事曆可以使用）
        new(
            typeof(ICalendarEditing),
            [nameof(ICalendarEditing.CreateAsync), nameof(ICalendarEditing.UpdateAsync), nameof(ICalendarEditing.DeleteAsync), nameof(ICalendarEditing.OverwriteAsync)]),
        new(typeof(ICalendarCancellations), [nameof(ICalendarCancellations.RemoveCancelledAsync)]),
        new(typeof(ICalendarUndo), [nameof(ICalendarUndo.UndoAsync), nameof(ICalendarUndo.RedoAsync)]),
        new(
            typeof(CalendarStore),
            [
                nameof(CalendarStore.QueueAddAsync),
                nameof(CalendarStore.QueueAnswerAsync),
                nameof(CalendarStore.QueueNewResourceAsync),
                nameof(CalendarStore.QueueEditAsync),
                nameof(CalendarStore.QueueRestoreAsync),
                nameof(CalendarStore.OverwriteAsync),
                nameof(CalendarStore.RecordProblemAsync),
                nameof(CalendarStore.RetryAsync),
                nameof(CalendarStore.DiscardAsync),
                nameof(CalendarStore.EnableAsync),
                nameof(CalendarStore.DisableAsync),
                nameof(CalendarStore.SetGrantedScopesAsync),
            ]),

        // MailDesk 代寄的邀請郵件（寄送、再試一次與放棄；需要處理的清單可以讀取）、提議新時間、接受與拒絕提議、從卡片移除被取消的事件
        new(typeof(ICalendarInvitations), [nameof(ICalendarInvitations.RetryAsync), nameof(ICalendarInvitations.DiscardAsync)]),
        new(typeof(CalendarInvitationSender)),
        new(typeof(ICalendarProposals)),
        new(typeof(IInviteCalendarActions)),
    ];

    /// <summary>命名空間是受約束的命名空間或它的子命名空間。</summary>
    public static bool IsGuarded(string @namespace) =>
        GuardedNamespaces.Any(guarded => @namespace == guarded || @namespace.StartsWith(guarded + ".", StringComparison.Ordinal));
}

/// <summary>
/// 規則展開後的禁止清單：型別與成員以中繼資料的完整名稱表示（命名空間加名稱，巢狀型別以 <c>+</c> 相接）。
/// 實作服務介面的類別一併列入：整個型別禁止的服務，它的實作也整個禁止；只禁止寫入成員的服務，實作中對應的方法也禁止。
/// </summary>
internal sealed class ForbiddenReferences
{
    private ForbiddenReferences(HashSet<string> types, Dictionary<string, HashSet<string>> members)
    {
        Types = types;
        Members = members;
    }

    /// <summary>不得以任何方式參考的型別。</summary>
    public IReadOnlySet<string> Types { get; }

    /// <summary>型別與它不得使用的成員名稱。</summary>
    public IReadOnlyDictionary<string, HashSet<string>> Members { get; }

    /// <summary>以規則與要找實作的組件建立。</summary>
    public static ForbiddenReferences From(IEnumerable<SideEffectRule> rules, params Assembly[] implementations)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        var members = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        Type[] candidates = [.. implementations.SelectMany(LoadableTypes)];
        foreach (SideEffectRule rule in rules)
        {
            Type[] implementing = [.. candidates.Where(type => type != rule.Service && rule.Service.IsAssignableFrom(type))];
            if (rule.Members is null)
            {
                types.Add(NameOf(rule.Service));
                types.UnionWith(implementing.Select(NameOf));
                continue;
            }

            Add(members, NameOf(rule.Service), rule.Members);
            foreach (Type type in implementing.Where(type => !type.IsInterface))
            {
                InterfaceMapping map = type.GetInterfaceMap(rule.Service);
                IEnumerable<string> targets = map.InterfaceMethods
                    .Select((method, index) => (method, target: map.TargetMethods[index]))
                    .Where(pair => rule.Members.Contains(pair.method.Name, StringComparer.Ordinal))
                    .Select(pair => pair.target.Name);
                Add(members, NameOf(type), [.. rule.Members, .. targets]);
            }
        }

        return new ForbiddenReferences(types, members);
    }

    /// <summary>反射的型別在中繼資料中的完整名稱。</summary>
    public static string NameOf(Type type) => type.IsNested ? NameOf(type.DeclaringType!) + "+" + type.Name : (type.Namespace is { Length: > 0 } ns ? ns + "." : string.Empty) + type.Name;

    private static void Add(Dictionary<string, HashSet<string>> members, string type, IEnumerable<string> names)
    {
        if (!members.TryGetValue(type, out HashSet<string>? set))
        {
            members[type] = set = new HashSet<string>(StringComparer.Ordinal);
        }

        set.UnionWith(names);
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}
