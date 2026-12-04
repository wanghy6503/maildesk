namespace MailDesk.Core.Reading;

/// <summary>
/// 系統依副檔名決定如何開啟檔案，所以危險與否也以副檔名判斷：可執行檔、指令碼、捷徑、安裝套件、
/// 磁碟映像與含巨集的 Office 文件。這個檔案只含這張表。
/// </summary>
internal static class DangerousFileTypes
{
    /// <summary>副檔名（小寫，含點）。</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.Ordinal)
    {
        // 可執行檔與組件
        ".exe", ".com", ".scr", ".pif", ".cpl", ".dll", ".ocx", ".sys", ".drv", ".efi",
        ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller",

        // 批次檔與命令稿
        ".bat", ".cmd", ".btm", ".ps1", ".ps1xml", ".ps2", ".psc1", ".psc2", ".psd1", ".psm1",
        ".vb", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".wsc", ".sct", ".hta", ".jar",
        ".py", ".pyw", ".pyc", ".pyo", ".rb", ".pl", ".php", ".sh", ".bash", ".ahk", ".scpt",

        // 捷徑與可以帶出命令的設定檔
        ".lnk", ".url", ".website", ".scf", ".inf", ".reg", ".job", ".application", ".gadget",
        ".library-ms", ".search-ms", ".settingcontent-ms", ".cdxml", ".theme", ".desktop",

        // 安裝套件
        ".msi", ".msp", ".mst", ".msc", ".cab", ".apk", ".deb", ".rpm", ".pkg", ".dmg", ".run",

        // 磁碟映像（掛載後其中的內容不再帶有來源標記）
        ".iso", ".img", ".vhd", ".vhdx", ".udf",

        // 可以帶巨集的 Office 文件與範本
        ".docm", ".dotm", ".xlm", ".xlsm", ".xltm", ".xlam", ".xla", ".xll",
        ".pptm", ".potm", ".ppam", ".ppsm", ".sldm", ".accdb", ".accde", ".accdr", ".mdb", ".mde",
        ".doc", ".dot", ".xls", ".xlt", ".ppt", ".pot", ".pps",

        // 說明檔與其他可以執行程式碼的格式
        ".chm", ".hlp", ".its", ".mad", ".maf", ".mag", ".mam", ".maq", ".mar", ".mas", ".mat",
        ".mau", ".mav", ".maw", ".mda", ".mdt", ".mdw", ".mdz", ".ops", ".prf", ".prg", ".shb",
        ".shs", ".vsmacros", ".vsw", ".ws", ".xnk",
    };
}
