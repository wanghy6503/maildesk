namespace MailDesk.Core.Mailbox;

// 識別碼以 64 位元整數保存：本機儲存以資料列的整數鍵識別實體，全文索引的 rowid 也直接使用郵件的識別碼。
// 各自是不同的型別，避免把資料夾的識別碼當成討論串的識別碼傳遞。

/// <summary>帳號的穩定識別碼。</summary>
public readonly record struct AccountId(long Value);

/// <summary>資料夾或標籤的穩定識別碼；標籤與資料夾共用同一組識別碼。</summary>
public readonly record struct FolderId(long Value);

/// <summary>討論串的穩定識別碼。清單、選取與命令都以它指稱討論串，不以列的位置指稱。</summary>
public readonly record struct ThreadId(long Value);

/// <summary>郵件的穩定識別碼；搬移或加標籤不會改變它。</summary>
public readonly record struct MessageId(long Value);
