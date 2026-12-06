using System.Text;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

namespace MailDesk.Infrastructure.Tests.Ai.Providers.OpenAiCompatible;

/// <summary>SSE 解析器：位元組切割、三種換行、多行資料、註解與其他欄位、事件的邊界與上限。</summary>
public sealed class ServerSentEventParserTests
{
    // 含 3 個位元組的中文、4 個位元組的表情符號與擴充區漢字，以及 2 個位元組的拉丁字母
    private const string FirstText = "會議改到週三 😀🎉 café";
    private const string SecondText = "第二則：𠀀 與 ✓";

    private static readonly byte[] MultibytePayload = Encoding.UTF8.GetBytes($"data: {FirstText}\n\ndata: {SecondText}\r\n\r\n");

    [Fact]
    public void Splitting_multibyte_text_at_every_byte_position_yields_the_same_events()
    {
        for (int split = 0; split <= MultibytePayload.Length; split++)
        {
            Assert.Equal([FirstText, SecondText], Feed(MultibytePayload[..split], MultibytePayload[split..]));
        }
    }

    [Fact]
    public void Splitting_multibyte_text_at_every_pair_of_byte_positions_yields_the_same_events()
    {
        for (int first = 0; first <= MultibytePayload.Length; first++)
        {
            for (int second = first; second <= MultibytePayload.Length; second++)
            {
                Assert.Equal(
                    [FirstText, SecondText],
                    Feed(MultibytePayload[..first], MultibytePayload[first..second], MultibytePayload[second..]));
            }
        }
    }

    [Fact]
    public void Feeding_one_byte_at_a_time_yields_the_same_events()
    {
        Assert.Equal([FirstText, SecondText], Feed([.. MultibytePayload.Select(value => new[] { value })]));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Each_line_ending_style_separates_lines_and_events(string newline)
    {
        string payload = $"data: a{newline}data: b{newline}{newline}data: c{newline}{newline}";

        Assert.Equal(["a\nb", "c"], Feed(Encoding.UTF8.GetBytes(payload)));
    }

    [Fact]
    public void Mixed_line_endings_in_one_stream_are_all_accepted()
    {
        Assert.Equal(["a\nb\nc", "d"], Feed(Encoding.UTF8.GetBytes("data: a\rdata: b\r\ndata: c\n\r\ndata: d\r\r")));
    }

    [Fact]
    public void A_carriage_return_and_line_feed_split_across_chunks_is_one_line_ending()
    {
        // 若把分開的 \n 當成另一個行尾，就會多出一個空行而提早送出事件
        Assert.Equal(["a\nb"], Feed("data: a\r"u8.ToArray(), "\ndata: b\r"u8.ToArray(), "\n\r"u8.ToArray(), "\n"u8.ToArray()));
    }

    [Fact]
    public void Two_carriage_returns_in_a_row_end_the_event()
    {
        Assert.Equal(["a"], Feed("data: a\r"u8.ToArray(), "\r"u8.ToArray()));
    }

    [Fact]
    public void Data_lines_of_one_event_are_joined_with_line_feeds()
    {
        Assert.Equal(["{\"a\":\n1}", "x"], Feed("data: {\"a\":\ndata: 1}\n\ndata: x\n\n"u8.ToArray()));
    }

    [Fact]
    public void Only_the_first_space_after_the_colon_is_removed()
    {
        Assert.Equal(["no-space", " one-space-kept", string.Empty, "\nafter-empty"], Feed("data:no-space\n\ndata:  one-space-kept\n\ndata\n\ndata\ndata: after-empty\n\n"u8.ToArray()));
    }

    [Fact]
    public void Comments_and_other_fields_are_ignored()
    {
        byte[] payload = ": keep-alive\nevent: completion\nid: 7\nretry: 1000\nunknown: value\nDATA: wrong case\ndata: kept\n: another comment\n\n"u8.ToArray();

        Assert.Equal(["kept"], Feed(payload));
    }

    [Fact]
    public void An_event_without_data_lines_is_not_dispatched()
    {
        Assert.Empty(Feed(": comment only\n\nevent: ping\nid: 1\n\n\n\n"u8.ToArray()));
    }

    [Fact]
    public void An_event_is_dispatched_only_when_the_blank_line_arrives()
    {
        var parser = new ServerSentEventParser();

        Assert.Empty(parser.Append("data: partial\n"u8));
        Assert.Empty(parser.Append("data: more"u8));
        Assert.Equal(["partial\nmore"], parser.Append("\n\n"u8));
    }

    [Fact]
    public void A_byte_order_mark_at_the_start_of_the_stream_is_removed()
    {
        Assert.Equal(["first", "﻿second"], Feed([0xEF, 0xBB], [0xBF, .. "data: first\n\ndata: ﻿second\n\n"u8.ToArray()]));
    }

    [Fact]
    public void Invalid_utf8_bytes_become_replacement_characters()
    {
        Assert.Equal(["a�b"], Feed([.. "data: a"u8.ToArray(), 0xFF, .. "b\n\n"u8.ToArray()]));
    }

    [Fact]
    public void A_line_longer_than_the_limit_is_rejected()
    {
        var parser = new ServerSentEventParser();
        byte[] chunk = new byte[1024 * 1024];
        Array.Fill(chunk, (byte)'x');

        Assert.Throws<InvalidDataException>(() =>
        {
            for (int sent = 0; sent <= ServerSentEventParser.MaxEventBytes; sent += chunk.Length)
            {
                parser.Append(chunk);
            }
        });
    }

    [Fact]
    public async Task Reading_a_stream_yields_each_complete_event_and_drops_an_unfinished_one()
    {
        using var stream = new MemoryStream("data: one\n\n: comment\ndata: two\n\ndata: unfinished"u8.ToArray());
        List<string> events = [];

        await foreach (string data in ServerSentEventParser.ReadAsync(stream, TestContext.Current.CancellationToken))
        {
            events.Add(data);
        }

        Assert.Equal(["one", "two"], events);
    }

    private static List<string> Feed(params byte[][] chunks)
    {
        var parser = new ServerSentEventParser();
        List<string> events = [];
        foreach (byte[] chunk in chunks)
        {
            events.AddRange(parser.Append(chunk));
        }

        return events;
    }
}
