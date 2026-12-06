using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Ai.Prompts;

namespace MailDesk.Infrastructure.Tests.Ai.Search;

/// <summary>
/// 自然語言搜尋的提示詞：欄位說明涵蓋查詢語言的每個欄位名稱、說明的語言、schema 的位置、輸出的驗證，以及文字改變時版本一定改變。
/// </summary>
public sealed class AiSearchPromptsTests
{
    /// <summary>
    /// 版本與它的文字指紋。提示詞的任何文字改變時指紋會改變：這時要改變版本號，再把新的一對加進這裡；
    /// 同一個版本出現兩個不同的指紋時測試失敗。
    /// </summary>
    private static readonly (string Version, string Fingerprint)[] Recorded =
    [
        ("search.describe/1;rules/1", "34b27ea981b5d93a"),
    ];

    [Fact]
    public void The_field_reference_names_every_field_of_the_query_language()
    {
        string reference = AiSearchPrompts.FieldReference();

        Assert.All(SearchFieldNames.All, name => Assert.Contains(name.ToLowerInvariant() + ":", reference, StringComparison.Ordinal));
        Assert.Equal(
            Enum.GetValues<SearchField>().Where(field => field != SearchField.Text).Order(),
            AiSearchPrompts.DescribedFields.Order());
        Assert.Contains("\n- in: (or label:) ", reference, StringComparison.Ordinal);
        Assert.Contains("\n- after: (or since:) ", reference, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("is:unread is:read is:starred is:unstarred is:draft has:attachment")]
    [InlineData("in:inbox in:sent in:drafts in:archive in:trash in:spam in:starred in:all")]
    [InlineData("after:2026-11-01 before:2026-12-01 after:today before:yesterday newer_than:7d older_than:1y")]
    [InlineData("larger:5m smaller:100k")]
    [InlineData("from:ming@example.com to:(mei OR boss@example.net) -cc:team subject:\"quarterly report\" NOT body:draft filename:pdf account:work")]
    public void Every_value_the_instructions_offer_is_accepted_by_the_parser(string query)
    {
        SearchParseResult parsed = SearchQueryParser.Parse(query);

        Assert.True(parsed.IsValid);
        Assert.Empty(parsed.Corrections);
    }

    [Fact]
    public void The_instructions_describe_what_the_model_cannot_see_and_ask_for_the_interface_language()
    {
        string chinese = AiSearchPrompts.Instructions(AiOutputLanguage.TraditionalChinese, AiModelCapabilities.None);
        string english = AiSearchPrompts.Instructions(AiOutputLanguage.English, AiModelCapabilities.None);

        Assert.Contains("You cannot see any emails, folders, labels or contacts.", chinese, StringComparison.Ordinal);
        Assert.Contains("Write the explanation in Traditional Chinese as written in Taiwan (zh-TW)", chinese, StringComparison.Ordinal);
        Assert.Contains("Write the explanation in English (en).", english, StringComparison.Ordinal);
        Assert.Contains(AiSearchPrompts.FieldReference(), english, StringComparison.Ordinal);
    }

    [Fact]
    public void The_schema_is_in_the_instructions_only_for_a_model_without_structured_output()
    {
        string plain = AiSearchPrompts.Instructions(AiOutputLanguage.English, AiModelCapabilities.Streaming);
        string structured = AiSearchPrompts.Instructions(AiOutputLanguage.English, AiModelCapabilities.StructuredOutput);

        Assert.Contains("\"explanation\"", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("\"explanation\"", structured, StringComparison.Ordinal);
        Assert.Equal(AiOutputFormat.Text, AiSearchPrompts.OutputFormat(AiModelCapabilities.Streaming));
        AiOutputFormat.JsonSchemaFormat format = Assert.IsType<AiOutputFormat.JsonSchemaFormat>(AiSearchPrompts.OutputFormat(AiModelCapabilities.StructuredOutput));
        Assert.Contains("\"query\"", format.SchemaJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"query\":\"from:ming@example.com has:attachment\",\"explanation\":\"From Ming.\"}")]
    [InlineData("```json\n{\"query\":\"in:inbox is:unread\",\"explanation\":\"Unread in the inbox.\"}\n```")]
    [InlineData("{\"Query\":\"label:Work since:2026-11-01\",\"Explanation\":\"Work since November.\"}")]
    public void A_parsable_query_with_an_explanation_is_accepted(string output) =>
        Assert.Null(AiSearchPrompts.Validate(output));

    [Theory]
    [InlineData("Sure.", "The output is not a single JSON object.")]
    [InlineData("{\"query\":\"is:unread\",\"explanation\":\" \"}", "The explanation is empty.")]
    [InlineData("{\"query\":\"is:unread\"}", "The explanation is empty.")]
    [InlineData("{\"query\":\"  \",\"explanation\":\"Nothing.\"}", "The query is empty. Return a query that finds the described emails.")]
    [InlineData("{\"query\":\"()\",\"explanation\":\"Nothing.\"}", "The query has no terms. Return a query that finds the described emails.")]
    [InlineData("{\"query\":\"is:important\",\"explanation\":\"E.\"}", "The query is not valid in the query language: is:important does not have a supported value. Return a corrected query.")]
    [InlineData("{\"query\":\"newer_than:7days larger:5g\",\"explanation\":\"E.\"}", "The query is not valid in the query language: newer_than:7days does not have a valid period (write a whole number followed by d, w, m or y); larger:5g does not have a valid size (write a whole number, optionally followed by k or m). Return a corrected query.")]
    [InlineData("{\"query\":\"(a OR b\",\"explanation\":\"E.\"}", "The query is not valid in the query language: a parenthesis is not closed. Return a corrected query.")]
    [InlineData("{\"query\":\"a OR\",\"explanation\":\"E.\"}", "The query is not valid in the query language: the operator OR is missing a term on one side. Return a corrected query.")]
    [InlineData("{\"query\":\"from: a\",\"explanation\":\"E.\"}", "The query is not valid in the query language: from: has no value. Return a corrected query.")]
    [InlineData("{\"query\":\"a\",\"explanation\":[\"E.\"]}", "The value at $.explanation does not match the schema.")]
    public void An_unusable_output_is_rejected_with_an_explanation_for_the_model(string output, string error) =>
        Assert.Equal(error, AiSearchPrompts.Validate(output));

    [Fact]
    public void The_version_changes_whenever_the_prompt_text_changes()
    {
        Assert.All(Recorded.GroupBy(r => r.Version), group => Assert.Single(group.Select(r => r.Fingerprint).Distinct()));
        Assert.Contains((AiSearchPrompts.Version, Fingerprint()), Recorded);
    }

    /// <summary>全部的文字：兩種能力、兩種語言的固定指令、schema 與使用者訊息的格式。</summary>
    private static string Fingerprint()
    {
        var text = new StringBuilder();
        foreach (AiOutputLanguage language in new[] { AiOutputLanguage.TraditionalChinese, AiOutputLanguage.English })
        {
            foreach (AiModelCapabilities capabilities in new[] { AiModelCapabilities.None, AiModelCapabilities.StructuredOutput })
            {
                text.Append(AiSearchPrompts.Instructions(language, capabilities)).Append('\u0001');
                if (AiSearchPrompts.OutputFormat(capabilities) is AiOutputFormat.JsonSchemaFormat schema)
                {
                    text.Append(schema.Name).Append(schema.SchemaJson).Append('\u0001');
                }
            }
        }

        text.Append(AiSearchPrompts.UserMessage("d", new DateOnly(2026, 1, 2), TimeSpan.FromHours(-5.5)));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
