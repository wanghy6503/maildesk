using System.Text.Json;
using MailDesk.Core.Conversion;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 可預測的替身引擎：台灣字形只換字，台灣字形與常用詞彙先換詞再換字。記下每次轉換的輸入與載入的次數，
/// 並可以設定為無法使用，觀察呼叫端在關閉時不碰引擎、在無法使用時退回原文。
/// </summary>
internal sealed class FakeChineseConverter : IChineseConverter
{
    private static readonly (string From, string To)[] Characters =
    [
        ("软", "軟"), ("体", "體"), ("发", "發"), ("这", "這"), ("个", "個"), ("说", "說"), ("开", "開"), ("标", "標"),
        ("请", "請"), ("访", "訪"), ("问", "問"), ("网", "網"), ("页", "頁"), ("计", "計"), ("划", "劃"), ("报", "報"),
        ("告", "告"), ("码", "碼"), ("们", "們"), ("会", "會"), ("议", "議"), ("时", "時"), ("间", "間"), ("电", "電"),
        ("脑", "腦"), ("图", "圖"), ("片", "片"), ("关", "關"), ("于", "於"), ("东", "東"), ("张", "張"), ("见", "見"), ("载", "載"),
    ];

    private static readonly (string From, string To)[] Phrases = [("软件", "軟體"), ("鼠标", "滑鼠"), ("信息", "資訊"), ("网络", "網路")];

    private readonly Lock _gate = new();
    private readonly List<(string Text, ChineseConversionMode Mode)> _calls = [];
    private ChineseConverterStatus _status = ChineseConverterStatus.NotLoaded;

    public event EventHandler? StatusChanged;

    /// <summary>載入時的結果；預設可以使用。</summary>
    public ChineseConverterFailure FailWith { get; set; }

    public string EngineVersion { get; set; } = "engine-1";

    public string DictionaryVersion { get; set; } = "dictionary-1";

    public ChineseConverterStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>嘗試載入的次數（第一次轉換、等待載入與重試都算）。</summary>
    public int LoadAttempts { get; private set; }

    /// <summary>交給引擎轉換的每一段文字。</summary>
    public IReadOnlyList<(string Text, ChineseConversionMode Mode)> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public ChineseConversionResult Convert(string text, ChineseConversionMode mode)
    {
        if (mode == ChineseConversionMode.Off)
        {
            return new ChineseConversionResult(text, false);
        }

        if (Load().State != ChineseConverterState.Available)
        {
            return new ChineseConversionResult(text, false);
        }

        lock (_gate)
        {
            _calls.Add((text, mode));
        }

        string result = text;
        if (mode == ChineseConversionMode.TaiwanPhrases)
        {
            foreach ((string from, string to) in Phrases)
            {
                result = result.Replace(from, to, StringComparison.Ordinal);
            }
        }

        foreach ((string from, string to) in Characters)
        {
            result = result.Replace(from, to, StringComparison.Ordinal);
        }

        return new ChineseConversionResult(result, true);
    }

    public Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken) => Task.FromResult(Load());

    public Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_status.State == ChineseConverterState.Unavailable)
            {
                _status = ChineseConverterStatus.NotLoaded;
            }
        }

        return Task.FromResult(Load());
    }

    /// <summary>以目前的版本改為可以使用並通知（模擬重試成功或升級後重新載入）。</summary>
    public void BecomeAvailable()
    {
        lock (_gate)
        {
            _status = new ChineseConverterStatus { State = ChineseConverterState.Available, EngineVersion = EngineVersion, DictionaryVersion = DictionaryVersion };
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearCalls()
    {
        lock (_gate)
        {
            _calls.Clear();
        }
    }

    private ChineseConverterStatus Load()
    {
        bool changed = false;
        ChineseConverterStatus status;
        lock (_gate)
        {
            if (_status.State == ChineseConverterState.NotLoaded)
            {
                LoadAttempts++;
                _status = FailWith == ChineseConverterFailure.None
                    ? new ChineseConverterStatus { State = ChineseConverterState.Available, EngineVersion = EngineVersion, DictionaryVersion = DictionaryVersion }
                    : new ChineseConverterStatus { State = ChineseConverterState.Unavailable, Failure = FailWith };
                changed = true;
            }

            status = _status;
        }

        if (changed)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        return status;
    }
}

/// <summary>記憶體中的設定，以與設定檔相同的 JSON 序列化保存每個區段（型別無法還原時傳回預設值）。</summary>
internal sealed class MemorySettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Dictionary<string, string> _sections = new(StringComparer.Ordinal);

    public SettingsRecovery? Recovery => null;

    public int Writes { get; private set; }

    public T Read<T>(string section, T defaultValue)
    {
        lock (_sections)
        {
            if (!_sections.TryGetValue(section, out string? json))
            {
                return defaultValue;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(json, Options) ?? defaultValue;
            }
            catch (JsonException)
            {
                return defaultValue;
            }
        }
    }

    public void Write<T>(string section, T value)
    {
        lock (_sections)
        {
            _sections[section] = JsonSerializer.Serialize(value, Options);
            Writes++;
        }
    }

    /// <summary>直接放入一段 JSON（模擬設定檔中既有或損毀的內容）。</summary>
    public void Put(string section, string json)
    {
        lock (_sections)
        {
            _sections[section] = json;
        }
    }

    public string? Raw(string section)
    {
        lock (_sections)
        {
            return _sections.TryGetValue(section, out string? json) ? json : null;
        }
    }
}
