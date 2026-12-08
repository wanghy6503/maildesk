using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailDesk.Core.Contacts;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Integration;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;
using DesktopSettingsCenter = MailDesk.Desktop.SettingsCenter.SettingsCenter;
using WebRegionControl = MailDesk.DesignSystem.Web.WebRegion;

namespace MailDesk.WebView.Tests.Localization;

/// <summary>
/// 假語系（英文加長約三成）、英文與台灣繁體中文下，必要操作的文字都放得下：在行程內建立桌面程式的檢視與視窗，
/// 在螢幕外以不取得焦點的視窗顯示，逐一量測每段文字。假語系下也確認每段文字都經過資源檔（有方括號）。
/// 沒有資料的檢視只顯示固定的文字（標籤、按鈕、標題），正是需要檢查的部分；設定中心、規則、寄件身分與 AI 管理
/// 以真正的組合根建立呈現模型，連同它們產生的文字一起檢查。
/// </summary>
public sealed partial class TruncationTests : IDisposable
{
    private const double SettingsWidth = 1000;
    private const double SettingsHeight = 720;

    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_profileDirectory))
        {
            Directory.Delete(_profileDirectory, recursive: true);
        }
    }

    public static TheoryData<string> Cultures => ["qps-ploc", "en", "zh-TW"];

    [Fact]
    public async Task The_inspection_flags_a_button_too_narrow_for_its_text_and_accepts_trimmed_text_with_its_full_text_in_a_tool_tip()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var narrow = new Button { Content = "A label much longer than the button", Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
            var trimmed = new TextBlock { Text = "A name much longer than its column", Width = 60, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = "A name much longer than its column", HorizontalAlignment = HorizontalAlignment.Left };
            var fits = new TextBlock { Text = "[Fits]", HorizontalAlignment = HorizontalAlignment.Left };
            var wrapped = new TextBlock { Text = "A note that wraps to several lines in its narrow column", Width = 80, Height = 18, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left };
            Window window = TextFit.Host(new StackPanel { Children = { narrow, trimmed, fits, wrapped } }, 400, 300);
            try
            {
                await TextFit.ShowOffscreenAsync(window);
                TextFitReport report = TextFit.Inspect(window, "control");

                Assert.True(report.Truncated.Count == 2, string.Join(Environment.NewLine, report.Truncated));
                Assert.Contains(report.Truncated, line => line.Contains("A label much longer", StringComparison.Ordinal));
                Assert.Contains(report.Truncated, line => line.Contains("A note that wraps", StringComparison.Ordinal) && line.Contains("high", StringComparison.Ordinal));
                Assert.Equal(1, report.TrimmedWithToolTip);
                Assert.Equal(1, report.Bracketed);
                Assert.Equal(3, report.Unbracketed.Count);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task The_text_size_choice_below_its_card_title_is_still_named_by_the_card()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            EnsureApplicationResources();
            var view = (FrameworkElement)Activator.CreateInstance(DesktopType("MailDesk.Desktop.Views.SettingsFlyoutView"))!;
            Window window = TextFit.Host(view, 560, 800);
            try
            {
                await TextFit.ShowOffscreenAsync(window);
                var choice = (FrameworkElement)view.FindName("TextSizeChoice");
                Assert.Same(view.FindName("TextSizeCard"), System.Windows.Automation.AutomationProperties.GetLabeledBy(choice));
                Assert.True(choice.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task Every_view_and_the_main_window_show_their_text_without_truncation(string culture)
    {
        await InCulture(culture, async theme =>
        {
            EnsureApplicationResources();
            var report = new TextFitReport();
            List<string> failures = [];
            string current = string.Empty;

            // 檢視在載入時失敗（例如沒有資料時的事件處理）不能讓整個測試程序結束：記錄下來，繼續下一個
            DispatcherUnhandledExceptionEventHandler unhandled = (_, e) =>
            {
                failures.Add($"{current}: {e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true;
            };
            Dispatcher.CurrentDispatcher.UnhandledException += unhandled;
            try
            {
                foreach (Type type in StaticViews())
                {
                    current = type.Name;
                    if (Create(type, failures) is { } window)
                    {
                        await ShowAndInspectAsync(window, type.Name, report);
                    }
                }
            }
            finally
            {
                Dispatcher.CurrentDispatcher.UnhandledException -= unhandled;
            }

            AssertFits(culture, report, failures);
        });
    }

    /// <summary>建立檢視並放進它在應用程式中得到的大小的視窗；建立失敗時記錄下來並回傳 <see langword="null"/>。</summary>
    private static Window? Create(Type type, List<string> failures)
    {
        FrameworkElement view;
        Window? mainWindow = Application.Current.MainWindow;
        try
        {
            view = (FrameworkElement)Activator.CreateInstance(type)!;

            // 第一個建立的視窗會成為應用程式的主視窗；還原，其他測試的視窗擁有者才不受影響
            Application.Current.MainWindow = mainWindow;
        }
        catch (Exception exception)
        {
            failures.Add($"{type.Name}: creating the view failed: {(exception.InnerException ?? exception).Message}");
            return null;
        }

        RemoveWebRegions(view);
        (double width, double height) = SizeOf(type);
        if (view is not Window window)
        {
            return TextFit.Host(view, width, height);
        }

        window.Width = width;
        window.Height = height;
        return window;
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task Every_settings_center_page_shows_its_text_without_truncation(string culture)
    {
        await InCulture(culture, async theme =>
        {
            await using ServiceProvider provider = Build(theme, culture);
            List<Registration> pages = Registrations(provider);
            var center = new SettingsCenterViewModel(pages.Select(page => new SettingsCenterPageSource(page.Descriptor, context => page.Create(provider, context))));
            EnsureApplicationResources();
            var window = (Window)Activator.CreateInstance(
                DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterWindow"),
                center,
                (IReadOnlyDictionary<string, Type>)pages.ToDictionary(page => page.Descriptor.Id, page => page.View),
                (Action<Task>)(_ => { }))!;
            window.Width = SettingsWidth;
            window.Height = SettingsHeight;
            var report = new TextFitReport();
            try
            {
                await TextFit.ShowOffscreenAsync(window);
                foreach (Registration page in pages)
                {
                    Assert.True(await center.ShowAsync(page.Descriptor.Id));
                    await TextFit.SettleAsync();
                    report.Add(TextFit.Inspect(window, $"settings/{page.Descriptor.Id}"));
                }
            }
            finally
            {
                window.Close();
                await TextFit.SettleAsync();
            }

            AssertFits(culture, report, []);
        });
    }

    /// <summary>帳號設定的通訊錄與行事曆區段（輸入網址與主機確認的狀態）：英文與台灣繁體中文都沒有截斷。</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("zh-TW")]
    public async Task The_account_sync_sections_show_their_text_without_truncation(string culture)
    {
        await InCulture(culture, async theme =>
        {
            await using ServiceProvider provider = Build(theme, culture);
            EnsureApplicationResources();
            MailStore store = provider.GetRequiredService<MailStore>();
            await provider.GetRequiredService<IStorageWriter>().ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => store.AddAccount(transaction, new NewAccount("me@example.com", "Me", AccountProvider.Imap)),
                TestContext.Current.CancellationToken);
            using AccountsSettingsPage page = await Accessibility.SyncSectionStubs.OpenAccountsPageAsync(provider);
            Registration registration = Registrations(provider).Single(candidate => candidate.Descriptor.Id == AccountsSettingsPage.PageId);
            var view = (FrameworkElement)Activator.CreateInstance(registration.View)!;
            view.DataContext = page;
            Window window = TextFit.Host(view, SettingsWidth - 260, 2000);
            var report = new TextFitReport();
            await ShowAsync(window, () =>
            {
                report.Add(TextFit.Inspect(window, "accounts/sync"));
                return Task.CompletedTask;
            });

            AssertFits(culture, report, []);
        });
    }

    /// <summary>
    /// 聯絡人的三欄放入聯絡人與群組之後的詳情、新增的表單與合併重複的面板：英文與台灣繁體中文都沒有截斷
    /// （資料本身不是資源檔的文字，所以不以假語系檢查）。
    /// </summary>
    [Theory]
    [InlineData("en")]
    [InlineData("zh-TW")]
    public async Task The_contacts_view_with_contacts_a_form_and_a_panel_shows_its_text_without_truncation(string culture)
    {
        await InCulture(culture, async theme =>
        {
            await using ServiceProvider provider = Build(theme, culture);
            EnsureApplicationResources();
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            IAddressBookContacts books = provider.GetRequiredService<IAddressBookContacts>();
            // 資料的語言與介面相同：英文介面的檢查要求畫面上沒有中文
            bool chinese = culture == "zh-TW";
            ContactEntry first = await books.CreateContactAsync(AddressBookId.ThisComputer, Card(chinese ? "王小明" : "Ming Wang", "ming@example.com"), cancellation);
            ContactEntry second = await books.CreateContactAsync(AddressBookId.ThisComputer, Card(chinese ? "王曉明" : "Xiaoming Wang", "xiaoming@example.org"), cancellation);
            ContactGroup group = await books.CreateGroupAsync(AddressBookId.ThisComputer, chinese ? "家人" : "Family", cancellation);
            await books.AddToGroupAsync(group.Id, [first.Id, second.Id], cancellation);

            ContactsViewModel contacts = provider.GetRequiredService<ContactsViewModel>();
            provider.GetRequiredService<MailDesk.Presentation.Workspace.WorkspaceContext>().ShowContacts();
            await contacts.ActivateAsync(cancellation);
            await contacts.CurrentLoad;
            var view = (FrameworkElement)Activator.CreateInstance(DesktopType("MailDesk.Desktop.Contacts.ContactsView"))!;
            view.DataContext = contacts;
            (double width, double height) = SizeOf(view.GetType());
            Window window = TextFit.Host(view, width, height);
            var report = new TextFitReport();
            await ShowAsync(window, async () =>
            {
                Assert.True(await contacts.ChangeSelectionAsync(contacts.Rows[0]));
                await contacts.CurrentDetailLoad;
                await TextFit.SettleAsync();
                report.Add(TextFit.Inspect(window, "contacts/detail"));

                await contacts.ExecuteAsync(ContactsAction.New);
                await TextFit.SettleAsync();
                report.Add(TextFit.Inspect(window, "contacts/editor"));
                await contacts.CancelEditAsync();

                Assert.True(await contacts.ChangeSourceAsync(contacts.Sources.Single(source => source.Book?.Id.IsThisComputer == true && !source.IsGroup)));
                await contacts.CurrentLoad;
                await contacts.ExecuteAsync(ContactsAction.MergeDuplicates);
                await TextFit.SettleAsync();
                report.Add(TextFit.Inspect(window, "contacts/merge"));
            });

            AssertFits(culture, report, []);
        });

        static ContactCard Card(string name, string address) => new()
        {
            DisplayName = name,
            Emails = [new ContactEmail(address)],
            Phones = [new ContactPhone("0912-345-678", ContactPhoneKind.Mobile)],
        };
    }

    /// <summary>
    /// 從邏輯樹中移除網頁區：網頁區需要瀏覽器的環境設定才能載入，它的內容是網頁、由閱讀頁與編輯器的測試涵蓋，
    /// 這裡只檢查周圍的原生介面。
    /// </summary>
    private static void RemoveWebRegions(DependencyObject root)
    {
        foreach (WebRegionControl region in LogicalDescendants(root).OfType<WebRegionControl>().ToList())
        {
            switch (LogicalTreeHelper.GetParent(region))
            {
                case Panel panel:
                    panel.Children.Remove(region);
                    break;
                case Decorator decorator:
                    decorator.Child = null;
                    break;
                case ContentControl content:
                    content.Content = null;
                    break;
                default:
                    region.Visibility = Visibility.Collapsed;
                    break;
            }
        }
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (DependencyObject descendant in LogicalDescendants(child))
            {
                yield return descendant;
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task The_account_wizard_rules_identities_and_ai_management_show_their_text_without_truncation(string culture)
    {
        await InCulture(culture, async theme =>
        {
            await using ServiceProvider provider = Build(theme, culture);
            EnsureApplicationResources();
            var report = new TextFitReport();

            // 帳號精靈的每個步驟：步驟決定顯示的欄位與按鈕
            var wizard = provider.GetRequiredService<AccountWizardViewModel>();
            var wizardView = (FrameworkElement)Activator.CreateInstance(DesktopType("MailDesk.Desktop.Accounts.AccountWizardView"))!;
            wizardView.DataContext = wizard;
            Window wizardWindow = TextFit.Host(wizardView, 1040, 760);
            await ShowAsync(wizardWindow, async () =>
            {
                PropertyInfo step = typeof(AccountWizardViewModel).GetProperty(nameof(AccountWizardViewModel.Step))!;
                foreach (AccountWizardStep value in Enum.GetValues<AccountWizardStep>())
                {
                    step.SetValue(wizard, value);
                    await TextFit.SettleAsync();
                    report.Add(TextFit.Inspect(wizardWindow, $"wizard/{value}"));
                }
            });

            // 規則
            // 與桌面程式的規則外殼相同的組合
            var rules = new RulesViewModel(new RulesServices(
                provider.GetRequiredService<MailDesk.Core.Rules.IMailRules>(),
                provider.GetRequiredService<MailDesk.Core.Rules.IRuleRunner>(),
                provider.GetRequiredService<MailDesk.Core.Mailbox.IMailboxDirectory>(),
                provider.GetRequiredService<MailDesk.Core.Mailbox.IThreadReader>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<SynchronizationContext>()));
            await rules.LoadAsync();
            var rulesWindow = (Window)Activator.CreateInstance(DesktopType("MailDesk.Desktop.Rules.RulesWindow"), rules, (Action<Task>)(_ => { }))!;
            await ShowAsync(rulesWindow, () =>
            {
                report.Add(TextFit.Inspect(rulesWindow, "rules"));
                return Task.CompletedTask;
            });

            // 寄件身分、簽名與範本
            using var management = new ComposeManagementViewModel(new ComposeManagementServices(
                provider.GetRequiredService<MailDesk.Core.Compose.Identities.IIdentityManager>(),
                provider.GetRequiredService<MailDesk.Core.Compose.Signatures.ISignatureLibrary>(),
                provider.GetRequiredService<MailDesk.Core.Compose.Templates.ITemplateLibrary>(),
                provider.GetRequiredService<SynchronizationContext>()));
            await management.LoadAsync();
            var managementWindow = (Window)Activator.CreateInstance(
                DesktopType("MailDesk.Desktop.Compose.Management.ComposeManagementWindow"),
                management,
                provider.GetRequiredService(DesktopType("MailDesk.Desktop.Compose.ComposeEditorHost")),
                (Action<Task>)(_ => { }))!;
            RemoveWebRegions(managementWindow);
            await ShowAsync(managementWindow, async () =>
            {
                foreach (ComposeManagementPage page in Enum.GetValues<ComposeManagementPage>())
                {
                    management.Page = page;
                    await TextFit.SettleAsync();
                    report.Add(TextFit.Inspect(managementWindow, $"management/{page}"));
                }
            });

            // AI 管理
            Type registrationType = DesktopType("MailDesk.Desktop.Ai.AiSettingsPageRegistration");
            List<(Type Page, Type View, Func<IServiceProvider, AiSettingsPageContext, IAiSettingsPage> Create)> aiPages =
            [
                .. provider.GetServices(registrationType).Select(registration => (
                    (Type)registrationType.GetProperty("Page")!.GetValue(registration)!,
                    (Type)registrationType.GetProperty("View")!.GetValue(registration)!,
                    (Func<IServiceProvider, AiSettingsPageContext, IAiSettingsPage>)registrationType.GetProperty("Create")!.GetValue(registration)!)),
            ];
            using var ai = new AiSettingsViewModel(aiPages.Select(page => (AiSettingsPageFactory)(context => page.Create(provider, context))));
            await ai.LoadAsync();
            var aiWindow = (Window)Activator.CreateInstance(
                DesktopType("MailDesk.Desktop.Ai.AiSettingsWindow"),
                ai,
                aiPages.Select(page => (page.Page, page.View)),
                (Action<Task>)(_ => { }))!;
            await ShowAsync(aiWindow, async () =>
            {
                foreach (IAiSettingsPage page in ai.Pages)
                {
                    ai.ShowPage(page.Id);
                    await TextFit.SettleAsync();
                    report.Add(TextFit.Inspect(aiWindow, $"ai/{page.Id}"));
                }
            });

            AssertFits(culture, report, []);
        });
    }

    private static async Task ShowAsync(Window window, Func<Task> inspect)
    {
        try
        {
            await TextFit.ShowOffscreenAsync(window);
            await inspect();
        }
        finally
        {
            window.Close();
            await TextFit.SettleAsync();
        }
    }

    private static async Task ShowAndInspectAsync(Window window, string context, TextFitReport report)
    {
        try
        {
            await TextFit.ShowOffscreenAsync(window);
            report.Add(TextFit.Inspect(window, context));
        }
        finally
        {
            // 主視窗沒有接上外殼時，關閉會結束整個應用程式（共用的測試環境）；只隱藏它
            if (window.GetType().Name == "MainWindow")
            {
                window.Hide();
            }
            else
            {
                window.Close();
            }

            await TextFit.SettleAsync();
        }
    }

    private static void AssertFits(string culture, TextFitReport report, List<string> failures)
    {
        Assert.True(report.Shown > 0, "No text was shown; the views did not load.");

        // 介面文化真的生效：中文介面大部分是中文，英文介面（空白的設定檔，沒有中文的郵件）沒有中文
        if (culture == "zh-TW")
        {
            Assert.True(report.Chinese > report.Shown / 2, $"Only {report.Chinese} of {report.Shown} texts are Chinese.");
        }
        else if (culture == "en")
        {
            Assert.True(report.Chinese == 0, $"{report.Chinese} of {report.Shown} texts are Chinese in the English interface.");
        }

        if (culture == "qps-ploc")
        {
            // 假語系真的生效：大部分的文字有方括號
            Assert.True(report.Bracketed > report.Shown / 2, $"Only {report.Bracketed} of {report.Shown} texts are pseudo-localized.");
            failures.AddRange(report.Unbracketed.Where(line => !LanguageNeutral().IsMatch(line)).Select(line => "not from a resource file: " + line));
        }

        failures.AddRange(report.Truncated.Select(line => "truncated: " + line));
        Assert.True(failures.Count == 0, $"{culture}: {failures.Count} problem(s) in {report.Shown} texts:" + Environment.NewLine + string.Join(Environment.NewLine, failures.Distinct()));
    }

    /// <summary>
    /// 不需要建構參數就能建立的檢視與視窗。網頁內容與需要服務才能運作的視窗由其他測試涵蓋。
    /// </summary>
    private static IEnumerable<Type> StaticViews() =>
        typeof(DesktopSettingsCenter).Assembly.GetTypes()
            .Where(type => typeof(FrameworkElement).IsAssignableFrom(type) && !type.IsAbstract)

            // 帳號精靈的按鈕依步驟顯示，沒有資料時會全部同時出現；以真正的呈現模型逐步檢查
            .Where(type => type.Name != "AccountWizardView")
            .Where(type => type.GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance) is not null)
            .Where(type => type.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

    /// <summary>
    /// 檢視在應用程式中實際得到的大小：視窗用它自己的預設大小，設定頁是設定中心內容區的寬度，
    /// 窗格是版面的預設寬度，覆蓋介面（對話框）佔滿主視窗，其他是對話框的最大寬度。
    /// </summary>
    private static (double Width, double Height) SizeOf(Type type) => type.Name switch
    {
        "MainWindow" => (1280, 800),
        "ComposeWindow" or "StandaloneReaderWindow" => (900, 760),
        "FolderPaneView" => (240, 760),
        "ListPaneView" => (380, 760),
        "ReadingPaneView" => (620, 760),
        "AskMailboxView" or "AiReadingPanel" or "AiComposePanel" or "AiReadingCard" or "SmartTriageCard" or "AiProposalCard" => (360, 1200),
        "SettingsFlyoutView" or "AttentionCenterView" => (1280, 800),
        "OutboxView" or "ContactsView" => (900, 800),
        "CommandPaletteView" or "ShortcutHelpView" or "AccountWizardView" or "MovePickerView" or "LabelPickerView" or "FolderNameView"
            or "FolderRoleView" or "SavedSearchNameView" or "SearchDescribeView" or "SnoozePickerView" or "ReminderPickerView" => (1040, 760),
        "ComposeView" or "RecipientFieldsView" or "ComposeContentEditorView" => (760, 760),
        _ when type.Name.EndsWith("PageView", StringComparison.Ordinal) => (SettingsWidth - 260, 2000),
        _ => (560, 1200),
    };

    /// <summary>
    /// 以指定的介面文化執行介面執行緒上的工作。介面執行緒上的每個排程工作都以執行緒本身的文化執行（不是排入時的文化），
    /// 所以只在測試的委派中設定文化不夠：繫結、版面與計時器仍是原本的文化。這裡在不流動執行內容的情況下改變執行緒本身的文化，
    /// 與應用程式在啟動時就設定好介面文化相同；結束時還原。
    /// </summary>
    private static async Task InCulture(string culture, Func<ThemeService, Task> action)
    {
        CultureInfo interfaceCulture = CultureInfo.GetCultureInfo(culture);
        (CultureInfo Ui, CultureInfo Format) original = await SetThreadCultureAsync(interfaceCulture, InterfaceCulture.FormattingCulture(interfaceCulture));
        try
        {
            await RegionApp.InvokeAsync(async theme =>
            {
                Assert.Equal(interfaceCulture, CultureInfo.CurrentUICulture);
                await action(theme);
                await TextFit.SettleAsync();
            });
        }
        finally
        {
            await SetThreadCultureAsync(original.Ui, original.Format);
        }
    }

    private static async Task<(CultureInfo Ui, CultureInfo Format)> SetThreadCultureAsync(CultureInfo ui, CultureInfo format)
    {
        Dispatcher dispatcher = await RegionApp.Invoke(_ => Dispatcher.CurrentDispatcher);
        Task<(CultureInfo, CultureInfo)> set;
        using (ExecutionContext.SuppressFlow())
        {
            set = dispatcher.InvokeAsync(() =>
            {
                (CultureInfo, CultureInfo) previous = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
                CultureInfo.CurrentUICulture = ui;
                CultureInfo.CurrentCulture = format;
                return previous;
            }).Task;
        }

        return await set;
    }
    /// <summary>與應用程式物件相同的資源：設計系統的入口字典（測試環境已合併）再加上外殼自己的轉換器。</summary>
    private static void EnsureApplicationResources()
    {
        ResourceDictionary resources = Application.Current.Resources;
        if (!resources.Contains("MailDesk.BooleanToVisibility"))
        {
            resources.Add("MailDesk.BooleanToVisibility", new BooleanToVisibilityConverter());
        }
    }

    private static Type DesktopType(string name) => typeof(DesktopSettingsCenter).Assembly.GetType(name, throwOnError: true)!;

    private static List<Registration> Registrations(IServiceProvider provider)
    {
        Type type = DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterPageRegistration");
        return
        [
            .. provider.GetServices(type).Select(registration => new Registration(
                (SettingsCenterPageDescriptor)type.GetProperty("Descriptor")!.GetValue(registration)!,
                (Type)type.GetProperty("View")!.GetValue(registration)!,
                (Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage>)type.GetProperty("Create")!.GetValue(registration)!)),
        ];
    }

    /// <summary>與啟動流程相同的註冊；主視窗不在其中，回饋的呈現改用不顯示任何東西的替身。</summary>
    private ServiceProvider Build(ThemeService theme, string culture)
    {
        string directory = Path.Combine(_profileDirectory, culture);
        Directory.CreateDirectory(directory);
        var options = new StartupOptions { ProfileDirectory = directory, Unattended = true };
        ProfileLayout profile = ProfileLayout.Resolve(directory);
        profile.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Serilog.Core.LoggingLevelSwitch());
        services.AddSingleton(options);
        services.AddSingleton(profile);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(theme);
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        Invoke("MailDesk.Desktop.Shell.ShellServiceCollectionExtensions", "AddShell", services, options);
        Invoke("MailDesk.Desktop.Integration.IntegrationServiceCollectionExtensions", "AddWindowsIntegration", services, AppIdentity.ForCurrentProcess(profile));
        Invoke("MailDesk.Desktop.Tray.TrayServiceCollectionExtensions", "AddTrayAndStartup", services);
        var silent = new SilentPresenter();
        services.AddSingleton<IAnnouncer>(silent);
        services.AddSingleton<IOverlayPresenter>(silent);
        services.AddSingleton<IConfirmationPresenter>(new RecordingConfirmationPresenter());
        ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<MailDesk.Infrastructure.Storage.MigrationRunner>().Migrate();
        return provider;
    }

    private static void Invoke(string type, string method, params object[] arguments)
    {
        MethodInfo add = DesktopType(type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type}.{method} was not found.");
        add.Invoke(null, arguments);
    }

    /// <summary>
    /// 不分語言、不需要翻譯的文字：按鍵與快速鍵的名稱（鍵盤上印的就是這些名稱）、檔案路徑與示範格式的範例位址。
    /// 檢查的對象是報告的一行，文字在最後的引號中。
    /// </summary>
    [GeneratedRegex("""
        "(((Ctrl|Shift|Alt|Win)\+)*(Esc|Enter|Space|Tab|Backspace|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|F\d{1,2}|[^\s+,]|\p{P})(, )?)+"$|"[A-Z]:\\[^"]*"$|"[\w.+-]+@example\.(com|org|net)"$
        """, RegexOptions.CultureInvariant)]
    private static partial Regex LanguageNeutral();

    private sealed record Registration(
        SettingsCenterPageDescriptor Descriptor,
        Type View,
        Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage> Create);

    private sealed class SilentPresenter : IAnnouncer, IOverlayPresenter
    {
        public void Announce(string text)
        {
        }

        public void Show(OverlayViewModel overlay)
        {
        }
    }
}
