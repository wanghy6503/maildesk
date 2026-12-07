using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Maintenance;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Maintenance;

/// <summary>用量中的一列：類別與大小的文字。</summary>
/// <param name="Label">類別，例如「郵件資料庫」。</param>
/// <param name="Value">大小的文字，例如「12.3 MB（42 個檔案）」。</param>
/// <param name="IsPart">是上一列的一部分（例如資料庫中的全文索引），不另外相加；檢視以縮排表示。</param>
public sealed record StorageUsageRow(string Label, string Value, bool IsPart = false);

/// <summary>「儲存空間」頁需要的服務。</summary>
/// <param name="Storage">用量與快取清除。</param>
/// <param name="Rebuild">全文索引的重建。</param>
/// <param name="Ui">介面執行緒的同步內容；重建狀態的通知轉到這裡。</param>
public sealed record StoragePageServices(IStorageMaintenance Storage, ISearchIndexRebuild Rebuild, SynchronizationContext Ui)
{
    /// <summary>非預期的失敗（記錄用）；預設忽略。使用者看到的是就地的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>設定中心的「儲存空間」頁：識別碼、分類、順序與可以搜尋的項目。</summary>
public static class StorageSettingsPages
{
    public const string PageId = "storage";

    public const string UsageItem = "usage";

    public const string ClearDerivedItem = "clearDerived";

    public const string ClearAiItem = "clearAi";

    public const string ClearMailItem = "clearMail";

    public const string RebuildItem = "rebuildIndex";

    /// <summary>分類「資料與維護」，順序 400。</summary>
    public static SettingsCenterPageDescriptor Storage { get; } = new(
        PageId,
        SettingsCategory.DataAndMaintenance,
        400,
        () => MaintenanceStrings.Get("Storage.Title"),
        () =>
        [
            Entry(UsageItem, "Usage.Label", "Usage.Description", "Usage.Keywords"),
            Entry(ClearDerivedItem, "Clear.Derived.Title", "Clear.Derived.Description", "Clear.Derived.Keywords"),
            Entry(ClearAiItem, "Clear.Ai.Title", "Clear.Ai.Description", "Clear.Ai.Keywords"),
            Entry(ClearMailItem, "Clear.Mail.Title", "Clear.Mail.Description", "Clear.Mail.Keywords"),
            Entry(RebuildItem, "Rebuild.Title", "Rebuild.Description", "Rebuild.Keywords"),
        ]);

