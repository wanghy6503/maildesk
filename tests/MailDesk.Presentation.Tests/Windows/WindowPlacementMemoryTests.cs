using System.Text.Json;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Windows;
using static MailDesk.Presentation.Tests.Windows.Screens;

namespace MailDesk.Presentation.Tests.Windows;

public sealed class WindowPlacementMemoryTests
{
    private static readonly WindowSizeLimits Limits = new(480, 360, 32);
    private static readonly DisplayLayout Single = Layout(Primary100);

    // 設定檔的命名方式：屬性名稱以小寫開頭
    private static readonly JsonSerializerOptions SettingsFileNaming = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly InMemorySettingsStore _settings = new();

    [Fact]
    public void The_first_window_of_a_kind_that_was_never_saved_is_left_to_the_system()
    {
        var memory = new WindowPlacementMemory(_settings);

        Assert.Null(memory.Opening(new FakeWindow(), WindowKinds.Compose, Single, Primary100, Limits));
    }

    [Fact]
    public void The_last_closed_window_of_a_kind_is_saved_in_the_section_of_that_kind_and_restores_the_next_one()
    {
        var memory = new WindowPlacementMemory(_settings);
        var first = new FakeWindow();
        var second = new FakeWindow();
        memory.Opening(first, WindowKinds.Compose, Single, Primary100, Limits);
        memory.Opening(second, WindowKinds.Compose, Single, Primary100, Limits);

        memory.Closed(second, At(200, 100, 800, 600), Single);
        memory.Closed(first, At(300, 200, 900, 700, maximized: true), Single);
        WindowTarget? next = memory.Opening(new FakeWindow(), WindowKinds.Compose, Single, Primary100, Limits);

        Assert.Equal(
            new WindowPlacement { Left = 300, Top = 200, Width = 900, Height = 700, IsMaximized = true },
            _settings.Read<WindowPlacement?>("composeWindow", null));
        Assert.Equal(new WindowTarget(300, 200, 900, 700, IsMaximized: true), next);
    }

    [Fact]
    public void Every_kind_has_its_own_section_and_the_reader_keeps_the_existing_one()
    {
        Assert.Equal("readerWindow", WindowKinds.SectionFor(WindowKinds.Reader));
        Assert.Equal("composeWindow", WindowKinds.SectionFor(WindowKinds.Compose));
        Assert.Equal("previewWindow", WindowKinds.SectionFor(WindowKinds.Preview));
        Assert.Equal("rawMessageWindow", WindowKinds.SectionFor(WindowKinds.RawMessage));
        Assert.Equal("settingsWindow", WindowKinds.SectionFor(WindowKinds.Settings));
        Assert.DoesNotContain(
            WindowPlacement.SectionName,
            new[] { WindowKinds.Reader, WindowKinds.Compose, WindowKinds.RawMessage, WindowKinds.Preview, WindowKinds.Rules, WindowKinds.ComposeManagement, WindowKinds.AiSettings, WindowKinds.AiProposals, WindowKinds.DailyBriefing, WindowKinds.Settings }
                .Select(WindowKinds.SectionFor));
    }

    [Fact]
    public void A_window_opened_while_another_of_its_kind_is_open_is_offset_from_the_last_opened_one_where_it_is_now()
    {
        _settings.Write("readerWindow", new WindowPlacement { Left = 100, Top = 100, Width = 900, Height = 700 });
        var memory = new WindowPlacementMemory(_settings);
        var first = new FakeWindow();
        var second = new FakeWindow();

        WindowTarget? firstTarget = memory.Opening(first, WindowKinds.Reader, Single, Primary100, Limits);
        first.Snapshot = At(150, 120, 900, 700);
        WindowTarget? secondTarget = memory.Opening(second, WindowKinds.Reader, Single, Primary100, Limits);
        second.Snapshot = At(174, 144, 900, 700);

        // 使用者把第二個視窗拖到別處之後，第三個從第二個現在的位置錯開
        second.Snapshot = At(500, 200, 900, 700);
        WindowTarget? thirdTarget = memory.Opening(new FakeWindow(), WindowKinds.Reader, Single, Primary100, Limits);

        Assert.Equal(new WindowTarget(100, 100, 900, 700, false), firstTarget);
        Assert.Equal(new WindowTarget(174, 144, 900, 700, false), secondTarget);
        Assert.Equal(new WindowTarget(524, 224, 900, 700, false), thirdTarget);
    }

    [Fact]
    public void When_the_last_opened_window_has_closed_the_offset_is_from_the_one_opened_before_it()
    {
        var memory = new WindowPlacementMemory(_settings);
        var first = new FakeWindow { Snapshot = At(100, 100, 900, 700) };
        var second = new FakeWindow { Snapshot = At(400, 100, 900, 700) };
        memory.Opening(first, WindowKinds.Reader, Single, Primary100, Limits);
        memory.Opening(second, WindowKinds.Reader, Single, Primary100, Limits);

        memory.Closed(second, second.Snapshot, Single);
        WindowTarget? next = memory.Opening(new FakeWindow(), WindowKinds.Reader, Single, Primary100, Limits);

        Assert.Equal(new WindowTarget(124, 124, 900, 700, false), next);
    }

