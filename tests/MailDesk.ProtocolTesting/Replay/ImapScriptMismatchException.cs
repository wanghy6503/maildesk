namespace MailDesk.ProtocolTesting.Replay;

/// <summary>用戶端送出的內容與重播腳本不一致；訊息包含腳本行號、預期內容與實際內容。</summary>
public sealed class ImapScriptMismatchException : Exception
{
    private const int MaxActualLength = 500;

    public ImapScriptMismatchException()
    {
        Expected = string.Empty;
        Actual = string.Empty;
    }

    public ImapScriptMismatchException(string message)
        : base(message)
    {
        Expected = string.Empty;
        Actual = string.Empty;
    }

    public ImapScriptMismatchException(string message, Exception innerException)
        : base(message, innerException)
    {
        Expected = string.Empty;
        Actual = string.Empty;
    }

    internal ImapScriptMismatchException(int lineNumber, string expected, string actual)
        : base(BuildMessage(lineNumber, expected, actual, Environment.NewLine))
    {
        LineNumber = lineNumber;
        Expected = expected;
        Actual = actual;
        SingleLineMessage = BuildMessage(lineNumber, expected, actual, " ");
    }

    /// <summary>腳本中不一致的那一行的行號，從 1 起算。</summary>
    public int LineNumber { get; }

    public string Expected { get; }

    public string Actual { get; }

    /// <summary>適合放進協定回應的單行訊息。</summary>
    internal string SingleLineMessage { get; } = string.Empty;

    private static string BuildMessage(int lineNumber, string expected, string actual, string separator)
    {
        string shown = actual.Length > MaxActualLength ? actual[..MaxActualLength] + "..." : actual;
        if (separator != Environment.NewLine)
        {
            shown = shown.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        }

        return $"Script mismatch at line {lineNumber}.{separator}Expected: {expected}{separator}Actual:   {shown}";
    }
}
