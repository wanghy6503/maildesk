using System.Text.Json.Serialization;
using MailDesk.Presentation.Settings;

namespace MailDesk.Presentation.Tray;

/// <summary>關閉主視窗時的行為。</summary>
[JsonConverter(typeof(PreferenceEnumConverter<CloseMainWindowBehaviour>))]
public enum CloseMainWindowBehaviour
{
    /// <summary>主視窗隱藏，應用程式留在系統匣繼續同步、寄送、排程與通知。預設值。</summary>
    MinimiseToTray,

    /// <summary>關閉主視窗就結束整個應用程式。</summary>
    Exit,
}

/// <summary>工作列徽章與系統匣提示文字使用的未讀計數定義。</summary>
[JsonConverter(typeof(PreferenceEnumConverter<UnreadBadgeSource>))]
public enum UnreadBadgeSource
{
    /// <summary>所有帳號收件匣的未讀郵件，與資料夾窗格中統一收件匣的未讀數相同。預設值。</summary>
    InboxUnread,

    /// <summary>不顯示徽章，提示文字也不帶數字。</summary>
    None,
}

/// <summary>
/// 系統匣與工作列的偏好，保存在設定的 <see cref="SectionName"/> 區段。每個列舉的預設成員（數值 0）就是預設值，
/// 設定檔中缺少或無法辨識的項目都退回它。
/// </summary>
public sealed record TrayPreferences
{
    public const string SectionName = "tray";

    public static TrayPreferences Default { get; } = new();

    /// <summary>系統匣是否顯示圖示；預設顯示。</summary>
    public bool ShowIcon { get; init; } = true;

    /// <summary>關閉主視窗時的行為。</summary>
    public CloseMainWindowBehaviour CloseMainWindow { get; init; }

    /// <summary>徽章與提示文字的未讀計數定義。</summary>
    public UnreadBadgeSource BadgeCount { get; init; }

    /// <summary>「MailDesk 仍在執行」的說明是否已經顯示過；只在第一次縮到系統匣時說明一次。</summary>
    public bool RunningInTrayNoticeShown { get; init; }
}
