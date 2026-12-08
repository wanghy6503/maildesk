using Microsoft.Win32;

namespace MailDesk.Desktop.Integration;

/// <summary><see cref="IUserRegistry"/> 的實作：<c>HKEY_CURRENT_USER</c> 之下、以 <see cref="Root"/> 為根位置的登錄。</summary>
public sealed class WindowsUserRegistry : IUserRegistry
{
    /// <summary>測試的根位置都在這個鍵之下；測試以外的程式碼只使用 <c>HKEY_CURRENT_USER</c> 本身。</summary>
    public const string TestRootPrefix = @"Software\MailDesk.Tests\";

    /// <summary>
    /// 端對端測試以這個環境變數把整個程序的登錄讀寫導到測試的根位置。值必須在 <see cref="TestRootPrefix"/> 之下，
    /// 否則忽略：環境變數不能把寫入導到使用者登錄中的其他位置。
    /// </summary>
    public const string TestRootVariable = "MAILDESK_TEST_REGISTRY_ROOT";

    /// <param name="root">
    /// 根位置，相對於 <c>HKEY_CURRENT_USER</c>；空字串是 <c>HKEY_CURRENT_USER</c> 本身。
    /// </param>
    public WindowsUserRegistry(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        Root = root.Trim('\\');
    }

    /// <summary>根位置，相對於 <c>HKEY_CURRENT_USER</c>；空字串是 <c>HKEY_CURRENT_USER</c> 本身。</summary>
    public string Root { get; }

    /// <summary>
    /// 這個程序使用的登錄：<c>HKEY_CURRENT_USER</c> 本身；設定了 <see cref="TestRootVariable"/> 而且值在 <see cref="TestRootPrefix"/>
    /// 之下時改用該位置。
    /// </summary>
    public static WindowsUserRegistry ForProcess()
    {
        string? testRoot = Environment.GetEnvironmentVariable(TestRootVariable)?.Trim('\\');
        bool isTestRoot = testRoot is not null
            && testRoot.Length > TestRootPrefix.Length
            && testRoot.StartsWith(TestRootPrefix, StringComparison.OrdinalIgnoreCase)
            && !testRoot.Contains(@"\\", StringComparison.Ordinal);
        return new WindowsUserRegistry(isTestRoot ? testRoot! : string.Empty);
    }

    public bool KeyExists(string path)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path));
        return key is not null;
    }

    public void CreateKey(string path)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(Full(path), writable: false);
    }

    public string? GetString(string path, string? name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path));
        return key?.GetValue(name ?? string.Empty, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public IReadOnlyList<byte>? GetBinary(string path, string? name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path));
        return key?.GetValue(name ?? string.Empty, null) as byte[];
    }

    public void SetString(string path, string? name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(Full(path), writable: true);
        key.SetValue(name ?? string.Empty, value, RegistryValueKind.String);
    }

    public IReadOnlyList<string> GetValueNames(string path)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path));
        return key?.GetValueNames() ?? [];
    }

    public IReadOnlyList<string> GetSubKeyNames(string path)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path));
        return key?.GetSubKeyNames() ?? [];
    }

    public void DeleteValue(string path, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Full(path), writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void DeleteTree(string path) => Registry.CurrentUser.DeleteSubKeyTree(Full(path), throwOnMissingSubKey: false);

    /// <summary>
    /// 根位置加上相對路徑。空白的路徑會指向根位置本身（產品中就是整個 <c>HKEY_CURRENT_USER</c>），一律拒絕。
    /// </summary>
    private string Full(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string relative = path.Trim('\\');
        ArgumentException.ThrowIfNullOrWhiteSpace(relative, nameof(path));
        return Root.Length == 0 ? relative : Root + "\\" + relative;
    }
}
