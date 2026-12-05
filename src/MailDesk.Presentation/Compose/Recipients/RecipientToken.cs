using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Compose.Recipients;

/// <summary>收件者、副本、密件副本三個欄位。</summary>
public enum RecipientFieldKind
{
    To,
    Cc,
    Bcc,
}

/// <summary>欄位內容改變的來源。</summary>
public enum RecipientChangeSource
{
    /// <summary>使用者的輸入、貼上、刪除、編輯或拖曳；會讓草稿成為已修改。</summary>
    User,

    /// <summary>程式設定，例如開啟草稿時載入、回覆與全部回覆互轉；不讓草稿成為已修改。</summary>
    Program,
}

/// <summary>位址標記的問題；寄送前的檢查依同樣的規則阻擋。</summary>
public enum RecipientTokenProblem
{
    None,

    /// <summary>格式不合法，或輸入的片段無法解析。</summary>
    Invalid,

    /// <summary>格式合法，但本機部分有非 ASCII 字元，這個應用程式不支援寄給國際化位址。</summary>
    Unsupported,
}

/// <summary>欄位內容改變的通知。</summary>
/// <param name="field">改變的欄位。</param>
/// <param name="source">改變的來源；<see cref="RecipientChangeSource.User"/> 時草稿成為已修改。</param>
public sealed class RecipientsChangedEventArgs(RecipientFieldKind field, RecipientChangeSource source) : EventArgs
{
    public RecipientFieldKind Field { get; } = field;

    public RecipientChangeSource Source { get; } = source;
}

/// <summary>
/// 欄位中的一個位址標記。位址與名稱建立後不變（編輯是移除後重新加入）；選取狀態由所屬的欄位管理。
/// </summary>
public sealed class RecipientToken : ObservableObject
{
    private bool _isSelected;

    internal RecipientToken(string? displayName, string address, bool isValid)
    {
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        Address = address.Trim();
        Problem = !isValid ? RecipientTokenProblem.Invalid
            : !AddressValidation.HasAsciiLocalPart(Address) ? RecipientTokenProblem.Unsupported
            : RecipientTokenProblem.None;
    }

    /// <summary>名稱；沒有時為 <see langword="null"/>。</summary>
    public string? DisplayName { get; }

    /// <summary>位址；不合法的標記是使用者輸入的原文，讓使用者看得到並修改它。</summary>
    public string Address { get; }

    /// <summary>標記的問題；不是 <see cref="RecipientTokenProblem.None"/> 時以錯誤樣式顯示，寄送時阻擋。</summary>
    public RecipientTokenProblem Problem { get; }

    /// <summary>標記上顯示的文字：名稱，沒有名稱時是位址。</summary>
    public string ShownText => DisplayName ?? Address;

    /// <summary>是否被選取；鍵盤的刪除與複製作用在選取的標記上。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// <summary>草稿保存的位址；不合法的標記也保存原文。</summary>
    public EmailAddress ToEmailAddress() => new(DisplayName, Address);

    internal static RecipientToken From(EmailAddress address) =>
        new(address.DisplayName, address.Address, AddressValidation.IsValid(address.Address.Trim()));

    internal static RecipientToken From(AddressToken token) => new(token.DisplayName, token.Address, token.IsValid);

    internal bool SameAddress(string address) => string.Equals(Address, address.Trim(), StringComparison.OrdinalIgnoreCase);
}
