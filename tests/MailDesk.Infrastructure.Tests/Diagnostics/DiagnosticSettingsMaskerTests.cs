using System.Text.Json.Nodes;
using MailDesk.Infrastructure.Diagnostics;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

/// <summary>診斷匯出中的設定檔：每個區段的位址、網域、清單、機密參照與提示詞都被處理，其他值照原樣。</summary>
public sealed class DiagnosticSettingsMaskerTests
{
    [Fact]
    public void Every_section_keeps_its_ordinary_values_and_hides_personal_data()
    {
        JsonObject masked = DiagnosticSettingsMasker.MaskDocument(DiagnosticsSettingsFile.Json)!;
        JsonObject sections = masked["sections"]!.AsObject();
        string text = masked.ToJsonString();

        foreach (string secret in DiagnosticsSettingsFile.Sensitive)
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        // 清單只留下數量
        Assert.Equal(3, (int)sections["remoteContent"]!["allowedSenders"]!["count"]!);
        Assert.Equal(2, (int)sections["links"]!["trustedDomains"]!["count"]!);
        Assert.Equal(2, (int)sections["displayConversion"]!["protectedTerms"]!["count"]!);

        // 機密參照、網址與提示詞遮罩
        JsonNode provider = sections["ai"]!["providers"]![0]!;
        Assert.Equal("***", (string?)provider["apiKey"]);
        Assert.Equal("***", (string?)provider["baseAddress"]);
        Assert.Equal("***", (string?)provider["keyOrigin"]);
        Assert.Equal("***", (string?)provider["consent"]!["origin"]);
        Assert.Equal("***", (string?)provider["consent"]!["apiKey"]);
        Assert.Equal("***", (string?)sections["ai"]!["customActions"]![0]!["instructions"]);
        Assert.Equal("***", (string?)sections["ai"]!["customActions"]![0]!["name"]);
        Assert.Equal("***", (string?)sections["mcpServer"]!["tokenSecret"]);
        Assert.Equal("***", (string?)sections["testAiProvider"]!["apiKey"]);

        // 其他值照原樣
        Assert.Equal(1, (int)masked["version"]!);
        Assert.Equal("Example AI", (string?)provider["name"]);
        Assert.Equal("OpenAiCompatible", (string?)provider["kind"]);
        Assert.Equal("gpt-test", (string?)sections["ai"]!["models"]![0]!["modelId"]);
        Assert.Equal(DiagnosticsSettingsFile.ProviderId, (string?)provider["id"]);
        Assert.Equal(DiagnosticsSettingsFile.ProviderId, (string?)sections["ai"]!["models"]![0]!["provider"]);
        Assert.Equal(DiagnosticsSettingsFile.ModelId, (string?)sections["ai"]!["models"]![0]!["id"]);
        Assert.Equal(DiagnosticsSettingsFile.ModelId, (string?)sections["ai"]!["defaultModel"]);
        Assert.Equal("MaxTokens", (string?)sections["ai"]!["models"]![0]!["tokenLimitField"]);
        Assert.Equal(5.5m, (decimal)sections["ai"]!["budget"]!["dailyCostLimit"]!);
        Assert.Equal(["en", "ja"], sections["ai"]!["features"]!["suppressedTranslationLanguages"]!.AsArray().Select(node => (string?)node));
        Assert.Equal("Draft", (string?)sections["ai"]!["customActions"]![0]!["output"]);
        Assert.True((bool)sections["mcpServer"]!["enabled"]!);
        Assert.Equal(43117, (int)sections["mcpServer"]!["port"]!);
        Assert.Equal(1, (long)sections["aiAccess"]!["assistant"]!["accounts"]![0]!["account"]!);
        Assert.Equal([4L, 9L], sections["aiAccess"]!["assistant"]!["accounts"]![0]!["excludedFolders"]!.AsArray().Select(node => (long)node!));
        Assert.Equal(200, (int)sections["aiTriage"]!["accounts"]![0]!["dailyMessageLimit"]!);
        Assert.False((bool)sections["notifications"]!["accounts"]!["2"]!);
        Assert.Equal("SenderOnly", (string?)sections["notifications"]!["privacy"]);
        Assert.Equal("MinimizeToTray", (string?)sections["tray"]!["closeMainWindow"]);
        Assert.Equal(["Ctrl+Shift+P"], sections["shortcuts"]!["customBindings"]!["app.commandPalette"]!.AsArray().Select(node => (string?)node));
        Assert.Equal(1440, (int)sections["window"]!["width"]!);
        Assert.Equal("2026-12-07T10:30:00+08:00", (string?)sections["diagnostics"]!["verboseUntil"]);
        Assert.Equal("taiwanPhrases", (string?)sections["displayConversion"]!["mode"]);
        Assert.Equal(7, (int)sections["displayConversion"]!["protectedTermsVersion"]!);
    }

