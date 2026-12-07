using MailDesk.Core.Reading;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Windows;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Preview;

/// <summary>
/// 以 WPF 視窗顯示附件預覽：每次都是新的視窗，顯示之後才開始下載與讀取。所有預覽視窗共用一組位置，同時開著多個時錯開；主視窗關閉時一併關閉。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public sealed partial class WpfAttachmentPreviews : IAttachmentPreviews
{
    private readonly IPreviewFiles _files;
    private readonly IPreviewImageDecoder _images;
    private readonly IAttachmentTextReader _text;
    private readonly ThemeService _theme;
    private readonly ReaderHost _readerHost;
    private readonly Func<ConfirmationService, LinkConfirmation> _createLinks;
    private readonly SecondaryWindows _windows;
    private readonly ILogger<WpfAttachmentPreviews> _logger;

    /// <param name="files">暫存資料夾。</param>
    /// <param name="images">圖片解碼器。</param>
    /// <param name="text">文字的字元集與解碼。</param>
    /// <param name="theme">主題。</param>
    /// <param name="readerHost">閱讀主機（PDF 預覽使用它的瀏覽器環境）。</param>
    /// <param name="createLinks">以預覽視窗的確認服務建立連結確認。</param>
    /// <param name="windows">視窗的位置記憶與焦點返回。</param>
    /// <param name="logger">只記錄種類。</param>
    public WpfAttachmentPreviews(
        IPreviewFiles files,
        IPreviewImageDecoder images,
        IAttachmentTextReader text,
        ThemeService theme,
        ReaderHost readerHost,
        Func<ConfirmationService, LinkConfirmation> createLinks,
        SecondaryWindows windows,
        ILogger<WpfAttachmentPreviews> logger)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(readerHost);
        ArgumentNullException.ThrowIfNull(createLinks);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(logger);
        _files = files;
        _images = images;
        _text = text;
        _theme = theme;
        _readerHost = readerHost;
        _createLinks = createLinks;
        _windows = windows;
        _logger = logger;
    }

    /// <inheritdoc/>
    public void Show(AttachmentPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var viewModel = new AttachmentPreviewViewModel(request, _files, _images, _text);
        var window = new AttachmentPreviewWindow(
            viewModel,
            _theme,
            _readerHost.EnvironmentOptions,
            presenter => _createLinks(new ConfirmationService(presenter)),
            _logger);
        _windows.Attach(window, WindowKinds.Preview);
        window.Show();
        _ = LoadAsync(viewModel);
    }

    private async Task LoadAsync(AttachmentPreviewViewModel viewModel)
    {
        try
        {
            await viewModel.LoadAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 載入失敗不得讓應用程式結束；記錄後由使用者重新開啟
        catch (Exception exception)
        {
            PreviewLog.WorkFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }
}

/// <summary>把附件預覽註冊進相依注入容器，以及為獨立閱讀視窗接上預覽。</summary>
public static class AttachmentPreviewServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAttachmentPreviews"/>（<see cref="WpfAttachmentPreviews"/>）、暫存檔（設定檔目錄的 <c>temp/preview</c>，
    /// 建立時清除上次遺留的）與圖片解碼器。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有 <see cref="ProfileLayout"/>、<see cref="IAttachmentTextReader"/>、<see cref="ThemeService"/>、
    /// <see cref="ReaderHost"/> 與它註冊的連結確認相關服務、<see cref="SecondaryWindows"/>，以及日誌。主視窗的閱讀窗格在建立時取得
    /// <see cref="IAttachmentPreviews"/>，暫存檔的清除因此在啟動時發生。
    /// </remarks>
    public static IServiceCollection AddAttachmentPreview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPreviewFiles>(provider => new PreviewTempFiles(
            provider.GetRequiredService<ProfileLayout>().Root,
            provider.GetRequiredService<ILogger<PreviewTempFiles>>()));
        services.TryAddSingleton<IPreviewImageDecoder, WpfPreviewImageDecoder>();
        services.TryAddSingleton<IAttachmentPreviews>(provider => new WpfAttachmentPreviews(
            provider.GetRequiredService<IPreviewFiles>(),
            provider.GetRequiredService<IPreviewImageDecoder>(),
            provider.GetRequiredService<IAttachmentTextReader>(),
            provider.GetRequiredService<ThemeService>(),
            provider.GetRequiredService<ReaderHost>(),
            confirmations => new LinkConfirmation(
                confirmations,
                provider.GetRequiredService<IExternalLinkOpener>(),
                provider.GetRequiredService<ITextClipboard>(),
                provider.GetRequiredService<TrustedLinkDomains>(),
                provider.GetRequiredService<IMailtoComposer>()),
            provider.GetRequiredService<SecondaryWindows>(),
            provider.GetRequiredService<ILogger<WpfAttachmentPreviews>>()));
        return services;
    }

    /// <summary>為獨立閱讀視窗（包含開啟的郵件檔）的閱讀區接上附件預覽。</summary>
    internal static void AttachPreview(ReadingViewModel reading, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(services);
        reading.AttachmentPreviews = services.GetService<IAttachmentPreviews>();
    }
}
