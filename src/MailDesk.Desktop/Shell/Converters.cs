using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;

namespace MailDesk.Desktop.Shell;

/// <summary>數量大於零。</summary>
internal sealed class HasItemsConverter : IValueConverter
{
    public static HasItemsConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is int count && count > 0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>數量大於零時顯示。</summary>
internal sealed class HasItemsVisibilityConverter : IValueConverter
{
    public static HasItemsVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int count && count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>帳號識別色的索引；沒有帳號資訊時退回第一個顏色，避免超出允許的範圍。</summary>
internal sealed class IdentityColorConverter : IValueConverter
{
    public static IdentityColorConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index && index >= 1 && index <= 8 ? index : 1;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>有值時顯示。</summary>
internal sealed class PresenceVisibilityConverter : IValueConverter
{
    public static PresenceVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>帳號同步狀態的圖示；沒有要讓使用者注意的事時不顯示圖示。</summary>
internal sealed class AccountStatusIconConverter : IValueConverter
{
    public static AccountStatusIconConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        AccountStatusIcon.Syncing => "ArrowSync24",
        AccountStatusIcon.Offline => "PlugDisconnected24",
        AccountStatusIcon.Disabled => "PauseCircle24",
        AccountStatusIcon.NeedsAttention => "Warning24",
        _ => string.Empty,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>由地址算出的頭像識別色。</summary>
internal sealed class AvatarIdentityConverter : IValueConverter
{
    public static AvatarIdentityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Avatar.IdentityFor(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>跨帳號檢視、資料夾與標籤對應的符號名稱。</summary>
internal sealed class MailIconConverter : IValueConverter
{
    public static MailIconConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        // Gmail 的收件匣、草稿、寄件備份是有角色的標籤，依角色顯示；只有一般的標籤顯示標籤圖示
        FolderNodeViewModel { IsLabel: true, Role: FolderRole.General } => "Tag24",
        FolderNodeViewModel folder => Convert(folder.Role, targetType, parameter, culture),
        MailboxViewKind kind => kind switch
        {
            MailboxViewKind.UnifiedInbox => "Mail24",
            MailboxViewKind.Starred => "Star24",
            MailboxViewKind.Drafts => "Drafts24",
            MailboxViewKind.Sent => "Send24",
            MailboxViewKind.Snoozed => "Clock24",
            MailboxViewKind.Reminders => "AlertOn24",
            _ => "MailMultiple24",
        },
        FolderRole role => role switch
        {
            FolderRole.Inbox => "Mail24",
            FolderRole.Sent => "Send24",
            FolderRole.Drafts => "Drafts24",
            FolderRole.Trash => "Delete24",
            FolderRole.Archive => "Archive24",
            FolderRole.Junk => "Prohibited24",
            _ => "Folder24",
        },
        _ => "Folder24",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
