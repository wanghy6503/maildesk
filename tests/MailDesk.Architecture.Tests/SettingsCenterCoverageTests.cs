using System.Reflection;
using MailDesk.Core.Ai;
using MailDesk.Core.Conversion;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.Core.Updates;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Architecture.Tests;

/// <summary>
/// 使用者可以調整的每個設定都在設定中心找得到：設定檔的每個區段都經過分類，區段中每個可以寫入的屬性都對應到某個登錄頁面的
/// 某個可以搜尋的項目，或明確排除（自動保存的位置與尺寸、內部狀態）。郵件資料庫中由使用者調整的資料同樣對應到頁面。
/// 頁面以桌面程式真正的組合根列舉（與啟動流程相同的註冊，不建立任何服務），新加的區段或屬性沒有分類時這個測試失敗。
/// </summary>
public sealed class SettingsCenterCoverageTests : IDisposable
{
    private const string AccountsPage = "accounts";

    /// <summary>只以名稱描述的區段型別（基礎設施內部的型別）。</summary>
    private static readonly Dictionary<string, Type> Sections = new(StringComparer.Ordinal)
    {
        ["ai"] = typeof(AiSettings),
        ["displayConversion"] = typeof(DisplayConversionSettings),
        ["quickActions"] = typeof(QuickActionPreferences),
        ["reading"] = typeof(ReadingPreferences),
        ["snooze"] = typeof(SnoozePreferences),
        ["aiAccess"] = InfrastructureType("MailDesk.Infrastructure.Ai.Access.MailboxAccessSettings"),
        ["aiTriage"] = InfrastructureType("MailDesk.Infrastructure.Ai.Triage.TriageSettingsSection"),
        ["mcpServer"] = InfrastructureType("MailDesk.Infrastructure.Mcp.McpServerSection"),
        ["diagnostics"] = InfrastructureType("MailDesk.Infrastructure.Diagnostics.DiagnosticsSettings"),
        ["remoteContent"] = InfrastructureType("MailDesk.Infrastructure.Storage.Reading.RemoteContentSettings"),
        ["compose"] = typeof(ComposePreferences),
        ["notifications"] = typeof(NotificationPreferences),
        ["links"] = typeof(LinkSettings),
        ["sending"] = typeof(SendingPreferences),
        ["appearance"] = typeof(AppearancePreferences),
        ["language"] = typeof(LanguagePreferences),
        ["layout"] = typeof(LayoutPreferences),
        ["shortcuts"] = typeof(MailDesk.Presentation.Commands.ShortcutSettings),
        ["tray"] = typeof(TrayPreferences),
        ["updates"] = typeof(UpdateSettings),
    };

    /// <summary>
    /// 不放進設定中心的區段：自動保存的視窗位置、資料夾窗格的收合狀態、需要處理中心略過的項目，
    /// 在行事曆清單中設定的每個行事曆的本機顏色與隱藏，邀請卡片自動記住的每個帳號上次加入的行事曆，
    /// 以及事件編輯器自動記住的上次建立事件的行事曆。
    /// </summary>
    private static readonly HashSet<string> ExcludedSections = new(StringComparer.Ordinal) { "window", "folderPane", "attention", "calendarDisplay", "inviteCalendars", "calendarEditing" };

