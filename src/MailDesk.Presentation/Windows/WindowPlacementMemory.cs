using MailDesk.Core.Settings;
using MailDesk.Presentation.Shell;

namespace MailDesk.Presentation.Windows;

/// <summary>位置由 <see cref="WindowPlacementMemory"/> 記憶的一個視窗：外觀層實作。</summary>
public interface IPlacedWindow
{
    /// <summary>視窗目前在螢幕上的樣子；還沒有顯示或已經關閉時為 <see langword="null"/>。</summary>
    WindowSnapshot? Snapshot { get; }
}

/// <summary>
/// 主視窗以外的視窗依類型記憶位置：同類視窗共用一組大小與最大化狀態，位置是最後關閉的那一個；
/// 同類視窗已經開著時，新開的相對於最後開啟的那一個錯開。整個應用程式一個，所有視窗共用。
/// </summary>
/// <remarks>只能在介面執行緒上使用。設定區段見 <see cref="WindowKinds.SectionFor"/>。</remarks>
public sealed class WindowPlacementMemory
{
    private readonly ISettingsStore _settings;
    private readonly Dictionary<IPlacedWindow, string> _kinds = new(ReferenceEqualityComparer.Instance);

    // 每一類開著的視窗，依開啟的先後排列
    private readonly Dictionary<string, List<IPlacedWindow>> _open = new(StringComparer.Ordinal);

    public WindowPlacementMemory(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>
    /// 一個視窗要開啟了：登記它，並決定它的位置。同類視窗已經開著時，相對於最後開啟、仍然開著而且顯示中的那一個錯開；
    /// 否則以這類視窗保存的位置還原。還沒有保存過、也沒有同類視窗開著時回傳 <see langword="null"/>，由作業系統（或呼叫端預設的置中）決定。
    /// </summary>
    /// <param name="window">要開啟的視窗；同一個視窗只登記一次。</param>
    /// <param name="kind">視窗類型（<see cref="WindowKinds"/>）。</param>
    /// <param name="layout">目前的螢幕配置。</param>
    /// <param name="fallback">位置抓不到時置中的螢幕：主視窗所在的螢幕，主視窗隱藏時為主要螢幕。</param>
    /// <param name="limits">視窗的尺寸限制。</param>
    /// <exception cref="InvalidOperationException">這個視窗已經登記過。</exception>
    public WindowTarget? Opening(IPlacedWindow window, string kind, DisplayLayout layout, DisplayScreen fallback, WindowSizeLimits limits)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(limits);
        string section = WindowKinds.SectionFor(kind);
        if (!_kinds.TryAdd(window, kind))
        {
            throw new InvalidOperationException("The window is already registered.");
        }

        if (!_open.TryGetValue(kind, out List<IPlacedWindow>? open))
        {
            open = [];
            _open[kind] = open;
        }

        WindowSnapshot? lastOpened = null;
        for (int index = open.Count - 1; index >= 0 && lastOpened is null; index--)
        {
            lastOpened = open[index].Snapshot;
        }

        open.Add(window);
        WindowPlacement saved = _settings.Read(section, new WindowPlacement());
        return lastOpened is not null
            ? WindowLayoutRules.Cascade(lastOpened, saved, layout, fallback, limits)
            : WindowLayoutRules.Restore(saved, layout, fallback, limits);
    }

    /// <summary>
    /// 一個視窗關閉了：不再登記它，並把它關閉當時的位置保存為這類視窗的位置。沒有登記過的視窗不做任何事。
    /// </summary>
    /// <param name="window">關閉的視窗。</param>
    /// <param name="lastSeen">視窗關閉當時的樣子；取不到時為 <see langword="null"/>，保存的位置不變。</param>
    /// <param name="layout">目前的螢幕配置，用來換算保存的位置。</param>
    public void Closed(IPlacedWindow window, WindowSnapshot? lastSeen, DisplayLayout layout)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(layout);
        if (!_kinds.Remove(window, out string? kind))
        {
            return;
        }

        _open[kind].Remove(window);
        if (lastSeen is not null)
        {
            _settings.Write(WindowKinds.SectionFor(kind), WindowLayoutRules.Capture(lastSeen, layout));
        }
    }

    /// <summary>目前開著的 <paramref name="kind"/> 類視窗，依開啟的先後排列。</summary>
    public IReadOnlyList<IPlacedWindow> OpenWindows(string kind) =>
        _open.TryGetValue(kind, out List<IPlacedWindow>? open) ? [.. open] : [];

    /// <summary>目前開著的所有視窗。</summary>
    public IReadOnlyCollection<IPlacedWindow> AllOpenWindows => [.. _kinds.Keys];
}
