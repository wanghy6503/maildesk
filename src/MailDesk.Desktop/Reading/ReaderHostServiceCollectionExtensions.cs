using System.Globalization;
using System.IO;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reading;

/// <summary>把閱讀主機註冊進相依注入容器。</summary>
public static class ReaderHostServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ReaderHost"/>（使用者資料資料夾 <c>&lt;設定檔&gt;/webview/reader</c>、輸出目錄的 <c>web\reader</c>、目前的介面語言）、
    /// 它的本機黑洞（<see cref="LoopbackBlackHole"/>，與容器同生命週期）、主視窗的連結確認（<see cref="LinkConfirmation"/>），
    /// 以及系統瀏覽器、剪貼簿與右鍵選單的實作。已註冊的實作保留。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有 <see cref="ProfileLayout"/>、<see cref="ISettingsStore"/>、主視窗的 <see cref="ConfirmationService"/> 與日誌。
    /// 介面語言在第一次取得 <see cref="ReaderHost"/> 時決定，所以必須在設定介面文化之後才取得。
    /// 獨立閱讀視窗以自己視窗的 <see cref="ConfirmationService"/> 另外建立 <see cref="LinkConfirmation"/>。
    /// </remarks>
    public static IServiceCollection AddReaderHost(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<LoopbackBlackHole>();
        services.TryAddSingleton<IExternalLinkOpener>(provider => new ShellLinkOpener(provider.GetRequiredService<ILogger<ShellLinkOpener>>()));
        services.TryAddSingleton<ITextClipboard>(provider => new WpfTextClipboard(provider.GetRequiredService<ILogger<WpfTextClipboard>>()));
        services.TryAddSingleton<IReaderContextMenu, WpfReaderContextMenu>();
        services.TryAddSingleton(provider => new TrustedLinkDomains(provider.GetRequiredService<ISettingsStore>()));
        services.TryAddSingleton<IMailtoComposer>(provider => new MailtoComposer(
            provider.GetService<IComposeLauncher>,
            provider.GetRequiredService<WorkspaceContext>()));
        services.TryAddSingleton(provider => new LinkConfirmation(
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<IExternalLinkOpener>(),
            provider.GetRequiredService<ITextClipboard>(),
            provider.GetRequiredService<TrustedLinkDomains>(),
            provider.GetRequiredService<IMailtoComposer>()));
        services.TryAddSingleton(provider => new ReaderHost(
            new ReaderHostOptions(
                Path.Combine(provider.GetRequiredService<ProfileLayout>().WebViewDirectory, "reader"),
                Path.Combine(AppContext.BaseDirectory, "web", "reader"),
                CultureInfo.CurrentUICulture,
                provider.GetRequiredService<LoopbackBlackHole>().Port),
            provider.GetRequiredService<IReaderContextMenu>(),
            provider.GetRequiredService<ITextClipboard>(),
            provider.GetRequiredService<ILogger<ReaderHost>>()));
        return services;
    }
}
