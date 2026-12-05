using MailDesk.Core.Settings;

namespace MailDesk.Presentation.Sending;

/// <summary>
/// 寄送的偏好，保存在設定的 <see cref="SectionName"/> 區段（<c>sending.undoSeconds</c>）。
/// 設定檔中缺少、無法辨識或不在可選值之中的送出前倒數都退回預設的 5 秒。
/// </summary>
public sealed record SendingPreferences
{
    public const string SectionName = "sending";

    /// <summary>預設的送出前倒數（秒）。</summary>
    public const int DefaultUndoSeconds = 5;

    public static SendingPreferences Default { get; } = new();

    /// <summary>送出前倒數可以選的秒數；0 表示不倒數，凍結之後直接待送出。</summary>
    public static IReadOnlyList<int> UndoChoices { get; } = [0, 5, 10, 20, 30];

    /// <summary>設定檔中的送出前倒數（秒）；讀取時以 <see cref="EffectiveUndoSeconds"/> 為準。</summary>
    public int UndoSeconds { get; init; } = DefaultUndoSeconds;

    /// <summary>實際使用的送出前倒數：不在可選值之中時是預設值。</summary>
    public int EffectiveUndoSeconds => UndoChoices.Contains(UndoSeconds) ? UndoSeconds : DefaultUndoSeconds;

    /// <summary>讀取寄送的偏好；區段不存在或無法還原時是預設值。</summary>
    public static SendingPreferences Read(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Read(SectionName, Default) ?? Default;
    }

    /// <summary>保存送出前倒數。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="undoSeconds"/> 不是 <see cref="UndoChoices"/> 之一。</exception>
    public static void WriteUndoSeconds(ISettingsStore settings, int undoSeconds)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!UndoChoices.Contains(undoSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(undoSeconds), undoSeconds, "The countdown before sending must be 0, 5, 10, 20 or 30 seconds.");
        }

        settings.Write(SectionName, Read(settings) with { UndoSeconds = undoSeconds });
    }
}
