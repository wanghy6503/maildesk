using System.Text.Json;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Presentation.Ai.Access;

namespace MailDesk.Presentation.Tests.Ai.Access;

/// <summary>外部用戶端的設定協助：命令列的引號與 JSON 設定範例（不含權杖）。</summary>
public sealed class McpClientSetupTextTests
{
    [Fact]
    public void Paths_with_spaces_are_quoted_and_others_are_not()
    {
        var setup = new McpClientSetup(@"C:\Program Files\MailDesk\MailDesk.exe", ["--mcp-stdio", "--profile", @"D:\Mail profiles\王小明"]);

        Assert.Equal(@"""C:\Program Files\MailDesk\MailDesk.exe"" --mcp-stdio --profile ""D:\Mail profiles\王小明""", McpClientSetupText.CommandLine(setup));
    }

    [Fact]
    public void A_quoted_path_ending_with_a_backslash_keeps_it_when_the_command_line_is_parsed()
    {
        var setup = new McpClientSetup(@"C:\Apps\MailDesk.exe", ["--profile", @"E:\My Profile\"]);

        Assert.Equal(@"C:\Apps\MailDesk.exe --profile ""E:\My Profile\\""", McpClientSetupText.CommandLine(setup));
    }

    [Fact]
    public void The_example_names_the_command_and_arguments_and_round_trips_the_paths()
    {
        var setup = new McpClientSetup(@"C:\Program Files\MailDesk\MailDesk.exe", ["--mcp-stdio", "--profile", @"C:\Users\王小明\AppData\Local\MailDesk"]);

        string json = McpClientSetupText.ConfigJson(setup);

        Assert.Equal(
            """
            {
              "mcpServers": {
                "maildesk": {
                  "command": "C:\\Program Files\\MailDesk\\MailDesk.exe",
                  "args": [
                    "--mcp-stdio",
                    "--profile",
                    "C:\\Users\\王小明\\AppData\\Local\\MailDesk"
                  ]
                }
              }
            }
            """.ReplaceLineEndings("\n"),
            json);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement server = document.RootElement.GetProperty("mcpServers").GetProperty("maildesk");
        Assert.Equal(setup.Executable, server.GetProperty("command").GetString());
        Assert.Equal(setup.Arguments, server.GetProperty("args").EnumerateArray().Select(item => item.GetString()!));
        Assert.False(server.TryGetProperty("env", out _));
        Assert.False(server.TryGetProperty("headers", out _));
    }
}
