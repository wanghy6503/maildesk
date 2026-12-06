using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Conversion;

/// <summary>
/// 台灣繁體顯示的設定、優先序與通知：設定檔的區段、帳號覆寫（郵件資料庫）、單封的切換（記憶體）、
/// 功能是否開啟，以及短文字的轉換與快取。
/// </summary>
public sealed class DisplayConversionServiceTests : IDisposable
{
    private readonly MemorySettingsStore _settings = new();
    private readonly FakeChineseConverter _converter = new();
    private readonly MailFixture _mail = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _mail.Dispose();

    [Fact]
    public void Without_any_settings_nothing_is_converted_and_the_feature_is_off()
    {
        using DisplayConversionService service = Create();

        DisplayConversionSnapshot current = service.Current;
        Assert.Equal(ChineseConversionMode.Off, current.GlobalMode);
        Assert.False(current.FirstChoiceAsked);
        Assert.Empty(current.Settings.ProtectedTerms);
        Assert.Equal(0, current.ProtectedTermsVersion);
        Assert.False(current.IsEnabled);
        Assert.Equal(ChineseConversionMode.Off, service.ModeFor(new AccountId(1)));
        Assert.Equal("软件", service.ConvertText("软件", service.ModeFor(new AccountId(1))));
        Assert.Equal(0, _converter.LoadAttempts);
    }

