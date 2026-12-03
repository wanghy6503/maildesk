using System.Text.Json.Nodes;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Settings;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Settings;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 30, 15, 250, TimeSpan.Zero);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly RecordingLogger _logger = new();
    private readonly FixedTimeProvider _time = new(Now);

    public JsonSettingsStoreTests()
    {
        Directory.CreateDirectory(_scratch);
        _path = ProfileLayout.Resolve(_scratch).SettingsFile;
    }

    public void Dispose()
    {
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public void Settings_file_lives_at_the_root_of_the_profile()
    {
        Assert.Equal(Path.Combine(_scratch, "settings.json"), _path);
    }

    [Fact]
    public void Missing_file_and_missing_section_return_the_default_without_creating_anything()
    {
        JsonSettingsStore store = Open();

        Assert.Equal(new Sample(7, "default"), store.Read("sample", new Sample(7, "default")));
        Assert.Null(store.Recovery);
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Written_sections_round_trip_through_the_file_independently()
    {
        JsonSettingsStore store = Open();
        store.Write("first", new Sample(1, "one"));
        store.Write("second", new Sample(2, "two"));
        store.Write("first", new Sample(3, "three"));

        JsonSettingsStore reopened = Open();

        Assert.Equal(new Sample(3, "three"), reopened.Read("first", new Sample(0, "")));
        Assert.Equal(new Sample(2, "two"), reopened.Read("second", new Sample(0, "")));
        Assert.Equal(new Sample(0, "missing"), reopened.Read("third", new Sample(0, "missing")));
        Assert.Null(reopened.Recovery);
    }

    [Fact]
    public void File_is_versioned_json_with_named_sections()
    {
        Open().Write("sample", new Sample(5, "five"));

        JsonObject root = (JsonObject)JsonNode.Parse(File.ReadAllText(_path))!;

        Assert.Equal(1, (int)root["version"]!);
        Assert.Equal(5, (int)root["sections"]!["sample"]!["count"]!);
        Assert.Equal("five", (string)root["sections"]!["sample"]!["name"]!);
    }

    [Fact]
    public void Section_that_does_not_fit_its_type_returns_the_default_and_leaves_other_sections_intact()
    {
        File.WriteAllText(_path, """
            { "version": 1, "sections": {
                "broken": { "count": "not a number", "name": "x" },
                "intact": { "count": 4, "name": "four" } } }
            """);

        JsonSettingsStore store = Open();

        Assert.Equal(new Sample(0, "default"), store.Read("broken", new Sample(0, "default")));
        Assert.Equal(new Sample(4, "four"), store.Read("intact", new Sample(0, "default")));
        Assert.Null(store.Recovery);
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("broken", StringComparison.Ordinal));

        // 其他區段的寫入不會清掉無法讀取的區段，使用者的資料留著等之後的版本處理
        store.Write("intact", new Sample(5, "five"));
        Assert.Contains("not a number", File.ReadAllText(_path), StringComparison.Ordinal);
    }

    [Fact]
    public void Half_written_temporary_file_left_by_a_killed_process_does_not_affect_the_settings()
    {
        Open().Write("sample", new Sample(1, "saved"));
        File.WriteAllText(_path + ".tmp", "{ \"version\": 1, \"sections\": { \"sample\": { \"cou");

        JsonSettingsStore store = Open();

        Assert.Equal(new Sample(1, "saved"), store.Read("sample", new Sample(0, "")));
        Assert.Null(store.Recovery);

        store.Write("sample", new Sample(2, "replaced"));
        Assert.Equal(new Sample(2, "replaced"), Open().Read("sample", new Sample(0, "")));
    }

    [Fact]
    public void Write_that_fails_before_the_replacement_leaves_the_file_and_the_store_unchanged()
    {
        JsonSettingsStore store = Open();
        store.Write("sample", new Sample(1, "original"));
        string before = File.ReadAllText(_path);

        // 另一個程序以獨佔方式開著設定檔時，暫存檔寫完了也無法取代原檔
        using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Exception? failure = Record.Exception(() => store.Write("sample", new Sample(2, "lost")));
            Assert.True(failure is IOException or UnauthorizedAccessException, $"Unexpected failure: {failure}");
        }

        Assert.Equal(before, File.ReadAllText(_path));
        Assert.Equal(new Sample(1, "original"), store.Read("sample", new Sample(0, "")));
        Assert.Equal(new Sample(1, "original"), Open().Read("sample", new Sample(0, "")));
    }

    [Fact]
    public async Task Write_waits_out_another_program_briefly_holding_the_file()
    {
        JsonSettingsStore store = Open();
        store.Write("sample", new Sample(1, "original"));

        // 防毒軟體、搜尋索引或同步工具會短暫開著剛寫好的檔案，期間無法取代它。
        // 以專用的執行緒在 50 毫秒後釋放：平行執行的測試佔滿執行緒集區時，排在集區上的釋放可能晚於重試的總時間
        var hold = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var released = new TaskCompletionSource();
        var holder = new Thread(() =>
        {
            Thread.Sleep(50);
            hold.Dispose();
            released.SetResult();
        });
        holder.Start();

        store.Write("sample", new Sample(2, "saved"));
        await released.Task;

        Assert.Equal(new Sample(2, "saved"), Open().Read("sample", new Sample(0, "")));
    }

    [Fact]
    public void Write_that_cannot_create_the_temporary_file_leaves_the_file_unchanged()
    {
        JsonSettingsStore store = Open();
        store.Write("sample", new Sample(1, "original"));
        string before = File.ReadAllText(_path);
        Directory.CreateDirectory(_path + ".tmp");

        Exception? failure = Record.Exception(() => store.Write("sample", new Sample(2, "lost")));
        Assert.True(failure is IOException or UnauthorizedAccessException, $"Unexpected failure: {failure}");

        Assert.Equal(before, File.ReadAllText(_path));
        Assert.Equal(new Sample(1, "original"), store.Read("sample", new Sample(0, "")));
    }

    [Fact]
    public void Older_file_is_upgraded_one_step_and_written_back()
    {
        File.WriteAllText(_path, """{ "version": 1, "sections": { "sample": { "total": 3, "name": "n" } } }""");

        JsonSettingsStore store = Open(RenameTotalToCount);

        Assert.Equal(new Sample(3, "n"), store.Read("sample", new Sample(0, "")));
        Assert.Null(store.Recovery);
        JsonObject root = (JsonObject)JsonNode.Parse(File.ReadAllText(_path))!;
        Assert.Equal(2, (int)root["version"]!);
        Assert.Null(root["sections"]!["sample"]!["total"]);
    }

    [Fact]
    public void Upgrade_steps_run_in_order_from_the_file_version_to_the_current_version()
    {
        List<string> ran = [];
        Action<JsonObject>[] upgrades =
        [
            sections => { ran.Add("1->2"); sections["log"] = "a"; },
            sections => { ran.Add("2->3"); sections["log"] = (string)sections["log"]! + "b"; },
            sections => { ran.Add("3->4"); sections["log"] = (string)sections["log"]! + "c"; },
        ];

        File.WriteAllText(_path, """{ "version": 1, "sections": {} }""");
        Assert.Equal("abc", Open(upgrades).Read("log", ""));
        Assert.Equal(["1->2", "2->3", "3->4"], ran);

        ran.Clear();
        File.WriteAllText(_path, """{ "version": 3, "sections": { "log": "ab" } }""");
        Assert.Equal("abc", Open(upgrades).Read("log", ""));
        Assert.Equal(["3->4"], ran);

        ran.Clear();
        Assert.Equal("abc", Open(upgrades).Read("log", ""));
        Assert.Empty(ran);
        Assert.Equal(4, (int)JsonNode.Parse(File.ReadAllText(_path))!["version"]!);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"version\": 1, \"sections\": { \"sample\": ")]
    [InlineData("[1, 2]")]
    [InlineData("{ \"sections\": {} }")]
    [InlineData("{ \"version\": \"1\", \"sections\": {} }")]
    [InlineData("{ \"version\": 0, \"sections\": {} }")]
    [InlineData("{ \"version\": 1, \"sections\": [] }")]
    public void Unreadable_file_is_kept_as_a_backup_and_defaults_are_used(string content)
    {
        File.WriteAllText(_path, content);

        JsonSettingsStore store = Open();

        AssertSetAside(store, SettingsRecoveryReason.Unreadable, content);
    }

    [Fact]
    public void File_from_a_newer_version_is_kept_as_a_backup_and_defaults_are_used()
    {
        const string Content = """{ "version": 2, "sections": { "sample": { "count": 9, "name": "future" } } }""";
        File.WriteAllText(_path, Content);

        JsonSettingsStore store = Open();

        AssertSetAside(store, SettingsRecoveryReason.NewerVersion, Content);
    }

    [Fact]
    public void Backups_taken_at_the_same_moment_do_not_overwrite_each_other()
    {
        File.WriteAllText(_path, "first");
        string firstBackup = Open().Recovery!.BackupPath;
        File.WriteAllText(_path, "second");
        string secondBackup = Open().Recovery!.BackupPath;

        Assert.NotEqual(firstBackup, secondBackup);
        Assert.Equal("first", File.ReadAllText(firstBackup));
        Assert.Equal("second", File.ReadAllText(secondBackup));
    }

    [Fact]
    public async Task Concurrent_reads_and_writes_lose_nothing()
    {
        JsonSettingsStore store = Open();
        const int Writers = 8;
        const int WritesEach = 25;

        await Task.WhenAll(Enumerable.Range(0, Writers).Select(writer => Task.Run(
            () =>
            {
                for (int round = 1; round <= WritesEach; round++)
                {
                    store.Write($"section{writer}", new Sample(round, $"writer {writer}"));
                    Sample seen = store.Read($"section{writer}", new Sample(0, ""));
                    Assert.Equal(round, seen.Count);
                    _ = store.Read($"section{(writer + 1) % Writers}", new Sample(0, ""));
                }
            },
            TestContext.Current.CancellationToken)));

        JsonSettingsStore reopened = Open();
        for (int writer = 0; writer < Writers; writer++)
        {
            Assert.Equal(new Sample(WritesEach, $"writer {writer}"), reopened.Read($"section{writer}", new Sample(0, "")));
        }
    }

    private void AssertSetAside(JsonSettingsStore store, SettingsRecoveryReason reason, string originalContent)
    {
        Assert.NotNull(store.Recovery);
        Assert.Equal(reason, store.Recovery.Reason);
        Assert.Equal(Path.Combine(_scratch, "settings.backup-20261201T093015250Z.json"), store.Recovery.BackupPath);
        Assert.Equal(originalContent, File.ReadAllText(store.Recovery.BackupPath));
        Assert.False(File.Exists(_path), "The unusable file must be moved aside, not left in place.");
        Assert.Equal(new Sample(0, "default"), store.Read("sample", new Sample(0, "default")));
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Warning
            && entry.Message.Contains(reason.ToString(), StringComparison.Ordinal)
            && entry.Message.Contains(store.Recovery.BackupPath, StringComparison.Ordinal));

        // 之後的寫入建立新的設定檔，備份維持原樣
        store.Write("sample", new Sample(1, "new"));
        Assert.Equal(new Sample(1, "new"), Open().Read("sample", new Sample(0, "")));
        Assert.Equal(originalContent, File.ReadAllText(store.Recovery.BackupPath));
    }

    private JsonSettingsStore Open(params Action<JsonObject>[] upgrades) =>
        JsonSettingsStore.Open(_path, _time, _logger, upgrades);

    private static void RenameTotalToCount(JsonObject sections)
    {
        JsonObject sample = sections["sample"]!.AsObject();
        sample.Remove("total", out JsonNode? total);
        sample["count"] = total;
    }

    private sealed record Sample(int Count, string Name);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingLogger : ILogger
    {
        private readonly Lock _gate = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_gate)
                {
                    return [.. _entries];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                _entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }
}
