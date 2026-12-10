using MailDesk.Core.Integration;
using MailDesk.Desktop.Integration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 預設郵件程式的偵測讀取使用者的選擇：較新的 Windows 以 <c>UserChoiceLatest\ProgId</c> 為準（原本的 <c>UserChoice</c> 可能還留著舊的選擇），
/// 沒有它時讀 <c>UserChoice</c>。以記憶體中的登錄驗證，不讀寫這台電腦的登錄；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class DefaultMailProgramChoiceTests
{
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";
    private const string Profile = @"C:\Users\someone\AppData\Local\MailDesk";

    private readonly MemoryRegistry _registry = new();

    [Fact]
    public void The_latest_user_choice_wins_over_the_older_one()
    {
        DefaultMailProgram program = Registered();
        _registry.SetString(DefaultMailProgram.UserChoiceKey, "ProgId", "Other.Mail.mailto");
        _registry.SetString(DefaultMailProgram.UserChoiceLatestKey, "ProgId", "MailDesk.mailto");
        Assert.Equal(DefaultMailProgramState.Default, program.GetStatus().State);

        _registry.SetString(DefaultMailProgram.UserChoiceKey, "ProgId", "MailDesk.mailto");
        _registry.SetString(DefaultMailProgram.UserChoiceLatestKey, "ProgId", "Other.Mail.mailto");
        Assert.Equal(DefaultMailProgramState.RegisteredNotDefault, program.GetStatus().State);
    }

    [Fact]
    public void Without_a_latest_user_choice_the_older_one_decides()
    {
        DefaultMailProgram program = Registered();
        _registry.SetString(DefaultMailProgram.UserChoiceKey, "ProgId", "MailDesk.mailto");
        Assert.Equal(DefaultMailProgramState.Default, program.GetStatus().State);

        // 較新的位置存在但沒有值時也一樣
        _registry.SetString(DefaultMailProgram.UserChoiceLatestKey, "ProgId", string.Empty);
        Assert.Equal(DefaultMailProgramState.Default, program.GetStatus().State);
    }

    [Fact]
    public void Detecting_the_choice_only_reads_the_user_choice()
    {
        DefaultMailProgram program = Registered();
        Dictionary<(string Path, string Name), string> before = new(_registry.Values);

        program.GetStatus();

        Assert.Equal(before, _registry.Values);
        Assert.DoesNotContain(_registry.Values.Keys, key => key.Path.Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.Contains((DefaultMailProgram.UserChoiceLatestKey, "ProgId"), _registry.Reads);
        Assert.Contains((DefaultMailProgram.UserChoiceKey, "ProgId"), _registry.Reads);
    }

    private DefaultMailProgram Registered()
    {
        var program = new DefaultMailProgram(_registry, new AppIdentity(Executable, Profile, Profile), _ => true, NullLogger<DefaultMailProgram>.Instance);
        Assert.True(program.Register());
        return program;
    }

    /// <summary>記憶體中的登錄：只記字串值與讀取過的位置，鍵不分大小寫。</summary>
    private sealed class MemoryRegistry : IUserRegistry
    {
        public Dictionary<(string Path, string Name), string> Values { get; } = new(new KeyComparer());

        public List<(string Path, string? Name)> Reads { get; } = [];

        public bool KeyExists(string path) => Values.Keys.Any(key => string.Equals(key.Path, path, StringComparison.OrdinalIgnoreCase));

        public void CreateKey(string path)
        {
        }

        public string? GetString(string path, string? name)
        {
            Reads.Add((path, name));
            return Values.GetValueOrDefault((path, name ?? string.Empty));
        }

        public IReadOnlyList<byte>? GetBinary(string path, string? name) => null;

        public void SetString(string path, string? name, string value) => Values[(path, name ?? string.Empty)] = value;

        public IReadOnlyList<string> GetValueNames(string path) =>
            [.. Values.Keys.Where(key => string.Equals(key.Path, path, StringComparison.OrdinalIgnoreCase)).Select(key => key.Name)];

        public IReadOnlyList<string> GetSubKeyNames(string path) => [];

        public void DeleteValue(string path, string name) => Values.Remove((path, name));

        public void DeleteTree(string path)
        {
            foreach ((string Path, string Name) key in Values.Keys.Where(key => key.Path.StartsWith(path, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Values.Remove(key);
            }
        }

        private sealed class KeyComparer : IEqualityComparer<(string Path, string Name)>
        {
            public bool Equals((string Path, string Name) x, (string Path, string Name) y) =>
                string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string Path, string Name) obj) =>
                HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
        }
    }
}
