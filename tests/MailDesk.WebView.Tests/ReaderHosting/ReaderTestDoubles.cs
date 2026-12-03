using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows;
using MailDesk.Core.Settings;
using MailDesk.Desktop.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>記錄每個要求顯示的確認對話框，由測試決定何時以什麼結果關閉；不在桌面上顯示任何東西。</summary>
internal sealed class RecordingConfirmationPresenter : IConfirmationPresenter
{
    public List<(ConfirmationDialog Dialog, TaskCompletionSource<ConfirmationResult> Result)> Shown { get; } = [];

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog)
    {
        var result = new TaskCompletionSource<ConfirmationResult>();
        Shown.Add((dialog, result));
        return result.Task;
    }
}

/// <summary>記錄要求開啟的網址，不開啟任何瀏覽器。</summary>
internal sealed class RecordingOpener : IExternalLinkOpener
{
    public List<Uri> Opened { get; } = [];

    public bool TryOpen(Uri address)
    {
        Opened.Add(address);
        return true;
    }
}

/// <summary>記錄要求放進剪貼簿的文字，不碰使用者的剪貼簿。</summary>
internal sealed class RecordingClipboard : ITextClipboard
{
    public List<string> Texts { get; } = [];

    public bool TrySetText(string text)
    {
        Texts.Add(text);
        return true;
    }
}

/// <summary>記錄要求顯示的右鍵選單，並依測試的選擇回傳一個項目；不在桌面上開啟任何選單。</summary>
internal sealed class RecordingContextMenu : IReaderContextMenu
{
    public List<(Point Position, IReadOnlyList<ReaderMenuItem> Items)> Shown { get; } = [];

    /// <summary>決定選擇哪一個項目；沒有設定時不選擇。</summary>
    public Func<IReadOnlyList<ReaderMenuItem>, ReaderMenuItem?> Choose { get; set; } = _ => null;

    public Task<ReaderMenuItem?> ShowAsync(FrameworkElement target, Point position, IReadOnlyList<ReaderMenuItem> items)
    {
        Shown.Add((position, items));
        return Task.FromResult(Choose(items));
    }
}

/// <summary>記憶體中的設定儲存，以 JSON 來回轉換。</summary>
internal sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly ConcurrentDictionary<string, string> _sections = new(StringComparer.Ordinal);

    public SettingsRecovery? Recovery => null;

    public T Read<T>(string section, T defaultValue) =>
        _sections.TryGetValue(section, out string? json) ? JsonSerializer.Deserialize<T>(json)! : defaultValue;

    public void Write<T>(string section, T value) => _sections[section] = JsonSerializer.Serialize(value);
}