    [Fact]
    public void A_section_that_is_not_known_yet_is_masked_by_the_general_rules()
    {
        JsonObject masked = DiagnosticSettingsMasker.MaskSections(JsonNode.Parse(
            """
            {
              "futureFeature": {
                "signature": "Regards, lin@example.com",
                "watched": ["a@example.com", "b@example.org"],
                "byAddress": { "c@example.net": true },
                "byDomain": { "example.com": 1 },
                "endpoint": "https://mail.example.com/api",
                "reference": "0123456789abcdef0123456789abcdef",
                "refreshToken": "opaque-value",
                "header": "Bearer abcdefghijklmnop",
                "version": "1.2.3",
                "level": 4
              }
            }
            """)!.AsObject());
        JsonNode section = masked["futureFeature"]!;

        Assert.Equal("***", (string?)section["signature"]);
        Assert.Equal(2, (int)section["watched"]!["count"]!);
        Assert.Equal(1, (int)section["byAddress"]!["count"]!);
        Assert.Equal(1, (int)section["byDomain"]!["count"]!);
        Assert.Equal("***", (string?)section["endpoint"]);
        Assert.Equal("***", (string?)section["reference"]);
        Assert.Equal("***", (string?)section["refreshToken"]);
        Assert.Equal("Bearer ***", (string?)section["header"]);
        Assert.Equal("1.2.3", (string?)section["version"]);
        Assert.Equal(4, (int)section["level"]!);
    }

    [Fact]
    public void A_file_that_is_not_json_is_left_out()
    {
        Assert.Null(DiagnosticSettingsMasker.MaskDocument("{ not json"));
        Assert.Null(DiagnosticSettingsMasker.MaskDocument("[1, 2]"));
    }
}

/// <summary>
/// 一份含所有區段的設定檔，形狀與各功能實際寫出的相同；其中放了已知的位址、網域、保護詞、機密參照、端點與提示詞片段。
/// </summary>
internal static class DiagnosticsSettingsFile
{
    public const string ApiKeyReference = "a1b2c3d4e5f60718293a4b5c6d7e8f90";

    public const string McpTokenReference = "0f1e2d3c4b5a69788796a5b4c3d2e1f0";

    public const string PromptFragment = "Summarise-the-quarterly-figures-for-the-board";

    public const string CustomActionName = "Board-summary-helper";

    public const string ProviderId = "5c1f0e3a9b8d4f6e8a7b6c5d4e3f2a1b";

    public const string ModelId = "9d8c7b6a5f4e3d2c1b0a99887766554f";

    public static readonly string[] Sensitive =
    [
        ApiKeyReference,
        McpTokenReference,
        PromptFragment,
        CustomActionName,
        "zhang.wei.private@example.com",
        "zhang.wei.private",
        "news.private@example.org",
        "billing.private@example.net",
        "trusted-private.example.com",
        "docs-private.example.org",
        "llm-private.example.net",
        "ProtectedTermAlpha",
        "ProtectedTermBeta",
    ];

