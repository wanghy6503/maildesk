using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MailDesk.Presentation.Settings.Center;
using MailDesk.WebView.Tests.WebRegion;
using DesktopSettingsCenter = MailDesk.Desktop.SettingsCenter.SettingsCenter;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 深連結與搜尋結果指到的項目：自己處理項目的頁面會先被要求選取它，沒有實作的頁面照常只捲動並標示。
/// 視窗建立在畫面之外、不啟用。
/// </summary>
public sealed class SettingsCenterDeepLinkTests
{
    private const string ItemId = "secondItem";

    [Fact]
    public async Task A_page_that_handles_its_items_is_asked_to_select_the_linked_item()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var page = new SelectingPage();
            await using AuditHost host = AuditHost.ForWindowsOnly();
            SettingsCenterViewModel center = await ShowAsync(host, page);

            Assert.True(await center.ShowAsync(SelectingPage.PageId, ItemId));
            await AuditHost.SettleAsync();

            Assert.Equal(ItemId, page.Selected);
        });
    }

    [Fact]
    public async Task A_page_that_does_not_handle_its_items_still_opens_at_that_item()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var page = new PlainPage();
            await using AuditHost host = AuditHost.ForWindowsOnly();
            SettingsCenterViewModel center = await ShowAsync(host, page);

            Assert.True(await center.ShowAsync(PlainPage.PageId, ItemId));
            await AuditHost.SettleAsync();

            Assert.Same(page, center.CurrentPage);
        });
    }

    private static async Task<SettingsCenterViewModel> ShowAsync(AuditHost host, ISettingsCenterPage page)
    {
        var descriptor = new SettingsCenterPageDescriptor(
            page.Id,
            SettingsCategory.General,
            0,
            () => "Deep link",
            () => [new SettingsSearchEntry(ItemId, "Second item", "The second item of the page", [])]);
        var center = new SettingsCenterViewModel([new SettingsCenterPageSource(descriptor, _ => page)]);
        Window window = CreateWindow(center, new Dictionary<string, Type> { [page.Id] = typeof(MarkedView) });
        await host.ShowAsync(window);
        return center;
    }

    private static Window CreateWindow(SettingsCenterViewModel center, IReadOnlyDictionary<string, Type> views) =>
        (Window)Activator.CreateInstance(
            AuditHost.DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterWindow"),
            center,
            views,
            (Action<Task>)(_ => { }))!;

    /// <summary>標示了項目的檢視，讓設定中心找得到要捲動的元素。</summary>
    private sealed class MarkedView : ContentControl
    {
        public MarkedView()
        {
            var item = new Button { Content = "Second item" };
            DesktopSettingsCenter.SetItemId(item, ItemId);
            Content = item;
        }
    }

    private abstract class TestPage : ISettingsCenterPage
    {
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public abstract string Id { get; }

        public Task LoadAsync() => Task.CompletedTask;

        public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

        public void Dispose()
        {
        }
    }

    private sealed class SelectingPage : TestPage, ISettingsCenterItemTarget
    {
        public const string PageId = "deepLinkSelecting";

        public string? Selected { get; private set; }

        public override string Id => PageId;

        public bool ShowItem(string itemId)
        {
            Selected = itemId;
            return true;
        }
    }

    private sealed class PlainPage : TestPage
    {
        public const string PageId = "deepLinkPlain";

        public override string Id => PageId;
    }
}
