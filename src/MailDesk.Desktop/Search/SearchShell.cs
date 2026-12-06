using MailDesk.Core.Ai.Search;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Desktop.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Search;

/// <summary>
/// 搜尋介面：標題列的搜尋欄、清單上方的說明列與空狀態的動作、資料夾窗格的「已儲存的搜尋」、
/// 搜尋結果在閱讀區的標示、「儲存這個搜尋」命令，以及「以描述搜尋」的對話框與命令。
/// </summary>
internal sealed class SearchShell : IDisposable
{
    private readonly ILogger<SearchShell> _logger;

    public SearchShell(
        WorkspaceContext workspace,
        IMailboxDirectory directory,
        ThreadListViewModel list,
        ReadingViewModel reading,
        ConfirmationService confirmations,
        ToastService toasts,
        IOverlayPresenter overlays,
        TimeProvider time,
        SynchronizationContext uiContext,
        ILogger<SearchShell> logger,
        IRecipientSuggestions? contacts = null,
        IRecentSearchStore? recents = null,
        ISavedSearchStore? saved = null,
        IAiAvailability? ai = null,
        IAiSearchConverter? describer = null)
    {
        _logger = logger;
        Bar = new SearchBarViewModel(workspace, directory, list, new SearchSuggestionEngine(contacts, recents, time), recents, uiContext, ReportFailure);
        Status = new SearchStatusViewModel(workspace, list, Bar);
        SavedSearches = new SavedSearchesViewModel(workspace, Bar, saved, confirmations, toasts, overlays, uiContext, ReportFailure);
        Highlighter = new SearchHighlighter(workspace, reading);
        Describe = ai is null ? null : new SearchDescribeViewModel(overlays, workspace, Bar, describer, ai, time, ReportFailure);
    }

    /// <summary>標題列的搜尋欄。</summary>
    public SearchBarViewModel Bar { get; }

    /// <summary>清單上方的說明列與空狀態的動作。</summary>
    public SearchStatusViewModel Status { get; }

    /// <summary>資料夾窗格的「已儲存的搜尋」與「儲存這個搜尋」。</summary>
    public SavedSearchesViewModel SavedSearches { get; }

    /// <summary>搜尋結果在閱讀區的標示。</summary>
    public SearchHighlighter Highlighter { get; }

    /// <summary>「以描述搜尋」的對話框；容器中沒有 AI 的可用性規則時為 <see langword="null"/>，命令不綁定執行者。</summary>
    public SearchDescribeViewModel? Describe { get; }

    /// <summary>綁定命令並讀取導覽與已儲存的搜尋。只呼叫一次。</summary>
    public async Task StartAsync(CommandRegistry registry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);
        SavedSearches.BindCommand(registry);

        // 「尚未設定 AI」由共用的可用性規則判斷（命令登錄為需要 AI），AI 已設定時才會執行到這裡
        if (Describe is { } describe)
        {
            registry.Bind(CommandIds.SearchDescribe, _ => describe.Open());
        }
        await Bar.ActivateAsync(cancellationToken);
        await SavedSearches.ActivateAsync(cancellationToken);
    }

    public void Dispose()
    {
        Describe?.Dispose();
        Highlighter.Dispose();
        SavedSearches.Dispose();
        Status.Dispose();
        Bar.Dispose();
    }

    private void ReportFailure(Exception exception) => SearchLog.Failed(_logger, exception);
}

/// <summary>搜尋介面的日誌訊息。不含查詢文字、位址或任何郵件內容。</summary>
internal static partial class SearchLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A search interface task failed")]
    public static partial void Failed(ILogger logger, Exception exception);
}

/// <summary>把搜尋介面註冊進相依注入容器。</summary>
internal static class SearchInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="SearchShell"/>，並把「以描述搜尋」登錄為需要 AI 已設定的命令。收件者歷史、最近的搜尋與已儲存的搜尋不在容器中時（以範例資料啟動）
    /// 沒有聯絡人的建議、不記錄最近的搜尋、不能儲存搜尋，搜尋欄與說明列照常運作；自然語言搜尋的轉換服務（基礎設施的
    /// <c>AddAiSearchConversion</c>）不在容器中時，「以描述搜尋」說明尚未設定 AI。
    /// 容器中必須另有外殼的工作脈絡、導覽、清單、閱讀區、回饋服務、主視窗與介面執行緒的同步內容。
    /// </summary>
    public static IServiceCollection AddSearchInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(provider => new SearchShell(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<ThreadListViewModel>(),
            provider.GetRequiredService<ReadingViewModel>(),
            provider.GetRequiredService<ConfirmationService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<IOverlayPresenter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>(),
            provider.GetRequiredService<ILogger<SearchShell>>(),
            provider.GetService<IRecipientSuggestions>(),
            provider.GetService<IRecentSearchStore>(),
            provider.GetService<ISavedSearchStore>(),
            provider.GetService<IAiAvailability>(),
            provider.GetService<IAiSearchConverter>()));
        services.AddAiCommandRequirement(CommandIds.SearchDescribe);
        return services;
    }
}