    /// <summary>每個可以寫入的屬性在設定中心的位置（頁面、項目）。</summary>
    private static readonly Dictionary<string, (string Page, string Item)> Mapped = new(StringComparer.Ordinal)
    {
        ["ai.Providers"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.Models"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.DefaultModel"] = (AiPage.PageId, AiPage.StatusItem),
        ["ai.BulkModel"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.Actions"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.Budget"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.Features"] = (AiPage.PageId, AiPage.ManagementItem),
        ["ai.CustomActions"] = (AiPage.PageId, AiPage.ManagementItem),
        ["displayConversion.Mode"] = (ChineseDisplayPage.PageId, ChineseDisplayPage.ModeItem),
        ["displayConversion.ProtectedTerms"] = (ChineseDisplayPage.PageId, ChineseDisplayPage.ProtectedTermsItem),
        ["quickActions.Actions"] = (AppearancePage.PageId, AppearancePage.QuickActionsItem),
        ["reading.AutoMarkRead"] = (ReadingPage.PageId, ReadingPage.AutoMarkReadItem),
        ["snooze.WakeOnReply"] = (SnoozePage.PageId, SnoozePage.WakeOnReplyItem),
        ["aiAccess.Assistant"] = (AiPage.PageId, AiPage.ManagementItem),
        ["aiAccess.Mcp"] = (AiPage.PageId, AiPage.ManagementItem),
        ["aiTriage.Accounts"] = (AiPage.PageId, AiPage.ManagementItem),
        ["mcpServer.Enabled"] = (AiPage.PageId, AiPage.ManagementItem),
        ["mcpServer.Port"] = (AiPage.PageId, AiPage.ManagementItem),
        ["mcpServer.TokenSecret"] = (AiPage.PageId, AiPage.ManagementItem),
        ["diagnostics.VerboseUntil"] = (DiagnosticsSettingsPages.PageId, DiagnosticsSettingsPages.VerboseLoggingItem),
        ["remoteContent.AllowedSenders"] = (ReadingPage.PageId, ReadingPage.RemoteContentItem),
        ["compose.ReplyInNewWindow"] = (ComposePage.PageId, ComposePage.ReplyInNewWindowItem),
        ["compose.Format"] = (ComposePage.PageId, ComposePage.FormatItem),
        ["compose.DefaultIdentity"] = (ComposePage.PageId, ComposePage.DefaultIdentityItem),
        ["compose.Spellcheck"] = (ComposePage.PageId, ComposePage.SpellcheckItem),
        ["notifications.Enabled"] = (NotificationsPage.PageId, NotificationsPage.EnabledItemId),
        ["notifications.Privacy"] = (NotificationsPage.PageId, NotificationsPage.PrivacyItemId),
        ["notifications.Sound"] = (NotificationsPage.PageId, NotificationsPage.SoundItemId),
        ["notifications.CalendarReminders"] = (NotificationsPage.PageId, NotificationsPage.CalendarRemindersItemId),
        ["links.TrustedDomains"] = (ReadingPage.PageId, ReadingPage.TrustedLinksItem),
        ["sending.UndoSeconds"] = (ComposePage.PageId, ComposePage.UndoSendItem),
        ["appearance.Theme"] = (AppearancePage.PageId, AppearancePage.ThemeItem),
        ["appearance.AccentColor"] = (AppearancePage.PageId, AppearancePage.AccentColorItem),
        ["appearance.Density"] = (AppearancePage.PageId, AppearancePage.DensityItem),
        ["appearance.TextSize"] = (AppearancePage.PageId, AppearancePage.TextSizeItem),
        ["language.Language"] = (LanguagePage.PageId, LanguagePage.InterfaceLanguageItem),
        ["layout.ReadingPane"] = (AppearancePage.PageId, AppearancePage.ReadingPaneItem),
        ["layout.IsFolderPaneExpanded"] = (AppearancePage.PageId, AppearancePage.FolderPaneItem),
        ["shortcuts.Template"] = (ShortcutsPage.PageId, ShortcutsPage.TemplateItem),
        ["shortcuts.SingleKeyShortcuts"] = (ShortcutsPage.PageId, ShortcutsPage.SingleKeyItem),
        ["shortcuts.CustomBindings"] = (ShortcutsPage.PageId, ShortcutsPage.CustomBindingsItem),
        ["tray.ShowIcon"] = (TrayAndStartupPage.PageId, TrayAndStartupPage.IconItemId),
        ["tray.CloseMainWindow"] = (TrayAndStartupPage.PageId, TrayAndStartupPage.CloseItemId),
        ["tray.BadgeCount"] = (TrayAndStartupPage.PageId, TrayAndStartupPage.BadgeItemId),
        ["updates.AutomaticCheck"] = (AboutPage.PageId, AboutPage.UpdatesItem),
    };

    /// <summary>不放進設定中心的屬性：內部狀態與自動保存的窗格尺寸。</summary>
    private static readonly HashSet<string> Excluded = new(StringComparer.Ordinal)
    {
        "displayConversion.FirstChoiceAsked",
        "displayConversion.ProtectedTermsVersion",
        "layout.FolderPaneWidth",
        "layout.ListPaneWidth",
        "layout.ReadingPaneHeight",
        "tray.RunningInTrayNoticeShown",
    };

    /// <summary>逐帳號的設定在帳號的詳細設定頁（由帳號頁登錄；那一頁登錄之後才檢查）。</summary>
    private static readonly HashSet<string> OnAccountsPage = new(StringComparer.Ordinal) { "notifications.Accounts" };

    /// <summary>郵件資料庫中由使用者調整、而且屬於設定中心的資料，與它所在的位置（頁面、項目；帳號頁的項目不檢查識別碼）。</summary>
    private static readonly (string Data, string Page, string? Item)[] DatabaseSettings =
    [
        ("account.display_name, identity_color, sort_order, enabled, settings", AccountsPage, null),
        ("account.display_conversion", ChineseDisplayPage.PageId, ChineseDisplayPage.ModeItem),
        ("account.sending_paused", AccountsPage, null),
        ("identity", ComposePage.PageId, ComposePage.ManagementItem),
        ("signature", ComposePage.PageId, ComposePage.ManagementItem),
        ("template", ComposePage.PageId, ComposePage.ManagementItem),
        ("mail_rule", RulesPage.PageId, RulesPage.SummaryItem),
        ("ai_access_audit", AiPage.PageId, AiPage.ManagementItem),
        ("ai_result", "storage", "clearAi"),
        ("oauth_client", AccountsPage, null),
    ];

    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_profileDirectory))
        {
            Directory.Delete(_profileDirectory, recursive: true);
        }
    }

    [Fact]
    public void Every_settings_section_in_the_product_is_classified()
    {
        string[] declared =
        [
            .. new[] { typeof(AiSettings).Assembly, InfrastructureType("MailDesk.Infrastructure.Settings.JsonSettingsStore").Assembly, typeof(SettingsStrings).Assembly }
                .SelectMany(assembly => assembly.GetTypes())
                .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Where(field => field.IsLiteral && field.FieldType == typeof(string) && (field.Name.EndsWith("SectionName", StringComparison.Ordinal) || field.Name == "SettingsSection"))
                .Select(field => (string)field.GetRawConstantValue()!)
                .Distinct(StringComparer.Ordinal),
        ];

        Assert.NotEmpty(declared);
        Assert.All(declared, section => Assert.True(
            Sections.ContainsKey(section) || ExcludedSections.Contains(section),
            $"The settings section '{section}' is neither mapped to the settings center nor excluded."));
    }

    [Fact]
    public void Every_writable_property_of_every_section_is_found_in_the_settings_center_or_explicitly_excluded()
    {
        HashSet<(string Page, string Item)> items = SearchableItems(sampleData: false);
        bool accountsRegistered = items.Any(item => item.Page == AccountsPage);
        List<string> problems = [];
        foreach ((string section, Type type) in Sections)
        {
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.SetMethod is { IsPublic: true }))
            {
                string key = section + "." + property.Name;
                if (Excluded.Contains(key))
                {
                    continue;
                }

                // 帳號頁由另一個功能登錄；它登錄之後，逐帳號的設定就在那一頁
                if (OnAccountsPage.Contains(key))
                {
                    continue;
                }

                if (!Mapped.TryGetValue(key, out (string Page, string Item) target))
                {
                    problems.Add($"{key}: not mapped to a settings center item and not excluded.");
                }
                else if (!items.Contains(target))
                {
                    problems.Add($"{key}: the settings center has no searchable item '{target.Item}' on the page '{target.Page}'.");
                }
            }
        }

        foreach ((string data, string page, string? item) in DatabaseSettings)
        {
            if (page == AccountsPage && !accountsRegistered)
            {
                continue;
            }

            if (item is null ? !items.Any(entry => entry.Page == page) : !items.Contains((page, item)))
            {
                problems.Add($"{data}: the settings center has no item '{item}' on the page '{page}'.");
            }
        }

        // 對照表中沒有過時的項目：每一個都是某個區段實際的屬性
        HashSet<string> properties =
        [
            .. Sections.SelectMany(section => section.Value.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => section.Key + "." + property.Name)),
        ];
        problems.AddRange(Mapped.Keys.Concat(Excluded).Concat(OnAccountsPage).Where(key => !properties.Contains(key)).Select(key => $"{key}: no such property."));
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_searchable_item_of_every_registered_page_has_a_title_and_a_description(bool sampleData)
    {
        List<SettingsCenterPageDescriptor> pages = Descriptors(sampleData);
        Assert.NotEmpty(pages);
        Assert.Equal(pages.Count, pages.Select(page => page.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (SettingsCenterPageDescriptor page in pages)
        {
            Assert.False(string.IsNullOrWhiteSpace(page.Title()), $"The page '{page.Id}' has no title.");
            IReadOnlyList<SettingsSearchEntry> entries = page.SearchEntries();
            Assert.NotEmpty(entries);
            Assert.Equal(entries.Count, entries.Select(entry => entry.ItemId).Distinct(StringComparer.Ordinal).Count());
            Assert.All(entries, entry =>
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.Title), $"{page.Id}.{entry.ItemId} has no title.");
                Assert.False(string.IsNullOrWhiteSpace(entry.Description), $"{page.Id}.{entry.ItemId} has no description.");
                Assert.DoesNotContain(' ', entry.ItemId);
            });
        }
    }

    private HashSet<(string Page, string Item)> SearchableItems(bool sampleData) =>
        [.. Descriptors(sampleData).SelectMany(page => page.SearchEntries().Select(entry => (page.Id, entry.ItemId)))];

    /// <summary>以與啟動流程相同的註冊列舉登錄的頁面；只讀取註冊，不建立任何服務。</summary>
    private List<SettingsCenterPageDescriptor> Descriptors(bool sampleData)
    {
        string directory = Path.Combine(_profileDirectory, sampleData ? "sample" : "mail");
        Directory.CreateDirectory(directory);
        var options = new StartupOptions { ProfileDirectory = directory, Unattended = true, SampleData = sampleData };
        object profile = InfrastructureType("MailDesk.Infrastructure.Profiles.ProfileLayout").GetMethod("Resolve", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [directory])!;
        var services = new ServiceCollection();
        Invoke("MailDesk.Desktop.Shell.ShellServiceCollectionExtensions", "AddShell", services, options);
        Type identity = DesktopType("MailDesk.Desktop.Integration.AppIdentity");
        object appIdentity = identity.GetMethod("ForCurrentProcess", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [profile])!;
        Invoke("MailDesk.Desktop.Integration.IntegrationServiceCollectionExtensions", "AddWindowsIntegration", services, appIdentity);
        Invoke("MailDesk.Desktop.Tray.TrayServiceCollectionExtensions", "AddTrayAndStartup", services);

        Type registration = DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterPageRegistration");
        PropertyInfo descriptor = registration.GetProperty("Descriptor")!;
        return
        [
            .. services.Where(service => service.ServiceType == registration)
                .Select(service => (SettingsCenterPageDescriptor)descriptor.GetValue(service.ImplementationInstance)!),
        ];
    }

    private static Type InfrastructureType(string name) =>
        typeof(MailDesk.Infrastructure.Settings.JsonSettingsStore).Assembly.GetType(name, throwOnError: true)!;

    private static Type DesktopType(string name) =>
        typeof(MailDesk.Desktop.SettingsCenter.SettingsCenter).Assembly.GetType(name, throwOnError: true)!;

    private static void Invoke(string type, string method, params object[] arguments) =>
        (DesktopType(type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type}.{method} was not found.")).Invoke(null, arguments);
}
