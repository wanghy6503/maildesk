using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.Core.Contacts;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 聯絡人的三欄（通訊錄與群組、清單、詳情）、新增的表單、群組名稱的面板與合併重複的面板：以桌面程式的組合根建立，
/// 「這台電腦」放入聯絡人與群組，在行程內走訪自動化樹並要求沒有任何違規。每個畫面另存一張只含受測視窗的截圖
/// （測試輸出的 <c>Screenshots</c> 資料夾）供審查。視窗在畫面之外、不啟用，不取得前景、不送出任何輸入。
/// </summary>
public sealed class ContactsAuditTests
{
    [Fact]
    public async Task The_contacts_panes_form_and_panels_name_every_control()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            CancellationToken cancellation = TestContext.Current.CancellationToken;
            IAddressBookContacts books = host.Provider.GetRequiredService<IAddressBookContacts>();
            ContactEntry amy = await books.CreateContactAsync(AddressBookId.ThisComputer, Card("Amy Chen", "amy@example.com", "0912-345-678"), cancellation);
            ContactEntry bob = await books.CreateContactAsync(AddressBookId.ThisComputer, Card("Bob Lin", "bob@example.org", "0912-345-678"), cancellation);
            ContactGroup friends = await books.CreateGroupAsync(AddressBookId.ThisComputer, "Friends", cancellation);
            await books.AddToGroupAsync(friends.Id, [amy.Id, bob.Id], cancellation);

            ContactsViewModel contacts = host.Provider.GetRequiredService<ContactsViewModel>();
            host.Provider.GetRequiredService<WorkspaceContext>().ShowContacts();
            await contacts.ActivateAsync(cancellation);
            await contacts.CurrentLoad;
            var view = AuditHost.Create<FrameworkElement>("MailDesk.Desktop.Contacts.ContactsView");
            view.DataContext = contacts;
            Window window = await host.HostAsync(view, "MailDesk.Tests.Contacts");

            Assert.True(await contacts.ChangeSourceAsync(contacts.Sources.Single(source => source.Title == "Friends" || source.Group?.Id == friends.Id)));
            await contacts.CurrentLoad;
            Assert.True(await contacts.ChangeSelectionAsync(contacts.Rows[0]));
            await contacts.CurrentDetailLoad;
            await AuditHost.SettleAsync();
            Audit("contacts:detail", window, view, minimumControls: 12);

            await contacts.ExecuteAsync(ContactsAction.New);
            await AuditHost.SettleAsync();
            Assert.NotNull(contacts.Editor);
            contacts.Editor!.AddPhoneCommand.Execute(null);
            contacts.Editor.AddAddressCommand.Execute(null);
            await AuditHost.SettleAsync();
            Audit("contacts:editor", window, view, minimumControls: 15);
            await contacts.CancelEditAsync();

            await contacts.ExecuteAsync(ContactsAction.RenameGroup);
            await AuditHost.SettleAsync();
            Assert.IsType<ContactGroupNamePanelViewModel>(contacts.Panel);
            Audit("contacts:groupName", window, view, minimumControls: 8);

            Assert.True(await contacts.ChangeSourceAsync(contacts.Sources.Single(source => source.Book?.Id.IsThisComputer == true && !source.IsGroup)));
            await contacts.CurrentLoad;
            await contacts.ExecuteAsync(ContactsAction.MergeDuplicates);
            await AuditHost.SettleAsync();
            Assert.IsType<ContactMergePanelViewModel>(contacts.Panel);
            Audit("contacts:merge", window, view, minimumControls: 6);
        });
    }

    [Fact]
    public async Task The_contacts_and_calendar_sync_sections_of_the_account_settings_name_every_control()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using AuditHost host = await AuditHost.CreateAsync(theme, sampleData: false);
            await host.AddAccountAsync("me@example.com", "Me");
            using AccountsSettingsPage page = await SyncSectionStubs.OpenAccountsPageAsync(host.Provider);
            Assert.True(page.Detail!.ContactSync!.ShowsUrlEntry);
            Assert.NotNull(page.Detail.CalendarSync!.PendingHost);
            AuditHost.PageRegistration registration = host.SettingsPages().Single(candidate => candidate.Descriptor.Id == AccountsSettingsPage.PageId);
            var view = (FrameworkElement)Activator.CreateInstance(registration.View)!;
            view.DataContext = page;
            Window window = await host.HostAsync(view, "MailDesk.Tests.AccountSync");
            await AuditHost.SettleAsync();
            Audit("accounts:sync", window, view, minimumControls: 10);
        });
    }

    private static ContactCard Card(string name, string address, string? phone) => new()
    {
        DisplayName = name,
        Emails = [new ContactEmail(address)],
        Phones = phone is null ? [] : [new ContactPhone(phone, ContactPhoneKind.Mobile)],
    };

    private static void Audit(string screen, Window window, FrameworkElement view, int minimumControls)
    {
        SaveScreenshot(screen, window, view);
        IReadOnlyList<AutomationFinding> findings = AutomationAudit.Inspect(screen, window);
        Assert.True(
            findings.Count == 0,
            $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
        int controls = AutomationAudit.InteractiveCount(window);
        Assert.True(controls >= minimumControls, $"{screen} shows only {controls} interactive control(s); the audit may not have seen the real content.");
    }

    /// <summary>只畫出受測的檢視（以視窗的背景為底，不擷取螢幕），存到測試輸出的 <c>Screenshots</c> 資料夾。</summary>
    private static void SaveScreenshot(string screen, Window window, FrameworkElement view)
    {
        var size = new Size(Math.Ceiling(view.ActualWidth), Math.Ceiling(view.ActualHeight));
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(size));
            context.DrawRectangle(new VisualBrush(view), null, new Rect(size));
        }

        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        string directory = Path.Combine(AppContext.BaseDirectory, "Screenshots");
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(directory, screen.Replace(':', '-') + ".png"));
        encoder.Save(stream);
    }
}
