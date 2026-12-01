using MailDesk.PerfLab.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.PerfLab.Scenarios;

/// <summary>記錄實際載入的 SQLite 版本、編譯選項，以及 FTS5 各分詞器選項是否可用。</summary>
internal static class EnvironmentScenario
{
    private static readonly string[] InterestingOptions =
    [
        "ENABLE_FTS5", "THREADSAFE", "DEFAULT_FOREIGN_KEYS", "DEFAULT_SYNCHRONOUS", "DEFAULT_WAL_SYNCHRONOUS",
        "DEFAULT_WAL_AUTOCHECKPOINT", "DEFAULT_JOURNAL_SIZE_LIMIT", "DEFAULT_PAGE_SIZE", "DEFAULT_CACHE_SIZE",
        "MAX_MMAP_SIZE", "DQS", "ENABLE_DBSTAT_VTAB", "ENABLE_ICU",
    ];

    private static readonly string[] TableDefinitions =
    [
        "fts5(a, tokenize='trigram')",
        "fts5(a, tokenize='trigram case_sensitive 1')",
        "fts5(a, tokenize='trigram remove_diacritics 1')",
        "fts5(a, tokenize='trigram case_sensitive 1 remove_diacritics 1')",
        "fts5(a, tokenize='trigram', detail='none')",
        "fts5(a, tokenize='trigram', detail='column')",
        "fts5(a, tokenize='trigram', prefix='1 2')",
        "fts5(a, tokenize='unicode61 remove_diacritics 2')",
        "fts5(a, content='', contentless_delete=1, tokenize='unicode61')",
        "fts5(a, tokenize='icu zh_TW')",
    ];

    public static void Run(LabContext context, ReportSection section)
    {
        using SqliteConnection memory = new("Data Source=:memory:");
        memory.Open();

        ReportTable build = section.Table("SQLite build", "Item", "Value");
        build.Add("sqlite_version()", Db.Scalar<string>(memory, "SELECT sqlite_version()"));
        build.Add("sqlite_source_id()", Db.Scalar<string>(memory, "SELECT sqlite_source_id()"));
        List<string> options = [.. Db.Rows(memory, "PRAGMA compile_options").Select(r => (string)r[0]!)];
        foreach (string name in InterestingOptions)
        {
            string? match = options.FirstOrDefault(o => o == name || o.StartsWith(name + "=", StringComparison.Ordinal));
            build.Add("compile option " + name, match ?? "(absent)");
        }

        section.Note("All compile options: " + string.Join(", ", options));

        ReportTable defaults = section.Table("Connection defaults versus configured writer", "Setting", "Fresh connection, no pragmas", "Configured writer");
        string probePath = Path.Combine(context.WorkDirectory, "environment-probe.db");
        string[] pragmas = ["journal_mode", "synchronous", "foreign_keys", "busy_timeout", "wal_autocheckpoint", "journal_size_limit", "cache_size", "mmap_size"];
        Dictionary<string, string> before;
        // 先以未設定的連線建立檔案並讀出預設值；journal_mode=WAL 會寫入檔案，所以必須在開啟寫入連線之前讀
        using (var fresh = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = probePath, Pooling = false }.ToString()))
        {
            fresh.Open();
            Db.Execute(fresh, "CREATE TABLE probe(x)");
            before = pragmas.ToDictionary(p => p, p => Db.Scalar<string>(fresh, $"PRAGMA {p}"));
        }

        using (SqliteConnection writer = Db.OpenWriter(probePath))
        {
            foreach (string pragma in pragmas)
            {
                defaults.Add(pragma, before[pragma], Db.Scalar<string>(writer, $"PRAGMA {pragma}"));
            }
        }

        ReportTable tokenizers = section.Table("FTS5 table definitions", "Definition", "Result");
        int n = 0;
        foreach (string definition in TableDefinitions)
        {
            try
            {
                Db.Execute(memory, $"CREATE VIRTUAL TABLE probe{n++} USING {definition}");
                tokenizers.Add(definition, "created");
            }
            catch (SqliteException e)
            {
                tokenizers.Add(definition, "error: " + e.Message);
            }
        }
    }
}