    private static SettingsSearchEntry Entry(string id, string title, string description, string keywords) =>
        new(id, MaintenanceStrings.Get(title), MaintenanceStrings.Get(description), MaintenanceStrings.Get(keywords).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>
/// 設定中心的「儲存空間」頁：用量（在背景計算）、三種快取的清除（清除前以確認說明影響，清除後重新計算用量）與全文索引的重建
/// （進度與取消；離開頁面之後重建照常在背景進行，回到頁面時顯示目前的狀態）。
/// </summary>
/// <remarks>同時只有一個清除；所有動作的失敗都就地說明，不以例外結束。只能在介面執行緒上使用。</remarks>
public sealed class StoragePageViewModel : ObservableObject, ISettingsCenterPage
{
    private readonly StoragePageServices _services;
    private readonly SettingsCenterPageContext _context;
    private IReadOnlyList<StorageUsageRow> _rows = [];
    private string? _usageStatus;
    private bool _isMeasuring;
    private bool _isClearing;
    private string? _clearStatus;
    private string? _clearError;
    private SearchIndexRebuildStatus _rebuild;
    private bool _rebuildStartedHere;
    private bool _disposed;

    public StoragePageViewModel(StoragePageServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        RefreshCommand = new AsyncRelayCommand(MeasureAsync, () => !_isMeasuring);
        ClearDerivedCommand = new AsyncRelayCommand(() => ClearAsync(CacheKind.DerivedContent), CanClear);
        ClearAiCommand = new AsyncRelayCommand(() => ClearAsync(CacheKind.AiResults), CanClear);
        ClearMailCommand = new AsyncRelayCommand(() => ClearAsync(CacheKind.DownloadedMail), CanClear);
        RebuildCommand = new AsyncRelayCommand(StartRebuildAsync, () => !IsRebuilding);
        CancelRebuildCommand = new RelayCommand(_services.Rebuild.Cancel, () => IsRebuilding);
        _rebuild = _services.Rebuild.Status;
        _services.Rebuild.Changed += OnRebuildChanged;
    }

    public string Id => StorageSettingsPages.PageId;

    public string Title { get; } = MaintenanceStrings.Get("Storage.Title");

    public string UsageLabel { get; } = MaintenanceStrings.Get("Usage.Label");

    public string UsageDescription { get; } = MaintenanceStrings.Get("Usage.Description");

    public string RefreshLabel { get; } = MaintenanceStrings.Get("Usage.Refresh");

    public string ClearDerivedTitle { get; } = MaintenanceStrings.Get("Clear.Derived.Title");

    public string ClearDerivedDescription { get; } = MaintenanceStrings.Get("Clear.Derived.Description");

    public string ClearAiTitle { get; } = MaintenanceStrings.Get("Clear.Ai.Title");

    public string ClearAiDescription { get; } = MaintenanceStrings.Get("Clear.Ai.Description");

    public string ClearMailTitle { get; } = MaintenanceStrings.Get("Clear.Mail.Title");

    public string ClearMailDescription { get; } = MaintenanceStrings.Get("Clear.Mail.Description");

    public string ClearLabel { get; } = MaintenanceStrings.Get("Clear.Primary");

    public string RebuildTitle { get; } = MaintenanceStrings.Get("Rebuild.Title");

    public string RebuildDescription { get; } = MaintenanceStrings.Get("Rebuild.Description");

    public string RebuildLabel { get; } = MaintenanceStrings.Get("Rebuild.Start");

    public string CancelLabel { get; } = MaintenanceStrings.Get("Cancel");

    /// <summary>用量的各列；還沒有計算或計算失敗時是空的。</summary>
    public IReadOnlyList<StorageUsageRow> UsageRows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>計算中或失敗時的說明；有結果時為 <see langword="null"/>。</summary>
    public string? UsageStatusText
    {
        get => _usageStatus;
        private set => SetProperty(ref _usageStatus, value);
    }

    /// <summary>清除進行中或上一次清除的結果；沒有時為 <see langword="null"/>。</summary>
    public string? ClearStatusText
    {
        get => _clearStatus;
        private set => SetProperty(ref _clearStatus, value);
    }

    /// <summary>上一次清除失敗的說明；沒有時為 <see langword="null"/>。</summary>
    public string? ClearErrorText
    {
        get => _clearError;
        private set => SetProperty(ref _clearError, value);
    }

    public bool IsClearing
    {
        get => _isClearing;
        private set
        {
            if (SetProperty(ref _isClearing, value))
            {
                ClearDerivedCommand.NotifyCanExecuteChanged();
                ClearAiCommand.NotifyCanExecuteChanged();
                ClearMailCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>全文索引正在重建。</summary>
    public bool IsRebuilding => _rebuild.State == SearchIndexRebuildState.Rebuilding;

    /// <summary>重建的百分比（0～100）；不在重建時是 0。</summary>
    public int RebuildPercent => IsRebuilding && _rebuild.Total > 0 ? (int)Math.Clamp((long)_rebuild.Processed * 100 / _rebuild.Total, 0, 100) : 0;

    /// <summary>重建的狀態：進度、需要重建，或這一頁啟動的重建已完成；沒有可以說明的時為 <see langword="null"/>。</summary>
    public string? RebuildStatusText => _rebuild.State switch
    {
        SearchIndexRebuildState.Rebuilding when _rebuild.Total == 0 && _rebuild.Processed == 0 => MaintenanceStrings.Get("Rebuild.Starting"),
        SearchIndexRebuildState.Rebuilding => MaintenanceStrings.Format("Rebuild.Progress", Number(_rebuild.Processed), Number(_rebuild.Total)),
        SearchIndexRebuildState.NeedsRebuild => MaintenanceStrings.Get("Rebuild.NeedsRebuild"),
        _ => _rebuildStartedHere ? MaintenanceStrings.Get("Rebuild.Done") : null,
    };

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand ClearDerivedCommand { get; }

    public IAsyncRelayCommand ClearAiCommand { get; }

    public IAsyncRelayCommand ClearMailCommand { get; }

    public IAsyncRelayCommand RebuildCommand { get; }

    public IRelayCommand CancelRebuildCommand { get; }

    public Task LoadAsync() => MeasureAsync();

    /// <summary>離開不需要詢問：清除隨設定中心關閉而在批次之間停止（已提交的保留），重建在背景繼續。</summary>
    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>在背景計算用量；失敗時就地說明。</summary>
    public async Task MeasureAsync()
    {
        if (_isMeasuring || _disposed)
        {
            return;
        }

        _isMeasuring = true;
        RefreshCommand.NotifyCanExecuteChanged();
        UsageStatusText = MaintenanceStrings.Get("Usage.Measuring");
        try
        {
            StorageUsage usage = await _services.Storage.MeasureAsync(_context.Lifetime);
            if (_disposed)
            {
                return;
            }

            UsageRows = Rows(usage);
            UsageStatusText = null;
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 用量的計算失敗不影響其他動作：記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            UsageStatusText = MaintenanceStrings.Get("Usage.Failed");
        }
        finally
        {
            _isMeasuring = false;
            RefreshCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>以確認說明影響之後清除一種快取，完成後重新計算用量。沒有可以顯示確認的視窗時不清除。</summary>
    public async Task ClearAsync(CacheKind kind)
    {
        if (_isClearing || _disposed || _context.Confirmations is not { } confirmations)
        {
            return;
        }

        (string title, string message) = kind switch
        {
            CacheKind.DerivedContent => (ClearDerivedTitle, "Clear.Derived.Confirm"),
            CacheKind.AiResults => (ClearAiTitle, "Clear.Ai.Confirm"),
            _ => (ClearMailTitle, "Clear.Mail.Confirm"),
        };
        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            MaintenanceStrings.Format("Clear.Confirm.Title", title),
            MaintenanceStrings.Get(message),
            MaintenanceStrings.Get("Clear.Primary"))
        {
            IsDestructive = true,
        });
        if (answer.Choice != ConfirmationChoice.Primary || _isClearing || _disposed)
        {
            return;
        }

        IsClearing = true;
        ClearErrorText = null;
        ClearStatusText = MaintenanceStrings.Get("Clear.Running");
        try
        {
            CacheClearResult result = await _services.Storage.ClearAsync(kind, _context.Lifetime);
            ClearStatusText = kind == CacheKind.DownloadedMail
                ? MaintenanceStrings.Format("Clear.Done.Mail", Number(result.RemovedEntries), Size(result.FreedBytes))
                : MaintenanceStrings.Format("Clear.Done", Number(result.RemovedEntries), Size(result.FreedBytes));
        }
        catch (OperationCanceledException)
        {
            ClearStatusText = null;
        }
#pragma warning disable CA1031 // 清除的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ClearStatusText = null;
            ClearErrorText = MaintenanceStrings.Get("Clear.Failed");
        }
        finally
        {
            IsClearing = false;
        }

        await MeasureAsync();
    }

    /// <summary>確認之後在背景開始重建；已經在重建時不做任何事。</summary>
    public async Task StartRebuildAsync()
    {
        if (IsRebuilding || _disposed || _context.Confirmations is not { } confirmations)
        {
            return;
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            MaintenanceStrings.Get("Rebuild.Title"),
            MaintenanceStrings.Get("Rebuild.Confirm.Message"),
            MaintenanceStrings.Get("Rebuild.Start")));
        if (answer.Choice != ConfirmationChoice.Primary || _disposed)
        {
            return;
        }

        if (_services.Rebuild.Start())
        {
            _rebuildStartedHere = true;
        }

        UpdateRebuild();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Rebuild.Changed -= OnRebuildChanged;
    }

    private static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    private static string Size(long bytes) => ComposeAttachmentItem.FormatSize(bytes);

    private static string Files(ContentUsage usage) => MaintenanceStrings.Format("Usage.Files", Size(usage.Bytes), Number(usage.Files));

    private static IReadOnlyList<StorageUsageRow> Rows(StorageUsage usage) =>
    [
        new(MaintenanceStrings.Get("Usage.Database"), Size(usage.DatabaseBytes)),
        new(
            MaintenanceStrings.Get("Usage.SearchIndex"),
            usage.SearchIndexBytes is { } search ? Size(search) : MaintenanceStrings.Get("Usage.SearchIndexMerged"),
            IsPart: true),
        new(MaintenanceStrings.Get("Usage.AiResults"), Size(usage.AiResultCacheBytes), IsPart: true),
        new(MaintenanceStrings.Get("Usage.DownloadedMail"), Files(usage.DownloadedMail)),
        new(MaintenanceStrings.Get("Usage.Derived"), Files(usage.DerivedContent)),
        new(MaintenanceStrings.Get("Usage.UserData"), Files(usage.UserData)),
        new(MaintenanceStrings.Get("Usage.Unreferenced"), Files(usage.Unreferenced)),
        new(MaintenanceStrings.Get("Usage.Total"), Size(usage.DatabaseBytes + usage.ContentTotal.Bytes)),
    ];

    private bool CanClear() => !_isClearing;

    private void OnRebuildChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => UpdateRebuild(), null);

    private void UpdateRebuild()
    {
        if (_disposed)
        {
            return;
        }

        bool wasRebuilding = IsRebuilding;
        _rebuild = _services.Rebuild.Status;
        OnPropertyChanged(nameof(RebuildPercent));
        OnPropertyChanged(nameof(RebuildStatusText));
        if (wasRebuilding != IsRebuilding)
        {
            OnPropertyChanged(nameof(IsRebuilding));
            RebuildCommand.NotifyCanExecuteChanged();
            CancelRebuildCommand.NotifyCanExecuteChanged();
        }
    }
}
