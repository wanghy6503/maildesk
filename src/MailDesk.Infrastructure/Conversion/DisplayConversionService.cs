using System.Collections.Frozen;
using Dapper;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Conversion;

/// <summary>
/// <see cref="IDisplayConversion"/> 的實作：全域模式、第一次的選擇與保護詞保存在設定檔的
/// <see cref="DisplayConversionSettings.SectionName"/> 區段，帳號覆寫保存在郵件資料庫的 <c>account.display_conversion</c>，
/// 單封的切換只在記憶體中。
/// </summary>
/// <remarks>
/// <para>
/// 帳號覆寫在 <see cref="LoadAccountModesAsync"/> 之後才有值（啟動時由主機服務呼叫）；在那之前每個帳號都沿用全域。
/// 之後帳號新增、移除或改變時（變更集）在背景重新讀取，所以已移除的帳號不會讓功能維持開啟。
/// 沒有郵件資料庫時（以範例資料執行）只有全域的設定。
/// </para>
/// <para>
/// 轉換引擎的狀態由無法使用恢復為可以使用（設定頁的重試成功）時引發 <see cref="DisplayConversionChanges.Engine"/>，
/// 讓之前退回原文的文字重新轉換；第一次載入不引發，因為載入期間的轉換都會等待載入完成。
/// </para>
/// </remarks>
public sealed partial class DisplayConversionService : IDisplayConversion, IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly IChineseConverter _converter;
    private readonly IStorageReader? _reader;
    private readonly IStorageWriter? _writer;
    private readonly ILogger<DisplayConversionService> _logger;
    private readonly DisplayTextCache _texts = new();
    private readonly SemaphoreSlim _accountsLane = new(1, 1);
    private readonly IDisposable? _subscription;
    private readonly Lock _gate = new();
    private DisplayConversionSnapshot _current;
    private ChineseConverterState _engineState;
    private int _reloadRequested;
    private bool _disposed;

    /// <param name="settings">設定檔。</param>
    /// <param name="converter">轉換引擎；只有以轉換的模式轉換文字時才會載入。</param>
    /// <param name="logger">日誌：只記錄失敗的類型，不記錄文字、保護詞與帳號位址。</param>
    /// <param name="reader">讀取帳號覆寫；沒有郵件資料庫時為 <see langword="null"/>。</param>
    /// <param name="writer">保存帳號覆寫；沒有郵件資料庫時為 <see langword="null"/>。</param>
    /// <param name="changes">帳號的變更通知；沒有郵件資料庫時為 <see langword="null"/>。</param>
    public DisplayConversionService(
        ISettingsStore settings,
        IChineseConverter converter,
        ILogger<DisplayConversionService> logger,
        IStorageReader? reader = null,
        IStorageWriter? writer = null,
        IChangeSetFeed? changes = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _converter = converter;
        _logger = logger;
        _reader = reader;
        _writer = writer;
        _current = new DisplayConversionSnapshot(
            Normalize(settings.Read(DisplayConversionSettings.SectionName, DisplayConversionSettings.Default)),
            FrozenDictionary<AccountId, ChineseConversionMode>.Empty,
            FrozenSet<MessageId>.Empty);
        _engineState = converter.Status.State;
        converter.StatusChanged += OnEngineStatusChanged;
        _subscription = changes?.Subscribe(OnChangeSet);
    }

    /// <inheritdoc/>
    public DisplayConversionSnapshot Current => Volatile.Read(ref _current);

    /// <inheritdoc/>
    public event EventHandler<DisplayConversionChangedEventArgs>? Changed;

    /// <inheritdoc/>
    public ChineseConversionMode ModeFor(AccountId account) => Current.ModeFor(account);

    /// <inheritdoc/>
    public ChineseConversionMode ModeFor(AccountId account, MessageId message) => Current.ModeFor(account, message);

    /// <inheritdoc/>
    public bool IsShowingOriginal(MessageId message) => Current.ShowingOriginal.Contains(message);

    /// <inheritdoc/>
    public string ConvertText(string text, ChineseConversionMode mode)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mode == ChineseConversionMode.Off || !ChineseText.MayNeedConversion(text))
        {
            return text;
        }

        DisplayConversionSnapshot snapshot = Current;
        ChineseConverterStatus status = _converter.Status;
        if (status.State == ChineseConverterState.Unavailable)
        {
            return text;
        }

        if (status.State == ChineseConverterState.Available && KeyFor(text, mode, status, snapshot) is { } known && _texts.TryGet(known, out string? cached))
        {
            return cached!;
        }

        ChineseConversionResult result = _converter.ConvertProtected(text, mode, snapshot.ProtectedTerms);
        if (!result.Converted)
        {
            return text;
        }

        // 第一次轉換時引擎才載入，版本在載入之後才知道
        if (KeyFor(text, mode, _converter.Status, snapshot) is { } key)
        {
            _texts.Add(key, result.Text);
        }

        return result.Text;
    }

    /// <inheritdoc/>
    public void SetGlobalMode(ChineseConversionMode mode)
    {
        Validate(mode);
        UpdateSettings(settings => settings with { Mode = mode }, DisplayConversionChanges.GlobalMode);
    }

    /// <inheritdoc/>
    public void SetFirstChoiceAsked(bool asked) =>
        UpdateSettings(settings => settings with { FirstChoiceAsked = asked }, DisplayConversionChanges.FirstChoice);

    /// <inheritdoc/>
    public void SetProtectedTerms(IEnumerable<string?> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        IReadOnlyList<string> normalized = NormalizeTerms(terms);
        UpdateSettings(
            settings => settings.ProtectedTerms.SequenceEqual(normalized, StringComparer.Ordinal)
                ? settings
                : settings with { ProtectedTerms = normalized, ProtectedTermsVersion = settings.ProtectedTermsVersion + 1 },
            DisplayConversionChanges.ProtectedTerms);
    }

    /// <inheritdoc/>
    public async Task SetAccountModeAsync(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken)
    {
        if (mode is { } value)
        {
            Validate(value);
        }

        if (_writer is null || _reader is null)
        {
            throw new InvalidOperationException("Account overrides need the mail database.");
        }

        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => transaction.Connection.Execute(
                "UPDATE account SET display_conversion = @mode WHERE id = @id",
                new { mode = mode is { } chosen ? Name(chosen) : null, id = account.Value },
                transaction.Transaction),
            cancellationToken).ConfigureAwait(false);
        await LoadAccountModesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void SetShowOriginal(MessageId message, bool showOriginal) =>
        Update(
            snapshot => showOriginal == snapshot.ShowingOriginal.Contains(message)
                ? snapshot
                : new DisplayConversionSnapshot(
                    snapshot.Settings,
                    snapshot.AccountModes,
                    (showOriginal ? snapshot.ShowingOriginal.Append(message) : snapshot.ShowingOriginal.Where(id => id != message)).ToFrozenSet()),
            DisplayConversionChanges.ShowingOriginal);

    /// <summary>
    /// 從郵件資料庫讀取存在的帳號的覆寫並更新快照；與目前不同時引發 <see cref="Changed"/>。讀取依序進行，
    /// 所以最後一次讀取反映最後提交的資料。沒有郵件資料庫時不做任何事。
    /// </summary>
    public async Task LoadAccountModesAsync(CancellationToken cancellationToken)
    {
        if (_reader is null)
        {
            return;
        }

        await _accountsLane.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<AccountId, ChineseConversionMode> modes = await _reader.ReadAsync(ReadAccountModes, cancellationToken).ConfigureAwait(false);
            Update(
                snapshot => SameModes(snapshot.AccountModes, modes)
                    ? snapshot
                    : new DisplayConversionSnapshot(snapshot.Settings, modes.ToFrozenDictionary(), snapshot.ShowingOriginal),
                DisplayConversionChanges.AccountModes);
        }
        finally
        {
            _accountsLane.Release();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _converter.StatusChanged -= OnEngineStatusChanged;
        _subscription?.Dispose();
    }

    internal static string Name(ChineseConversionMode mode) => mode switch
    {
        ChineseConversionMode.Off => "off",
        ChineseConversionMode.TaiwanCharacters => "taiwanCharacters",
        ChineseConversionMode.TaiwanPhrases => "taiwanPhrases",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown conversion mode."),
    };

    private static ChineseConversionMode? Parse(string? name) => name switch
    {
        "off" => ChineseConversionMode.Off,
        "taiwanCharacters" => ChineseConversionMode.TaiwanCharacters,
        "taiwanPhrases" => ChineseConversionMode.TaiwanPhrases,
        _ => null,
    };

    private static void Validate(ChineseConversionMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown conversion mode.");
        }
    }

    private static DisplayTextKey? KeyFor(string text, ChineseConversionMode mode, ChineseConverterStatus status, DisplayConversionSnapshot snapshot) =>
        status is { State: ChineseConverterState.Available, EngineVersion: { } engine, DictionaryVersion: { } dictionary }
            ? new DisplayTextKey(text, mode, engine, dictionary, snapshot.ProtectedTermsVersion)
            : null;

    /// <summary>設定檔中無法辨識的模式退回不轉換，保護詞去掉空白與重複，版本不得為負。</summary>
    private static DisplayConversionSettings Normalize(DisplayConversionSettings? settings)
    {
        settings ??= DisplayConversionSettings.Default;
        return settings with
        {
            Mode = Enum.IsDefined(settings.Mode) ? settings.Mode : ChineseConversionMode.Off,
            ProtectedTerms = NormalizeTerms(settings.ProtectedTerms ?? []),
            ProtectedTermsVersion = Math.Max(0, settings.ProtectedTermsVersion),
        };
    }

    private static string[] NormalizeTerms(IEnumerable<string?> terms) =>
        [.. terms.Select(term => term?.Trim()).Where(term => !string.IsNullOrEmpty(term)).Select(term => term!).Distinct(StringComparer.Ordinal)];

    private static bool SameModes(IReadOnlyDictionary<AccountId, ChineseConversionMode> current, Dictionary<AccountId, ChineseConversionMode> loaded) =>
        current.Count == loaded.Count && loaded.All(entry => current.TryGetValue(entry.Key, out ChineseConversionMode mode) && mode == entry.Value);

    private static Dictionary<AccountId, ChineseConversionMode> ReadAccountModes(SqliteConnection connection, SqliteTransaction transaction)
    {
        var modes = new Dictionary<AccountId, ChineseConversionMode>();
        foreach ((long id, string? name) in connection.Query<(long, string?)>(
            "SELECT id, display_conversion FROM account WHERE display_conversion IS NOT NULL",
            transaction: transaction))
        {
            if (Parse(name) is { } mode)
            {
                modes[new AccountId(id)] = mode;
            }
        }

        return modes;
    }

    private void UpdateSettings(Func<DisplayConversionSettings, DisplayConversionSettings> change, DisplayConversionChanges kind)
    {
        DisplayConversionSnapshot previous;
        DisplayConversionSnapshot current;
        lock (_gate)
        {
            previous = _current;
            DisplayConversionSettings settings = change(previous.Settings);
            if (settings == previous.Settings)
            {
                return;
            }

            // 先保存：保存失敗時例外交給呼叫端，快照維持原狀
            _settings.Write(DisplayConversionSettings.SectionName, settings);
            current = new DisplayConversionSnapshot(settings, previous.AccountModes, previous.ShowingOriginal);
            Volatile.Write(ref _current, current);
        }

        Changed?.Invoke(this, new DisplayConversionChangedEventArgs(previous, current, kind));
    }

    private void Update(Func<DisplayConversionSnapshot, DisplayConversionSnapshot> change, DisplayConversionChanges kind)
    {
        DisplayConversionSnapshot previous;
        DisplayConversionSnapshot current;
        lock (_gate)
        {
            previous = _current;
            current = change(previous);
            if (ReferenceEquals(current, previous))
            {
                return;
            }

            Volatile.Write(ref _current, current);
        }

        Changed?.Invoke(this, new DisplayConversionChangedEventArgs(previous, current, kind));
    }

    private void OnEngineStatusChanged(object? sender, EventArgs e)
    {
        ChineseConverterState state = _converter.Status.State;
        ChineseConverterState previous;
        lock (_gate)
        {
            previous = _engineState;
            _engineState = state;
        }

        if (previous == ChineseConverterState.Unavailable && state == ChineseConverterState.Available)
        {
            DisplayConversionSnapshot snapshot = Current;
            Changed?.Invoke(this, new DisplayConversionChangedEventArgs(snapshot, snapshot, DisplayConversionChanges.Engine));
        }
    }

    /// <summary>在寫入者的執行緒上被呼叫：帳號改變時排定一次背景的重新讀取，不在這裡讀取資料庫。</summary>
    private void OnChangeSet(ChangeSet changes)
    {
        if (changes.Accounts.Count == 0 || Interlocked.Exchange(ref _reloadRequested, 1) == 1)
        {
            return;
        }

        _ = Task.Run(ReloadAfterChangeAsync);
    }

#pragma warning disable CA1031 // 背景的重新讀取失敗只記錄；下一次帳號變更時再讀
    private async Task ReloadAfterChangeAsync()
    {
        // 先清除旗標再讀取：讀取期間到達的變更會排定下一次讀取，不會被這次漏掉
        Volatile.Write(ref _reloadRequested, 0);
        try
        {
            await LoadAccountModesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            AccountModesReloadFailed(_logger, exception.GetType().Name);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reloading the per-account display conversion overrides failed ({Reason}); the previous overrides stay in effect")]
    private static partial void AccountModesReloadFailed(ILogger logger, string reason);
}
