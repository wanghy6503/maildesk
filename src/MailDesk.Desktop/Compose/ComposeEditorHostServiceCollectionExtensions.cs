using System.Globalization;
using System.IO;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Presentation.Compose;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Compose;

/// <summary>把撰寫編輯器的主機註冊進相依注入容器。</summary>
public static class ComposeEditorHostServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ComposeEditorHost"/>（使用者資料資料夾 <c>&lt;設定檔&gt;/webview/compose</c>、輸出目錄的 <c>web\editor</c>、目前的介面語言、
    /// 容器中的主題服務、撰寫偏好中的拼字檢查），以及它的本機黑洞（<see cref="LoopbackBlackHole"/>，與閱讀主機共用，與容器同生命週期）。已註冊的實作保留。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有 <see cref="ProfileLayout"/> 與日誌；<see cref="ThemeService"/> 與 <see cref="TimeProvider"/> 沒有註冊時，
    /// 編輯器使用頁面樣式表的預設外觀與系統時間。介面語言在第一次取得 <see cref="ComposeEditorHost"/> 時決定，所以必須在設定介面文化之後才取得。
    /// </remarks>
    public static IServiceCollection AddComposeEditorHost(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<LoopbackBlackHole>();
        services.TryAddSingleton(provider => new ComposeEditorHost(
            new ComposeEditorHostOptions(
                Path.Combine(provider.GetRequiredService<ProfileLayout>().WebViewDirectory, "compose"),
                Path.Combine(AppContext.BaseDirectory, "web", "editor"),
                CultureInfo.CurrentUICulture,
                provider.GetRequiredService<LoopbackBlackHole>().Port)
            {
                Spellcheck = provider.GetService<ISettingsStore>() is { } settings ? () => ComposePreferences.Read(settings).Spellcheck : null,
            },
            provider.GetService<ThemeService>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetRequiredService<ILogger<ComposeEditorHost>>()));
        return services;
    }
}
