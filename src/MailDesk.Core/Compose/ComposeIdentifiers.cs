namespace MailDesk.Core.Compose;

// 撰寫相關實體的識別碼，與郵件、討論串的識別碼一樣以 64 位元整數保存，各自是不同的型別。

/// <summary>寄件身分的穩定識別碼。</summary>
public readonly record struct IdentityId(long Value);

/// <summary>草稿的穩定識別碼；草稿的本機草稿郵件另有自己的郵件識別碼。</summary>
public readonly record struct DraftId(long Value);

/// <summary>簽名的穩定識別碼。</summary>
public readonly record struct SignatureId(long Value);

/// <summary>範本的穩定識別碼。</summary>
public readonly record struct TemplateId(long Value);
