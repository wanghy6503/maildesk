namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 內文部分的結構讓解析超過時間上限。結果由內容決定、重試也一樣，所以與其他失敗不同，這個結果可以快取。
/// </summary>
internal sealed class ContentTooComplexException : Exception
{
    public ContentTooComplexException()
        : base("The body part could not be parsed within the time limit.")
    {
    }

    public ContentTooComplexException(string message)
        : base(message)
    {
    }

    public ContentTooComplexException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
