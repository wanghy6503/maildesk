namespace MailDesk.ProtocolTesting.Proxy;

/// <summary>代理要解讀的協定：決定如何切分命令、literal 與回覆。</summary>
public enum ProxyProtocol
{
    Imap,
    Smtp,
}
