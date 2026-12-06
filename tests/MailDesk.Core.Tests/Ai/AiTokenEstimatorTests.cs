using MailDesk.Core.Ai;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiTokenEstimatorTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 1)]
    [InlineData("abc", 1)]
    [InlineData("abcd", 2)]
    [InlineData("中文", 2)]
    [InlineData("こんにちは", 5)]
    [InlineData("안녕", 2)]
    [InlineData("ㄅㄆ", 2)]
    [InlineData("，。", 2)]
    [InlineData("ＡＢ", 2)]
    [InlineData("é", 1)]
    [InlineData("😀", 2)]
    [InlineData("Hi 你好", 3)]
    [InlineData("𠀀", 1)]
    public void Cjk_characters_count_one_token_each_and_other_text_one_per_three_bytes(string text, long expected)
    {
        Assert.Equal(expected, AiTokenEstimator.Estimate(text));
    }

    [Fact]
    public void A_request_estimate_counts_instructions_messages_tools_and_the_output_schema()
    {
        var request = new AiModelRequest
        {
            Instructions = "abc",
            Messages =
            [
                AiMessage.User("郵件"),
                new AiMessage(AiRole.Assistant, [new AiToolCallContent("c1", "abc", "{}"), new AiOpaqueContent(AiProviderKind.Anthropic, "abcdef")]),
                new AiMessage(AiRole.User, [new AiToolResultContent("c1", "abc", IsError: false)]),
            ],
            Tools = [new AiToolDefinition("abc", "abc", "{}")],
            Output = AiOutputFormat.Json("abc", "{}"),
        };

        // 指令 1、文字 2、工具呼叫 1 + 1、不透明 2、工具結果 1、工具宣告 1 + 1 + 1、schema 1 + 1
        Assert.Equal(13, AiTokenEstimator.Estimate(request));
    }
}
