using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MailDesk.PerfLab;

/// <summary>一張結果表；儲存格保留原始型別，JSON 保有數值，Markdown 才格式化。</summary>
internal sealed class ReportTable(string title, params string[] columns)
{
    public string Title { get; } = title;

    public IReadOnlyList<string> Columns { get; } = columns;

    public List<object?[]> Rows { get; } = [];

    public void Add(params object?[] cells)
    {
        if (cells.Length != Columns.Count)
        {
            throw new ArgumentException($"Table '{Title}' expects {Columns.Count} cells, got {cells.Length}.", nameof(cells));
        }

        Rows.Add(cells);
    }
}

internal sealed class ReportSection(string scenario, string title)
{
    public string Scenario { get; } = scenario;

    public string Title { get; } = title;

    public List<string> Notes { get; } = [];

    public List<ReportTable> Tables { get; } = [];

    public double DurationSeconds { get; set; }

    public ReportTable Table(string title, params string[] columns)
    {
        var table = new ReportTable(title, columns);
        Tables.Add(table);
        return table;
    }

    public void Note(string text) => Notes.Add(text);
}

internal sealed class Report
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // 報告給人讀，中文不轉成 \uXXXX
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public Dictionary<string, string> Environment { get; } = [];

    public List<ReportSection> Sections { get; } = [];

    public double DurationSeconds { get; set; }

    public ReportSection Section(string scenario, string title)
    {
        var section = new ReportSection(scenario, title);
        Sections.Add(section);
        return section;
    }

    public (string Markdown, string Json) Write(string directory)
    {
        Directory.CreateDirectory(directory);
        string markdownPath = Path.Combine(directory, "perflab-report.md");
        string jsonPath = Path.Combine(directory, "perflab-report.json");
        File.WriteAllText(markdownPath, ToMarkdown(), Encoding.UTF8);
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(this, JsonOptions), Encoding.UTF8);
        return (markdownPath, jsonPath);
    }

    private string ToMarkdown()
    {
        var md = new StringBuilder();
        md.AppendLine("# MailDesk PerfLab report").AppendLine();
        md.AppendLine(Invariant($"Started {StartedAt:yyyy-MM-dd HH:mm:ss zzz}, total {DurationSeconds:0.0} s.")).AppendLine();
        md.AppendLine("| Environment | Value |").AppendLine("|---|---|");
        foreach ((string key, string value) in Environment)
        {
            md.AppendLine("| " + key + " | " + Escape(value) + " |");
        }

        foreach (ReportSection section in Sections)
        {
            md.AppendLine().AppendLine(Invariant($"## {section.Title} (`{section.Scenario}`, {section.DurationSeconds:0.0} s)")).AppendLine();
            foreach (string note in section.Notes)
            {
                md.AppendLine("- " + note);
            }

            foreach (ReportTable table in section.Tables)
            {
                md.AppendLine().AppendLine("### " + table.Title).AppendLine();
                md.AppendLine("| " + string.Join(" | ", table.Columns) + " |");
                md.AppendLine("|" + string.Concat(table.Columns.Select(_ => "---|")));
                foreach (object?[] row in table.Rows)
                {
                    md.AppendLine("| " + string.Join(" | ", row.Select(Format)) + " |");
                }
            }
        }

        return md.ToString();
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        double d when double.IsNaN(d) => "n/a",
        double d when Math.Abs(d) >= 100 => d.ToString("#,0", CultureInfo.InvariantCulture),
        double d when Math.Abs(d) >= 10 => d.ToString("0.0", CultureInfo.InvariantCulture),
        double d => d.ToString("0.00", CultureInfo.InvariantCulture),
        long l => l.ToString("#,0", CultureInfo.InvariantCulture),
        int i => i.ToString("#,0", CultureInfo.InvariantCulture),
        string s => Escape(s),
        _ => Escape(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""),
    };

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
