using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 搜尋的簡繁通用的正規化：只在功能開啟而且引擎可以使用時有版本；不論顯示的模式都以台灣字形與常用詞彙轉換並套用保護；
/// 版本是規則、引擎、字典與保護詞版本的組合，改變時通知；功能關閉時從不載入引擎，正規化從不等待引擎的載入。
/// </summary>
public sealed class ChineseSearchTextNormalizerTests : IDisposable
{
    private readonly FakeChineseConverter _converter = new();
    private readonly MailFixture _mail = new();
    private readonly DisplayConversionService _display;
    private readonly SearchNormalizationState _state = new();

    public ChineseSearchTextNormalizerTests()
    {
        _display = new DisplayConversionService(new MemorySettingsStore(), _converter, NullLogger<DisplayConversionService>.Instance, _mail.Storage, _mail.Storage);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _display.Dispose();
        _mail.Dispose();
    }

    [Fact]
    public void When_the_feature_is_off_there_is_no_version_nothing_is_normalized_and_the_engine_is_never_loaded()
    {
        using ChineseSearchTextNormalizer normalizer = Create();

        Assert.False(normalizer.IsEnabled);
        Assert.Null(normalizer.VariantsVersion);
        Assert.Null(normalizer.Current);
        Assert.Null(_state.Current);
        Assert.Null(normalizer.Normalize("软件"));
        Assert.Equal(["软件"], normalizer.QueryValues("软件"));
        Assert.Equal(0, _converter.LoadAttempts);
        Assert.Empty(_converter.Calls);
    }

    [Fact]
    public void Turning_the_feature_on_loads_the_engine_and_announces_the_version()
    {
        using ChineseSearchTextNormalizer normalizer = Create();
        int versionChanges = 0;
        int stateChanges = 0;
        normalizer.VersionChanged += (_, _) => versionChanges++;
        normalizer.StateChanged += (_, _) => stateChanges++;

        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);

