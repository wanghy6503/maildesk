namespace MailDesk.ProtocolTesting.Smtp;

/// <summary>
/// <see cref="ScriptedSmtpServer"/> 在 EHLO 回覆中宣告的擴充。只支援純文字連線，不宣告 STARTTLS 與 CHUNKING。
/// </summary>
public sealed record SmtpServerOptions
{
    /// <summary>宣告 <c>SIZE</c> 與其上限；<see langword="null"/> 表示不宣告。</summary>
    public long? MaxSize { get; init; } = 10 * 1024 * 1024;

    public bool EightBitMime { get; init; } = true;

    public bool Pipelining { get; init; } = true;

    /// <summary>宣告的 AUTH 機制，可用 PLAIN、LOGIN、XOAUTH2；空的清單表示不宣告 AUTH。</summary>
    public IReadOnlyList<string> AuthMechanisms { get; init; } = ["PLAIN", "LOGIN", "XOAUTH2"];
}
