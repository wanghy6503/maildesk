using System.Collections.Frozen;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Tests.Conversion;

/// <summary>
/// 記憶體中的台灣繁體顯示設定：與真正的服務一樣正規化保護詞、只在實際改變時更新快照並引發事件（保護詞改變時版本加一）。
/// 記下每次寫入，不做任何轉換。
/// </summary>
internal sealed class FakeDisplaySettings : IDisplayConversion
{
    private DisplayConversionSnapshot _current = DisplayConversionSnapshot.Default;

    public event EventHandler<DisplayConversionChangedEventArgs>? Changed;

    public DisplayConversionSnapshot Current => _current;

    /// <summary>每次實際保存的變更種類，依先後。</summary>
    public List<DisplayConversionChanges> Writes { get; } = [];

    /// <summary>保存設定時要丟出的例外；為 <see langword="null"/> 時正常保存。</summary>
    public Exception? WriteFailure { get; set; }

    /// <summary>以指定的設定檔內容與帳號覆寫開始，不引發事件。</summary>
    public void Load(DisplayConversionSettings settings, IReadOnlyDictionary<AccountId, ChineseConversionMode>? accountModes = null) =>
        _current = new DisplayConversionSnapshot(settings, (accountModes ?? new Dictionary<AccountId, ChineseConversionMode>()).ToFrozenDictionary(), FrozenSet<MessageId>.Empty);

    public ChineseConversionMode ModeFor(AccountId account) => _current.ModeFor(account);

    public ChineseConversionMode ModeFor(AccountId account, MessageId message) => _current.ModeFor(account, message);

    public bool IsShowingOriginal(MessageId message) => _current.ShowingOriginal.Contains(message);

    public string ConvertText(string text, ChineseConversionMode mode) => throw new InvalidOperationException("The settings interface must not convert text.");

    public void SetGlobalMode(ChineseConversionMode mode) =>
        Update(_current.Settings with { Mode = mode }, _current.AccountModes, DisplayConversionChanges.GlobalMode);

    public void SetFirstChoiceAsked(bool asked) =>
        Update(_current.Settings with { FirstChoiceAsked = asked }, _current.AccountModes, DisplayConversionChanges.FirstChoice);

    public void SetProtectedTerms(IEnumerable<string?> terms)
    {
        string[] normalized = [.. terms.Select(term => term?.Trim()).Where(term => !string.IsNullOrEmpty(term)).Select(term => term!).Distinct(StringComparer.Ordinal)];
        DisplayConversionSettings settings = _current.Settings;
        if (!settings.ProtectedTerms.SequenceEqual(normalized, StringComparer.Ordinal))
        {
            Update(settings with { ProtectedTerms = normalized, ProtectedTermsVersion = settings.ProtectedTermsVersion + 1 }, _current.AccountModes, DisplayConversionChanges.ProtectedTerms);
        }
    }

    public Task SetAccountModeAsync(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken)
    {
        var modes = new Dictionary<AccountId, ChineseConversionMode>(_current.AccountModes);
        if (mode is { } value)
        {
            modes[account] = value;
        }
        else
        {
            modes.Remove(account);
        }

        Update(_current.Settings, modes, DisplayConversionChanges.AccountModes);
        return Task.CompletedTask;
    }

    public void SetShowOriginal(MessageId message, bool showOriginal) => throw new NotSupportedException();

    private void Update(DisplayConversionSettings settings, IReadOnlyDictionary<AccountId, ChineseConversionMode> modes, DisplayConversionChanges kind)
    {
        DisplayConversionSnapshot previous = _current;
        bool sameModes = modes.Count == previous.AccountModes.Count && modes.All(entry => previous.AccountModes.TryGetValue(entry.Key, out ChineseConversionMode mode) && mode == entry.Value);
        if (settings == previous.Settings && sameModes)
        {
            return;
        }

        if (WriteFailure is { } failure)
        {
            throw failure;
        }

        _current = new DisplayConversionSnapshot(settings, modes.ToFrozenDictionary(), previous.ShowingOriginal);
        Writes.Add(kind);
        Changed?.Invoke(this, new DisplayConversionChangedEventArgs(previous, _current, kind));
    }
}

/// <summary>由測試決定狀態的轉換引擎；記下載入與轉換的呼叫，設定介面不應該觸發它們。</summary>
internal sealed class FakeConverter : IChineseConverter
{
    public event EventHandler? StatusChanged;

    public ChineseConverterStatus Status { get; private set; } = ChineseConverterStatus.NotLoaded;

    /// <summary>重試之後的狀態。</summary>
    public ChineseConverterStatus? RetryResult { get; set; }

    public int Retries { get; private set; }

    /// <summary>轉換或載入的呼叫次數（重試不算）。</summary>
    public int Loads { get; private set; }

    public static ChineseConverterStatus Available { get; } = new()
    {
        State = ChineseConverterState.Available,
        EngineVersion = "1.4.2+a1b2",
        DictionaryVersion = "d41d8c",
    };

    public static ChineseConverterStatus Unavailable(ChineseConverterFailure failure, string? message = null) => new()
    {
        State = ChineseConverterState.Unavailable,
        Failure = failure,
        EngineVersion = "1.4.2+a1b2",
        DictionaryVersion = "d41d8c",
        EngineMessage = message,
    };

    /// <summary>改變狀態並引發事件（真正的引擎在背景執行緒上引發）。</summary>
    public void Report(ChineseConverterStatus status)
    {
        Status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public ChineseConversionResult Convert(string text, ChineseConversionMode mode)
    {
        Loads++;
        return new ChineseConversionResult(text, false);
    }

    public Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        Loads++;
        return Task.FromResult(Status);
    }

    public Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken)
    {
        Retries++;
        if (RetryResult is { } result)
        {
            Report(result);
        }

        return Task.FromResult(Status);
    }
}