    [Fact]
    public void Windows_of_different_kinds_do_not_offset_from_each_other()
    {
        _settings.Write("composeWindow", new WindowPlacement { Left = 600, Top = 100, Width = 800, Height = 600 });
        var memory = new WindowPlacementMemory(_settings);
        memory.Opening(new FakeWindow { Snapshot = At(600, 100, 900, 700) }, WindowKinds.Reader, Single, Primary100, Limits);

        WindowTarget? compose = memory.Opening(new FakeWindow(), WindowKinds.Compose, Single, Primary100, Limits);

        Assert.Equal(new WindowTarget(600, 100, 800, 600, false), compose);
        Assert.Single(memory.OpenWindows(WindowKinds.Reader));
        Assert.Single(memory.OpenWindows(WindowKinds.Compose));
    }

    [Fact]
    public void A_window_that_has_not_been_shown_yet_is_skipped_as_the_base_of_the_offset()
    {
        _settings.Write("readerWindow", new WindowPlacement { Left = 100, Top = 100, Width = 900, Height = 700 });
        var memory = new WindowPlacementMemory(_settings);
        memory.Opening(new FakeWindow(), WindowKinds.Reader, Single, Primary100, Limits);

        WindowTarget? next = memory.Opening(new FakeWindow(), WindowKinds.Reader, Single, Primary100, Limits);

        Assert.Equal(new WindowTarget(100, 100, 900, 700, false), next);
    }

    [Fact]
    public void A_window_closed_without_a_known_position_keeps_the_saved_one_and_an_unknown_window_changes_nothing()
    {
        _settings.Write("previewWindow", new WindowPlacement { Left = 100, Top = 100, Width = 900, Height = 700 });
        var memory = new WindowPlacementMemory(_settings);
        var window = new FakeWindow();
        memory.Opening(window, WindowKinds.Preview, Single, Primary100, Limits);

        memory.Closed(window, null, Single);
        memory.Closed(new FakeWindow(), At(0, 0, 500, 500), Single);

        Assert.Equal(1, _settings.Writes["previewWindow"]);
        Assert.Empty(memory.AllOpenWindows);
    }

    [Fact]
    public void Registering_the_same_window_twice_is_a_programming_error()
    {
        var memory = new WindowPlacementMemory(_settings);
        var window = new FakeWindow();
        memory.Opening(window, WindowKinds.Rules, Single, Primary100, Limits);

        Assert.Throws<InvalidOperationException>(() => memory.Opening(window, WindowKinds.Rules, Single, Primary100, Limits));
    }

    [Fact]
    public void A_reader_window_position_saved_by_the_previous_version_is_still_read_and_restored_in_place()
    {
        // 改用通用實作之前保存的 readerWindow 區段：只有這五個欄位，以設定檔的命名方式保存
        const string Previous = """{ "left": 120, "top": 100, "width": 900, "height": 700, "isMaximized": true }""";
        WindowPlacement legacy = JsonSerializer.Deserialize<WindowPlacement>(Previous, SettingsFileNaming)!;
        _settings.Write("readerWindow", legacy);
        var memory = new WindowPlacementMemory(_settings);

        WindowTarget? target = memory.Opening(new FakeWindow(), WindowKinds.Reader, Single, Primary100, Limits);

        Assert.Equal(new WindowTarget(120, 100, 900, 700, IsMaximized: true), target);
    }

    [Fact]
    public void A_reader_window_position_saved_by_the_previous_version_at_a_system_scale_lands_on_the_same_pixels()
    {
        // 之前的版本以系統縮放換算位置、以與縮放無關的單位保存大小：在 150% 的系統上 (120, 100) 是 (180, 150) 像素
        _settings.Write("readerWindow", new WindowPlacement { Left = 120, Top = 100, Width = 900, Height = 700 });
        DisplayScreen primary150 = Primary100 with { Bounds = new PixelRect(0, 0, 2880, 1620), WorkArea = new PixelRect(0, 0, 2880, 1560), Scale = 1.5 };
        var layout = new DisplayLayout([primary150], positionScale: 1.5);
        var memory = new WindowPlacementMemory(_settings);
        var window = new FakeWindow();

        WindowTarget? target = memory.Opening(window, WindowKinds.Reader, layout, primary150, Limits);
        memory.Closed(window, new WindowSnapshot(new PixelRect(180, 150, 1350, 1050), 1.5, IsMaximized: false), layout);

        Assert.Equal(new WindowTarget(180, 150, 900, 700, IsMaximized: false), target);
        Assert.Equal(
            new WindowPlacement { Left = 120, Top = 100, Width = 900, Height = 700 },
            _settings.Read<WindowPlacement?>("readerWindow", null));
    }

    private static WindowSnapshot At(double left, double top, double width, double height, bool maximized = false) =>
        new(new PixelRect(left, top, width, height), 1, maximized);

    private sealed class FakeWindow : IPlacedWindow
    {
        public WindowSnapshot? Snapshot { get; set; }
    }
}