        Assert.Equal(1, _converter.LoadAttempts);
        Assert.True(normalizer.IsEnabled);
        Assert.Equal("s2twp.1|engine-1|dictionary-1|0", normalizer.VariantsVersion);
        Assert.Same(normalizer.Current, _state.Current);
        Assert.Equal(1, versionChanges);
        Assert.True(stateChanges >= 1);
    }

    [Fact]
    public void The_normalization_uses_taiwan_phrases_whatever_the_display_mode_and_keeps_the_protected_parts()
    {
        using ChineseSearchTextNormalizer normalizer = Create();
        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        _display.SetProtectedTerms(["张三"]);

        Assert.Equal("軟體", normalizer.Normalize("软件"));
        Assert.Equal("张三的軟體", normalizer.Normalize("张三的软件"));
        Assert.Equal("見 https://example.com/软件 me@example.com", normalizer.Normalize("见 https://example.com/软件 me@example.com"));
        Assert.Null(normalizer.Normalize("张三"));
        Assert.Null(normalizer.Normalize("軟體"));
        Assert.Null(normalizer.Normalize("Quarterly report"));
        Assert.Equal(["软件", "軟體"], normalizer.QueryValues("软件"));
        Assert.Equal(["軟體"], normalizer.QueryValues("軟體"));
        Assert.All(_converter.Calls, call => Assert.Equal(ChineseConversionMode.TaiwanPhrases, call.Mode));
    }

    [Fact]
    public async Task An_account_override_alone_turns_the_feature_on_and_a_global_mode_stays_on_when_every_account_is_off()
    {
        AccountId account = await _mail.AddAccountAsync();
        using ChineseSearchTextNormalizer normalizer = Create();

        await _display.SetAccountModeAsync(account, ChineseConversionMode.TaiwanCharacters, Token);
        Assert.True(normalizer.IsEnabled);
        Assert.NotNull(normalizer.VariantsVersion);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        await _display.SetAccountModeAsync(account, ChineseConversionMode.Off, Token);
        Assert.True(normalizer.IsEnabled);
        Assert.NotNull(normalizer.VariantsVersion);

        _display.SetGlobalMode(ChineseConversionMode.Off);
        Assert.False(normalizer.IsEnabled);
        Assert.Null(normalizer.VariantsVersion);
        Assert.Null(_state.Current);
    }

    [Fact]
    public void Changing_the_protected_terms_changes_the_version_but_unrelated_settings_do_not()
    {
        using ChineseSearchTextNormalizer normalizer = Create();
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        string? before = normalizer.VariantsVersion;
        int versionChanges = 0;
        int stateChanges = 0;
        normalizer.VersionChanged += (_, _) => versionChanges++;
        normalizer.StateChanged += (_, _) => stateChanges++;

        _display.SetFirstChoiceAsked(true);
        _display.SetShowOriginal(new MessageId(1), true);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        Assert.Equal(0, versionChanges);
        Assert.Equal(0, stateChanges);

        _display.SetProtectedTerms(["张三"]);

        Assert.Equal("s2twp.1|engine-1|dictionary-1|1", normalizer.VariantsVersion);
        Assert.NotEqual(before, normalizer.VariantsVersion);
        Assert.Equal(1, versionChanges);
        Assert.Equal(1, stateChanges);
    }

    [Fact]
    public void An_engine_or_dictionary_upgrade_changes_the_version()
    {
        using ChineseSearchTextNormalizer normalizer = Create();
        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        int versionChanges = 0;
        normalizer.VersionChanged += (_, _) => versionChanges++;

        _converter.DictionaryVersion = "dictionary-2";
        _converter.BecomeAvailable();
        Assert.Equal("s2twp.1|engine-1|dictionary-2|0", normalizer.VariantsVersion);

        _converter.EngineVersion = "engine-2";
        _converter.BecomeAvailable();
        Assert.Equal("s2twp.1|engine-2|dictionary-2|0", normalizer.VariantsVersion);
        Assert.Equal(2, versionChanges);
    }

    [Fact]
    public void An_unavailable_engine_has_no_version_while_the_feature_stays_on_until_it_recovers()
    {
        _converter.FailWith = ChineseConverterFailure.FileMismatch;
        using ChineseSearchTextNormalizer normalizer = Create();
        int versionChanges = 0;
        normalizer.VersionChanged += (_, _) => versionChanges++;

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);

        Assert.True(normalizer.IsEnabled);
        Assert.Null(normalizer.VariantsVersion);
        Assert.Null(normalizer.Normalize("软件"));
        Assert.Equal(1, _converter.LoadAttempts);

        _converter.BecomeAvailable();

        Assert.Equal("s2twp.1|engine-1|dictionary-1|0", normalizer.VariantsVersion);
        Assert.Equal("軟體", normalizer.Normalize("软件"));
        Assert.Equal(1, versionChanges);
    }

    [Fact]
    public void Normalizing_never_waits_for_the_engine_to_load()
    {
        var converter = new ManualLoadConverter();
        using var display = new DisplayConversionService(new MemorySettingsStore(), converter, NullLogger<DisplayConversionService>.Instance);
        using var normalizer = new ChineseSearchTextNormalizer(display, converter);
        int versionChanges = 0;
        normalizer.VersionChanged += (_, _) => versionChanges++;

        display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);

        Assert.Equal(1, converter.LoadRequests);
        Assert.True(normalizer.IsEnabled);
        Assert.Null(normalizer.VariantsVersion);
        Assert.Null(normalizer.Normalize("软件"));
        Assert.Equal(["软件"], normalizer.QueryValues("软件"));
        Assert.Equal(0, converter.ConvertsBeforeLoad);

        converter.CompleteLoad();

        Assert.Equal(1, versionChanges);
        Assert.Equal("軟體", normalizer.Normalize("软件"));
    }

    [Fact]
    public void After_disposal_changes_are_no_longer_followed()
    {
        ChineseSearchTextNormalizer normalizer = Create();
        int changes = 0;
        normalizer.StateChanged += (_, _) => changes++;
        normalizer.Dispose();

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);

        Assert.Equal(0, changes);
        Assert.Equal(0, _converter.LoadAttempts);
    }

    private ChineseSearchTextNormalizer Create() => new(_display, _converter, _state);
}

/// <summary>以隨附的 OpenCC 正規化：查詢的值與台灣詞彙、保護的部分。</summary>
public sealed class ChineseSearchTextNormalizerEngineTests(OpenCcConverterFixture fixture) : IClassFixture<OpenCcConverterFixture>, IDisposable
{
    private readonly DisplayConversionService _display = new(new MemorySettingsStore(), fixture.Converter, NullLogger<DisplayConversionService>.Instance);

    public void Dispose() => _display.Dispose();

    [Fact]
    public async Task The_real_engine_gives_taiwan_phrases_and_keeps_the_protected_parts()
    {
        using var normalizer = new ChineseSearchTextNormalizer(_display, fixture.Converter);
        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        _display.SetProtectedTerms(["张三"]);
        ChineseConverterStatus status = await fixture.Converter.EnsureLoadedAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"s2twp.1|{status.EngineVersion}|{status.DictionaryVersion}|1", normalizer.VariantsVersion);
        Assert.Equal(["软件", "軟體"], normalizer.QueryValues("软件"));
        Assert.Equal("滑鼠", normalizer.Normalize("鼠标"));
        Assert.Equal("軟體", normalizer.Normalize("軟件"));
        Assert.Equal("张三的資訊在 https://example.com/信息", normalizer.Normalize("张三的信息在 https://example.com/信息"));
        Assert.Null(normalizer.Normalize("滑鼠與網路"));
    }
}
