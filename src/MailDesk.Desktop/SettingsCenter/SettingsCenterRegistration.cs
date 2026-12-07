using System.Windows;
using MailDesk.Presentation.Settings.Center;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>設定中心的一個頁面：登錄時的資料、檢視的型別與建立 ViewModel 的方式。</summary>
/// <param name="Descriptor">分類、順序、標題與可以搜尋的項目。</param>
/// <param name="View">頁面檢視的型別（<see cref="FrameworkElement"/>，以無參數的建構函式建立，資料內容是頁面的 ViewModel）。</param>
/// <param name="Create">建立頁面的 ViewModel；頁面第一次顯示時呼叫，設定中心關閉時釋放它。</param>
internal sealed record SettingsCenterPageRegistration(
    SettingsCenterPageDescriptor Descriptor,
    Type View,
    Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage> Create);

internal static class SettingsCenterServiceCollectionExtensions
{
    /// <summary>
    /// 在設定中心加入一個頁面：<typeparamref name="TPage"/> 是頁面的 ViewModel（Presentation），<typeparamref name="TView"/> 是它的檢視。
    /// 頁面依分類與 <see cref="SettingsCenterPageDescriptor.Order"/> 排列；第一次顯示時以 <paramref name="create"/> 建立，設定中心關閉時釋放。
    /// </summary>
    public static IServiceCollection AddSettingsCenterPage<TPage, TView>(
        this IServiceCollection services,
        SettingsCenterPageDescriptor descriptor,
        Func<IServiceProvider, SettingsCenterPageContext, TPage> create)
        where TPage : class, ISettingsCenterPage
        where TView : FrameworkElement, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(create);
        services.AddSingleton(new SettingsCenterPageRegistration(descriptor, typeof(TView), (provider, context) => create(provider, context)));
        return services;
    }
}

/// <summary>
/// 設定中心的附加屬性：頁面檢視以 <c>SettingsCenter.ItemId</c> 標示每個可以搜尋的項目的外框元素，
/// 值與 <see cref="SettingsSearchEntry.ItemId"/> 相同；設定中心以它找到要捲動到並短暫標示的元素。
/// </summary>
public static class SettingsCenter
{
    public static readonly DependencyProperty ItemIdProperty = DependencyProperty.RegisterAttached(
        "ItemId",
        typeof(string),
        typeof(SettingsCenter),
        new PropertyMetadata(null));

    public static string? GetItemId(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (string?)element.GetValue(ItemIdProperty);
    }

    public static void SetItemId(DependencyObject element, string? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ItemIdProperty, value);
    }
}
