using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Desktop.Reading;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>訊息外框的規則，不需要瀏覽器。</summary>
public sealed class ReaderBridgeTests
{
    private const string Session = "0123456789abcdef";
    private const string Page = "https://reader.maildesk.invalid/index.html?session=0123456789abcdef";

    private static readonly ReaderBridgeSchema Schema = new(
        new Dictionary<string, string[]> { ["toggleCard"] = ["messageId"], ["shown"] = ["count"] },
        ["showThread", "clear"]);

    [Fact]
    public void Each_message_to_the_page_carries_the_type_session_and_the_next_revision()
    {
        var bridge = new ReaderBridge(Schema, Session);

        string first = bridge.CreateEnvelope("init", new JsonObject { ["language"] = "zh-TW", ["strings"] = new JsonObject { ["title"] = "閱讀" } });
        string second = bridge.CreateEnvelope("clear", null);

        Assert.Equal("""{"type":"init","session":"0123456789abcdef","revision":1,"language":"zh-TW","strings":{"title":"閱讀"}}""", first);
        Assert.Equal("""{"type":"clear","session":"0123456789abcdef","revision":2}""", second);
        Assert.Equal(2, bridge.Revision);
    }

    [Fact]
    public void Fields_cannot_overwrite_the_envelope()
    {
        var bridge = new ReaderBridge(Schema, Session);

        Assert.Throws<ArgumentException>(() => bridge.CreateEnvelope("init", new JsonObject { ["session"] = "another-session" }));
        Assert.Equal(0, bridge.Revision);
    }

    [Fact]
    public void A_registered_message_from_the_trusted_page_is_accepted_with_only_its_fields()
    {
        var bridge = new ReaderBridge(Schema, Session);
        bridge.CreateEnvelope("showThread", null);

        Assert.True(bridge.TryReceive(Page, """{"type":"toggleCard","session":"0123456789abcdef","revision":1,"messageId":"m-7"}""", out ReaderMessage? message, out _));

        Assert.Equal("toggleCard", message.Type);
        Assert.Equal(1, message.Revision);
        Assert.Equal("""{"messageId":"m-7"}""", message.Fields.ToJsonString());
    }

    [Theory]
    [InlineData("https://reader.maildesk.invalid/", true)]
    [InlineData("https://READER.maildesk.invalid/index.html?x=1", true)]
    [InlineData("http://reader.maildesk.invalid/index.html", false)]
    [InlineData("https://reader.maildesk.invalid:8443/index.html", false)]
    [InlineData("https://evil.maildesk.invalid/index.html", false)]
    [InlineData("https://reader.maildesk.invalid.example.com/", false)]
    [InlineData("about:srcdoc", false)]
    [InlineData("null", false)]
    [InlineData("", false)]
    public void Only_messages_whose_source_is_the_trusted_page_are_accepted(string source, bool accepted)
    {
        var bridge = new ReaderBridge(Schema, Session);

        bool result = bridge.TryReceive(source, """{"type":"ready","session":"0123456789abcdef","revision":0}""", out _, out ReaderMessageRejection rejection);

        Assert.Equal(accepted, result);
        if (!accepted)
        {
            Assert.Equal(ReaderMessageRejection.WrongSource, rejection);
        }
    }

