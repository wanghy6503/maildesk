using MailDesk.Core.Conversion;
using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Conversion;

/// <summary>引擎無法使用時狀態列的說明：功能開啟時才出現、附原因的類型、恢復或關閉時移除，這次執行只出現一次。</summary>
public sealed class ConversionUnavailableNoticeTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeDisplaySettings _display = new();
    private readonly FakeConverter _converter = new();
    private readonly StatusBarService _statusBar = new() { IdleText = "就緒" };
    private readonly QueuedSynchronizationContext _ui = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void With_the_feature_on_an_unavailable_engine_is_explained_on_the_status_bar_with_the_reason()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanPhrases });
        using ConversionUnavailableNotice notice = Start();

        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMismatch, @"C:\Program Files\MailDesk\opencc"));
        Assert.Equal("就緒", _statusBar.StatusText);
        _ui.RunAll();

        Assert.Equal("台灣繁體顯示暫時無法使用（引擎或字典檔案不符）", _statusBar.StatusText);
        Assert.Equal(StatusKind.Idle, _statusBar.Kind);
        Assert.DoesNotContain("opencc", _statusBar.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void An_engine_that_was_already_unavailable_at_start_is_explained()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanCharacters });
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.LibraryLoadFailed));

        using ConversionUnavailableNotice notice = Start();

        Assert.Equal("台灣繁體顯示暫時無法使用（無法載入轉換引擎）", _statusBar.Notice);
    }

    [Fact]
    public void With_the_feature_off_nothing_is_explained()
    {
        using ConversionUnavailableNotice notice = Start();

        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        _ui.RunAll();

        Assert.Null(_statusBar.Notice);
        Assert.Equal("就緒", _statusBar.StatusText);
    }

    [Fact]
    public void The_explanation_is_shown_only_once_in_a_run()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanPhrases });
        using ConversionUnavailableNotice notice = Start();
        var notices = new List<string?>();
        _statusBar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusBarService.Notice))
            {
                notices.Add(_statusBar.Notice);
            }
        };

        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        _ui.RunAll();
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        _display.SetProtectedTerms(["张三"]);
        _ui.RunAll();

        // 重試成功時移除；之後再失敗由設定頁顯示診斷資訊，狀態列不再說明
        _converter.Report(FakeConverter.Available);
        _ui.RunAll();
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.CreateFailed));
        _ui.RunAll();

        Assert.Equal(["台灣繁體顯示暫時無法使用（缺少引擎或字典檔案）", null], notices);
        Assert.Equal("就緒", _statusBar.StatusText);
    }

    [Fact]
    public void Turning_the_feature_off_removes_the_explanation()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanPhrases });
        _converter.Report(FakeConverter.Unavailable(ChineseConverterFailure.FileMissing));
        using ConversionUnavailableNotice notice = Start();

        _display.SetGlobalMode(ChineseConversionMode.Off);
        _ui.RunAll();

        Assert.Null(_statusBar.Notice);
    }

    [Fact]
    public void Observing_the_engine_never_loads_it()
    {
        _display.Load(DisplayConversionSettings.Default with { Mode = ChineseConversionMode.TaiwanPhrases });

        using ConversionUnavailableNotice notice = Start();
        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);
        _ui.RunAll();

        Assert.Equal(0, _converter.Loads);
        Assert.Equal(0, _converter.Retries);
    }

    private ConversionUnavailableNotice Start()
    {
        var notice = new ConversionUnavailableNotice(_display, _converter, _statusBar, _ui);
        notice.Start();
        return notice;
    }
}