    public static string Json { get; } =
        $$"""
        {
          "version": 1,
          "sections": {
            "appearance": { "theme": "Dark", "accentSource": "System", "density": "Compact", "textScale": 2 },
            "language": { "language": "TraditionalChinese" },
            "layout": { "readingPane": "Right", "folderPaneExpanded": true, "folderPaneWidth": 240, "listWidth": 420 },
            "window": { "left": 100, "top": 80, "width": 1440, "height": 900, "isMaximized": false },
            "readerWindow": { "left": 120, "top": 100, "width": 900, "height": 700, "isMaximized": false },
            "reading": { "autoMarkRead": "AfterDelay", "markReadDelaySeconds": 2 },
            "quickActions": { "actions": ["Archive", "Delete", "ToggleRead"] },
            "folderPane": { "collapsedAccounts": [2] },
            "compose": { "replyInNewWindow": false, "format": "Html", "defaultIdentity": 4 },
            "sending": { "undoSeconds": 10 },
            "snooze": { "wakeOnReply": true },
            "shortcuts": { "template": "Outlook", "singleKeyShortcuts": false, "customBindings": { "app.commandPalette": ["Ctrl+Shift+P"] } },
            "remoteContent": { "allowedSenders": ["zhang.wei.private@example.com", "news.private@example.org", "billing.private@example.net"] },
            "links": { "trustedDomains": ["trusted-private.example.com", "docs-private.example.org"] },
            "displayConversion": { "mode": "taiwanPhrases", "firstChoiceAsked": true, "protectedTerms": ["ProtectedTermAlpha", "ProtectedTermBeta"], "protectedTermsVersion": 7 },
            "notifications": { "enabled": true, "privacy": "SenderOnly", "sound": false, "accounts": { "1": true, "2": false } },
            "tray": { "showIcon": true, "closeMainWindow": "MinimizeToTray", "badgeCount": "InboxUnread", "runningInTrayNoticeShown": true },
            "ai": {
              "providers": [
                {
                  "id": "{{ProviderId}}",
                  "kind": "OpenAiCompatible",
                  "name": "Example AI",
                  "baseAddress": "https://llm-private.example.net/v1",
                  "apiKey": "{{ApiKeyReference}}",
                  "keyOrigin": "https://llm-private.example.net",
                  "consent": { "origin": "https://llm-private.example.net", "apiKey": "{{ApiKeyReference}}", "grantedAt": "2026-12-01T08:00:00+00:00" },
                  "confirmEachSend": false
                }
              ],
              "models": [
                {
                  "id": "{{ModelId}}",
                  "provider": "{{ProviderId}}",
                  "modelId": "gpt-test",
                  "displayName": "Test model",
                  "contextWindow": 128000,
                  "maxOutputTokens": 4096,
                  "capabilities": "None",
                  "tokenLimitField": "MaxTokens",
                  "inputPricePerMillion": 1.5,
                  "version": 2
                }
              ],
              "defaultModel": "{{ModelId}}",
              "actions": [ { "action": "Summarize", "model": null, "effort": "Low" } ],
              "budget": { "dailyCostLimit": 5.5, "monthlyTokenLimit": 2000000 },
              "features": { "readingCard": true, "translationPrompt": true, "suppressedTranslationLanguages": ["en", "ja"] },
              "customActions": [
                { "id": "action-1", "name": "{{CustomActionName}}", "instructions": "{{PromptFragment}} in three bullet points.", "scopes": 1, "output": "Draft", "version": 3 }
              ]
            },
            "aiAccess": { "assistant": { "level": "readOnly", "accounts": [ { "account": 1, "excludedFolders": [4, 9] } ] }, "mcp": null },
            "aiTriage": { "accounts": [ { "account": 1, "enabled": true, "dailyMessageLimit": 200, "dailyCostLimit": 0.5 } ] },
            "mcpServer": { "enabled": true, "port": 43117, "tokenSecret": "{{McpTokenReference}}" },
            "diagnostics": { "verboseUntil": "2026-12-07T10:30:00+08:00" },
            "testAiProvider": { "name": "Example AI", "apiKey": "{{ApiKeyReference}}" }
          }
        }
        """;
}
