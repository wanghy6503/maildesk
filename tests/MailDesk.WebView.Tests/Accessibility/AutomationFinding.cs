namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>稽核自動化樹時找到的一個問題：哪個畫面、違反哪一條規則、在樹上的哪個位置、問題是什麼。</summary>
internal sealed record AutomationFinding(string Screen, AuditRule Rule, string Path, string Detail)
{
    public override string ToString() => $"{Screen} [{Rule}] {Path}: {Detail}";
}