    [Theory]
    [InlineData("""{"type":"toggleCard","session":"fedcba9876543210","revision":0,"messageId":"m"}""", ReaderMessageRejection.WrongSession)]
    [InlineData("""{"type":"toggleCard","session":"short","revision":0,"messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","revision":0,"messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":"0","messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":-1,"messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":0.5,"messageId":"m"}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"openFile","session":"0123456789abcdef","revision":0,"path":"C:\\Windows\\win.ini"}""", ReaderMessageRejection.UnknownType)]
    [InlineData("""{"type":7,"session":"0123456789abcdef","revision":0}""", ReaderMessageRejection.Malformed)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":0,"messageId":"m","html":"<script>"}""", ReaderMessageRejection.UnexpectedFields)]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":0,"extra":1}""", ReaderMessageRejection.UnexpectedFields)]
    [InlineData("""{"type":"toggleCard","session":"0123456789abcdef","revision":1,"messageId":"m"}""", ReaderMessageRejection.FutureRevision)]
    [InlineData("""{"type":"toggleCard","type":"openFile","session":"0123456789abcdef","revision":0}""", ReaderMessageRejection.Malformed)]
    [InlineData("""[1,2,3]""", ReaderMessageRejection.Malformed)]
    [InlineData("\"ready\"", ReaderMessageRejection.Malformed)]
    [InlineData("not json", ReaderMessageRejection.Malformed)]
    public void Messages_that_break_the_envelope_are_rejected_with_the_reason(string json, ReaderMessageRejection expected)
    {
        var bridge = new ReaderBridge(Schema, Session);

        Assert.False(bridge.TryReceive(Page, json, out _, out ReaderMessageRejection rejection));
        Assert.Equal(expected, rejection);
    }

    [Fact]
    public void A_message_over_the_size_limit_is_rejected_before_it_is_parsed()
    {
        var bridge = new ReaderBridge(Schema, Session);
        string json = JsonSerializer.Serialize(new { type = "toggleCard", session = Session, revision = 0, messageId = new string('x', ReaderBridge.MaxPageMessageLength) });

        Assert.False(bridge.TryReceive(Page, json, out _, out ReaderMessageRejection rejection));
        Assert.Equal(ReaderMessageRejection.TooLarge, rejection);
    }

    [Fact]
    public void A_deeply_nested_message_is_rejected()
    {
        var bridge = new ReaderBridge(Schema, Session);
        string nested = string.Concat(Enumerable.Repeat("[", 100)) + string.Concat(Enumerable.Repeat("]", 100));
        string json = $$"""{"type":"toggleCard","session":"{{Session}}","revision":0,"messageId":{{nested}}}""";

        Assert.False(bridge.TryReceive(Page, json, out _, out ReaderMessageRejection rejection));
        Assert.Equal(ReaderMessageRejection.Malformed, rejection);
    }

    [Fact]
    public void Replies_to_page_content_that_has_since_been_replaced_are_stale()
    {
        var bridge = new ReaderBridge(Schema, Session);
        bridge.CreateEnvelope("showThread", null);
        bridge.CreateEnvelope("showThread", null);

        Assert.False(bridge.TryReceive(Page, Message("shown", 1, "\"count\":1"), out _, out ReaderMessageRejection rejection));
        Assert.Equal(ReaderMessageRejection.StaleRevision, rejection);
        Assert.True(bridge.TryReceive(Page, Message("shown", 2, "\"count\":1"), out _, out _));
    }

    [Fact]
    public void Messages_that_only_update_the_page_do_not_make_the_users_actions_stale()
    {
        var bridge = new ReaderBridge(Schema, Session);
        bridge.CreateEnvelope("showThread", null);
        bridge.CreateEnvelope("updateCard", null);
        bridge.CreateEnvelope("updateCard", null);

        Assert.True(bridge.TryReceive(Page, Message("toggleCard", 1, "\"messageId\":\"m\""), out _, out _));
        Assert.True(bridge.TryReceive(Page, Message("toggleCard", 3, "\"messageId\":\"m\""), out _, out _));
    }

    [Fact]
    public void The_page_cannot_go_back_to_an_older_revision_than_one_already_accepted()
    {
        var bridge = new ReaderBridge(Schema, Session);
        bridge.CreateEnvelope("showThread", null);
        bridge.CreateEnvelope("updateCard", null);
        Assert.True(bridge.TryReceive(Page, Message("toggleCard", 2, "\"messageId\":\"m\""), out _, out _));

        Assert.False(bridge.TryReceive(Page, Message("toggleCard", 1, "\"messageId\":\"m\""), out _, out ReaderMessageRejection rejection));
        Assert.Equal(ReaderMessageRejection.StaleRevision, rejection);
    }

    [Fact]
    public void Ready_is_built_in_and_cannot_be_registered_with_fields()
    {
        Assert.Throws<ArgumentException>(() => new ReaderBridgeSchema(new Dictionary<string, string[]> { ["ready"] = ["version"] }, []));
        Assert.Throws<ArgumentException>(() => new ReaderBridgeSchema(new Dictionary<string, string[]> { ["toggleCard"] = ["revision"] }, []));
    }

    [Fact]
    public void Sessions_are_long_random_and_never_repeat()
    {
        HashSet<string> sessions = [.. Enumerable.Range(0, 200).Select(_ => ReaderBridge.NewSession())];

        Assert.Equal(200, sessions.Count);
        Assert.All(sessions, session => Assert.Matches("^[0-9a-f]{32}$", session));
        Assert.Throws<ArgumentException>(() => new ReaderBridge(Schema, "has space in it"));
    }

    private static string Message(string type, long revision, string fields) =>
        $$"""{"type":"{{type}}","session":"{{Session}}","revision":{{revision}},{{fields}}}""";
}