    [Fact]
    public void Settings_are_saved_in_their_own_section_and_read_back_by_a_new_instance()
    {
        using (DisplayConversionService service = Create())
        {
            service.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
            service.SetFirstChoiceAsked(true);
            service.SetProtectedTerms(["张三", " 微软 ", "", "张三"]);
        }

        Assert.Contains("\"mode\":\"TaiwanPhrases\"", _settings.Raw(DisplayConversionSettings.SectionName), StringComparison.Ordinal);
        using DisplayConversionService reopened = Create();
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, reopened.Current.GlobalMode);
        Assert.True(reopened.Current.FirstChoiceAsked);
        Assert.Equal(["张三", "微软"], reopened.Current.Settings.ProtectedTerms);
        Assert.Equal(1, reopened.Current.ProtectedTermsVersion);
    }

    [Fact]
    public void Unrecognized_settings_fall_back_to_the_defaults()
    {
        _settings.Put(DisplayConversionSettings.SectionName, "{\"mode\":\"Klingon\",\"protectedTermsVersion\":3}");

        using DisplayConversionService service = Create();

        Assert.Equal(ChineseConversionMode.Off, service.Current.GlobalMode);
        Assert.Equal(0, service.Current.ProtectedTermsVersion);
    }

    [Fact]
    public void The_protected_terms_version_increases_only_when_the_list_actually_changes()
    {
        using DisplayConversionService service = Create();
        var changes = new List<DisplayConversionChangedEventArgs>();
        service.Changed += (_, e) => changes.Add(e);

        service.SetProtectedTerms(["张三"]);
        service.SetProtectedTerms([" 张三 "]);
        service.SetProtectedTerms(["张三", "李四"]);

        Assert.Equal(2, service.Current.ProtectedTermsVersion);
        Assert.Equal(2, changes.Count);
        Assert.All(changes, e => Assert.Equal(DisplayConversionChanges.ProtectedTerms, e.Changes));
        Assert.All(changes, e => Assert.True(e.AffectsLists));
    }

    [Fact]
    public void Writing_the_same_value_does_not_notify()
    {
        using DisplayConversionService service = Create();
        int notified = 0;
        service.Changed += (_, _) => notified++;

        service.SetGlobalMode(ChineseConversionMode.Off);
        service.SetFirstChoiceAsked(false);
        service.SetProtectedTerms([]);
        service.SetShowOriginal(new MessageId(1), false);

        Assert.Equal(0, notified);
        Assert.Equal(0, _settings.Writes);
    }

    [Fact]
    public async Task The_message_toggle_beats_the_account_override_which_beats_the_global_mode()
    {
        AccountId work = await _mail.AddAccountAsync("work@example.com");
        AccountId home = await _mail.AddAccountAsync("home@example.com");
        using DisplayConversionService service = Create();
        service.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);

        await service.SetAccountModeAsync(work, ChineseConversionMode.TaiwanCharacters, Token);

        Assert.Equal(ChineseConversionMode.TaiwanCharacters, service.ModeFor(work));
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, service.ModeFor(home));

        var message = new MessageId(42);
        service.SetShowOriginal(message, true);
        Assert.True(service.IsShowingOriginal(message));
        Assert.Equal(ChineseConversionMode.Off, service.ModeFor(work, message));
        Assert.Equal(ChineseConversionMode.TaiwanCharacters, service.ModeFor(work, new MessageId(43)));

        service.SetShowOriginal(message, false);
        Assert.Equal(ChineseConversionMode.TaiwanCharacters, service.ModeFor(work, message));

        await service.SetAccountModeAsync(work, null, Token);
        Assert.Equal(ChineseConversionMode.TaiwanPhrases, service.ModeFor(work));
    }

    [Fact]
    public async Task Account_overrides_are_stored_in_the_mail_database_and_loaded_by_a_new_instance()
    {
        AccountId account = await _mail.AddAccountAsync();
        using (DisplayConversionService service = Create())
        {
            await service.SetAccountModeAsync(account, ChineseConversionMode.Off, Token);
        }

        Assert.Equal("off", _mail.Scalar<string>("SELECT display_conversion FROM account WHERE id = @id", new { id = account.Value }));
        using DisplayConversionService reopened = Create();
        Assert.Empty(reopened.Current.AccountModes);

        await reopened.LoadAccountModesAsync(Token);

        Assert.Equal(ChineseConversionMode.Off, reopened.Current.AccountModes[account]);
    }

    [Fact]
    public async Task The_feature_is_on_when_the_global_mode_or_any_existing_account_converts()
    {
        AccountId account = await _mail.AddAccountAsync();
        using DisplayConversionService service = Create();
        var changes = new System.Collections.Concurrent.ConcurrentQueue<DisplayConversionChangedEventArgs>();
        service.Changed += (_, e) => changes.Enqueue(e);

        await service.SetAccountModeAsync(account, ChineseConversionMode.TaiwanCharacters, Token);
        Assert.True(service.Current.IsEnabled);
        DisplayConversionChangedEventArgs enabled = Assert.Single(changes);
        Assert.True(enabled.EnabledChanged);
        Assert.Equal(DisplayConversionChanges.AccountModes, enabled.Changes);

        // 帳號被移除之後（背景依變更集重新讀取），它的覆寫不再讓功能開啟
        await _mail.WriteAsync(t => _mail.Store.DeleteAccount(t, account));
        await WaitUntilAsync(() => changes.Count == 2);
        DisplayConversionChangedEventArgs disabled = changes.Last();
        Assert.True(disabled.EnabledChanged);
        Assert.False(disabled.Current.IsEnabled);
        Assert.False(service.Current.IsEnabled);
    }

    [Fact]
    public async Task An_account_that_does_not_exist_is_ignored()
    {
        using DisplayConversionService service = Create();

        await service.SetAccountModeAsync(new AccountId(999), ChineseConversionMode.TaiwanPhrases, Token);

        Assert.Empty(service.Current.AccountModes);
        Assert.False(service.Current.IsEnabled);
    }

    [Fact]
    public async Task Without_the_mail_database_account_overrides_cannot_be_saved()
    {
        using var service = new DisplayConversionService(_settings, _converter, NullLogger<DisplayConversionService>.Instance);

        await service.LoadAccountModesAsync(Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetAccountModeAsync(new AccountId(1), ChineseConversionMode.Off, Token));
    }

    [Fact]
    public void Short_text_is_converted_with_protection_and_cached_by_text_mode_and_versions()
    {
        using DisplayConversionService service = Create();
        service.SetProtectedTerms(["张三"]);

        Assert.Equal("張三的軟體", service.ConvertText("張三的软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Equal("张三的軟件", service.ConvertText("张三的软件", ChineseConversionMode.TaiwanCharacters));
        Assert.Equal("見 https://example.com/软件 軟體", service.ConvertText("见 https://example.com/软件 软件", ChineseConversionMode.TaiwanPhrases));
        int calls = _converter.Calls.Count;

        Assert.Equal("张三的軟件", service.ConvertText("张三的软件", ChineseConversionMode.TaiwanCharacters));
        Assert.Equal(calls, _converter.Calls.Count);

        // 保護詞改變後版本不同，不使用舊的結果
        service.SetProtectedTerms([]);
        Assert.Equal("張三的軟件", service.ConvertText("张三的软件", ChineseConversionMode.TaiwanCharacters));
        Assert.True(_converter.Calls.Count > calls);
    }

    [Fact]
    public void Text_without_chinese_characters_never_reaches_the_engine()
    {
        using DisplayConversionService service = Create();

        Assert.Equal("Quarterly report", service.ConvertText("Quarterly report", ChineseConversionMode.TaiwanPhrases));

        Assert.Equal(0, _converter.LoadAttempts);
        Assert.Empty(_converter.Calls);
    }

    [Fact]
    public void When_the_engine_is_unavailable_the_original_text_is_shown()
    {
        _converter.FailWith = ChineseConverterFailure.FileMismatch;
        using DisplayConversionService service = Create();

        Assert.Equal("软件", service.ConvertText("软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Equal("软件", service.ConvertText("软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Equal(1, _converter.LoadAttempts);
    }

    [Fact]
    public void Recovering_from_an_unavailable_engine_notifies_so_lists_convert_again()
    {
        _converter.FailWith = ChineseConverterFailure.LibraryLoadFailed;
        using DisplayConversionService service = Create();
        var changes = new List<DisplayConversionChangedEventArgs>();
        service.Changed += (_, e) => changes.Add(e);

        Assert.Equal("软件", service.ConvertText("软件", ChineseConversionMode.TaiwanPhrases));
        Assert.Empty(changes);

        _converter.BecomeAvailable();

        Assert.Equal(DisplayConversionChanges.Engine, Assert.Single(changes).Changes);
        Assert.True(changes[0].AffectsLists);
        Assert.Equal("軟體", service.ConvertText("软件", ChineseConversionMode.TaiwanPhrases));
    }

    [Fact]
    public void The_first_successful_load_does_not_notify()
    {
        using DisplayConversionService service = Create();
        int notified = 0;
        service.Changed += (_, _) => notified++;

        service.ConvertText("软件", ChineseConversionMode.TaiwanPhrases);

        Assert.Equal(ChineseConverterState.Available, _converter.Status.State);
        Assert.Equal(0, notified);
    }

    [Fact]
    public void A_message_toggle_affects_reading_but_not_lists()
    {
        using DisplayConversionService service = Create();
        DisplayConversionChangedEventArgs? change = null;
        service.Changed += (_, e) => change = e;

        service.SetShowOriginal(new MessageId(7), true);

        Assert.NotNull(change);
        Assert.Equal(DisplayConversionChanges.ShowingOriginal, change.Changes);
        Assert.False(change.AffectsLists);
        Assert.True(change.AffectsReading);
        Assert.False(change.EnabledChanged);
    }

    [Fact]
    public void Unknown_modes_are_rejected()
    {
        using DisplayConversionService service = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => service.SetGlobalMode((ChineseConversionMode)9));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        // 帳號變更後的重新讀取在背景進行；以短暫的輪詢等待它完成，最多五秒
        for (int attempt = 0; attempt < 500 && !condition(); attempt++)
        {
            await Task.Delay(10, Token);
        }

        Assert.True(condition());
    }

    private DisplayConversionService Create() =>
        new(_settings, _converter, NullLogger<DisplayConversionService>.Instance, _mail.Storage, _mail.Storage, _mail.Storage);
}
