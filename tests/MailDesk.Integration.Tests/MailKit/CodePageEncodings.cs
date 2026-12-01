using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// .NET 內建的編碼只有 UTF-8、UTF-16、ASCII、Latin-1 等；Big5 與 GB18030 必須登錄 <see cref="CodePagesEncodingProvider"/>。
/// 登錄是整個行程共用且無法撤銷的設定，而 MimeKit 在第一次用到字元集時就決定了自己能用哪些編碼。
/// 因此在任何測試執行之前，先在獨立的 <see cref="AssemblyLoadContext"/> 載入另一份 MimeKit，記錄「尚未登錄」與
/// 「第一次使用之後才登錄」時的行為，再為整個測試行程登錄；預設內容中的 MimeKit 此時尚未用過任何字元集。
/// </summary>
internal static class CodePageEncodings
{
    /// <summary>以 Big5 編碼的「測試繁體中文」，不經過全域登錄取得編碼器。</summary>
    public static readonly byte[] Big5Sample = CodePagesEncodingProvider.Instance.GetEncoding("big5")!.GetBytes("測試繁體中文");

    /// <summary>尚未登錄時，<c>TextPart.SetText("big5", …)</c> 擲出的例外。</summary>
    public static Exception? SetTextBeforeRegistration { get; private set; }

    /// <summary>尚未登錄時，宣告 charset=big5 的文字部分以 <c>TextPart.Text</c> 讀出的結果。</summary>
    public static string? TextBeforeRegistration { get; private set; }

    /// <summary>同一份 MimeKit 用過字元集之後才登錄，<c>TextPart.SetText("big5", …)</c> 擲出的例外。</summary>
    public static Exception? SetTextAfterLateRegistration { get; private set; }

    [ModuleInitializer]
    internal static void RecordDefaultBehaviourThenRegister()
    {
        var isolated = new AssemblyLoadContext("mimekit-without-code-pages", isCollectible: true);
        try
        {
            Assembly mimeKit = isolated.LoadFromAssemblyPath(typeof(MimeMessage).Assembly.Location);
            Type textPart = mimeKit.GetType("MimeKit.TextPart", throwOnError: true)!;
            Type mimeContent = mimeKit.GetType("MimeKit.MimeContent", throwOnError: true)!;
            Type contentEncoding = mimeKit.GetType("MimeKit.ContentEncoding", throwOnError: true)!;

            SetTextBeforeRegistration = TrySetBig5Text(textPart);
            object part = Activator.CreateInstance(textPart, "plain")!;
            object content = Activator.CreateInstance(mimeContent, new MemoryStream(Big5Sample), Enum.ToObject(contentEncoding, 0))!;
            textPart.GetProperty("Content")!.SetValue(part, content);
            object contentType = textPart.GetProperty("ContentType")!.GetValue(part)!;
            contentType.GetType().GetProperty("Charset")!.SetValue(contentType, "big5");
            TextBeforeRegistration = (string?)textPart.GetProperty("Text")!.GetValue(part);

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            SetTextAfterLateRegistration = TrySetBig5Text(textPart);
        }
        finally
        {
            // 記錄失敗也要登錄，其他測試才不會受到影響；重複登錄同一個提供者不會有作用
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            isolated.Unload();
        }
    }

    private static Exception? TrySetBig5Text(Type textPart)
    {
        object part = Activator.CreateInstance(textPart, "plain")!;
        try
        {
            textPart.GetMethod("SetText", [typeof(string), typeof(string)])!.Invoke(part, ["big5", "測試"]);
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException;
        }
    }
}
