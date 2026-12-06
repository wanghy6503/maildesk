using System.Text.Json.Nodes;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Tests.Compose.Editor;

public sealed class ComposeEditorProtocolTests
{
    private const string Session = "0123456789abcdef";

    private static readonly IReadOnlyDictionary<string, string> Strings = ComposeEditorProtocol.StringKeys.ToDictionary(key => key, key => key + " text");

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static string[] Keys(JsonObject message) => [.. message.Select(property => property.Key).Order(StringComparer.Ordinal)];

    [Fact]
    public void Init_carries_exactly_the_protocol_fields_without_a_revision()
    {
        JsonObject init = Parse(ComposeEditorProtocol.Init(
            Session, ComposeEditorFormat.Plain, spellcheck: true, "zh-TW", Strings, new Dictionary<string, string> { ["--md-surface-content"] = "#FFFFFF" }));

        Assert.Equal(["format", "language", "session", "spellcheck", "strings", "tokens", "type"], Keys(init));
        Assert.Equal("init", (string?)init["type"]);
        Assert.Equal(Session, (string?)init["session"]);
        Assert.Equal("plain", (string?)init["format"]);
        Assert.True((bool)init["spellcheck"]!);
        Assert.Equal("zh-TW", (string?)init["language"]);
        Assert.Equal(ComposeEditorProtocol.StringKeys, init["strings"]!.AsObject().Select(property => property.Key));
        Assert.Equal("#FFFFFF", (string?)init["tokens"]!["--md-surface-content"]);
    }

    [Fact]
    public void Init_requires_exactly_the_protocol_string_keys()
    {
        Dictionary<string, string> missing = new(Strings);
        missing.Remove("imageAlt");
        Dictionary<string, string> extra = new(Strings) { ["other"] = "x" };

        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.Init(Session, ComposeEditorFormat.Html, true, "en-US", missing, new Dictionary<string, string>()));
        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.Init(Session, ComposeEditorFormat.Html, true, "en-US", extra, new Dictionary<string, string>()));
    }

    [Fact]
    public void Document_messages_carry_the_revision_and_their_payload()
    {
        JsonObject set = Parse(ComposeEditorProtocol.SetDocument(Session, 7, """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"中文"}]}]}"""));
        JsonObject import = Parse(ComposeEditorProtocol.ImportHtml(Session, 8, "<p>x</p>"));
        JsonObject command = Parse(ComposeEditorProtocol.RunCommand(Session, 9, ComposeEditorCommand.SetColor("c3")));
        JsonObject simple = Parse(ComposeEditorProtocol.RunCommand(Session, 9, ComposeEditorCommand.ToggleBold));
        JsonObject read = Parse(ComposeEditorProtocol.RequestContent(Session, 9, "r1"));

        Assert.Equal(["doc", "revision", "session", "type"], Keys(set));
        Assert.Equal(7, (long)set["revision"]!);
        Assert.Equal("中文", (string?)set["doc"]!["content"]![0]!["content"]![0]!["text"]);
        Assert.Equal(["html", "revision", "session", "type"], Keys(import));
        Assert.Equal(["args", "command", "revision", "session", "type"], Keys(command));
        Assert.Equal("setColor", (string?)command["command"]);
        Assert.Equal("c3", (string?)command["args"]!["color"]);
        Assert.Equal(["command", "revision", "session", "type"], Keys(simple));
        Assert.Equal(["requestId", "revision", "session", "type"], Keys(read));
        Assert.Equal("r1", (string?)read["requestId"]);
    }

    [Fact]
    public void Messages_that_do_not_touch_the_document_carry_no_revision()
    {
        JsonObject quote = Parse(ComposeEditorProtocol.SetQuoteDisplay(Session, "m@example.com", "<p>q</p>"));
        JsonObject images = Parse(ComposeEditorProtocol.SetImageSources(Session, new Dictionary<string, string> { ["a@example.com"] = "https://compose-images.maildesk.invalid/s/t" }));
        JsonObject locked = Parse(ComposeEditorProtocol.SetLocked(Session, true));
        JsonObject focus = Parse(ComposeEditorProtocol.Focus(Session, ComposeEditorFocusPosition.End));
        JsonObject barrier = Parse(ComposeEditorProtocol.Barrier(Session, 12));

        Assert.Equal(["html", "session", "sourceMessageId", "type"], Keys(quote));
        Assert.Equal(["session", "sources", "type"], Keys(images));
        Assert.Equal(["locked", "session", "type"], Keys(locked));
        Assert.Equal(["at", "session", "type"], Keys(focus));
        Assert.Equal("end", (string?)focus["at"]);
        Assert.Equal(["session", "type"], Keys(barrier));
        Assert.Equal("barrier-12", (string?)barrier["type"]);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("has space in it")]
    [InlineData("0123456789abcdef\n")]
    public void Host_messages_refuse_an_invalid_session(string session) =>
        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.SetLocked(session, false));

    [Fact]
    public void A_document_that_is_not_a_json_object_is_refused()
    {
        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.SetDocument(Session, 1, "[]"));
        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.SetDocument(Session, 1, "{not json"));
    }

    [Fact]
    public void Command_arguments_follow_the_protocol()
    {
        Assert.Equal("""{"color":null}""", ComposeEditorCommand.SetColor(null).ArgumentsJson);
        Assert.Equal("""{"size":"huge"}""", ComposeEditorCommand.SetFontSize("huge").ArgumentsJson);
        Assert.Equal("""{"align":"center"}""", ComposeEditorCommand.SetAlign("center").ArgumentsJson);
        Assert.Equal("""{"href":"https://example.com/a?b=1&c=2"}""", ComposeEditorCommand.SetLink("https://example.com/a?b=1&c=2").ArgumentsJson);
        Assert.Equal("""{"cid":"img1@example.com","alt":"圖","width":null,"height":40}""", ComposeEditorCommand.InsertImage("img1@example.com", "圖", null, 40).ArgumentsJson);
        Assert.Equal("""{"id":"","html":"<div>s</div>","text":"s"}""", ComposeEditorCommand.SetSignature(string.Empty, "<div>s</div>", "s").ArgumentsJson);
        Assert.Equal("""{"content":[{"type":"paragraph"}]}""", ComposeEditorCommand.ApplyTemplate("""[{"type":"paragraph"}]""").ArgumentsJson);
        Assert.Null(ComposeEditorCommand.Undo.ArgumentsJson);
    }

    [Fact]
    public void Command_arguments_outside_the_protocol_are_refused()
    {
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetColor("c11"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetFontSize("normal"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetAlign("justify"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetLink("javascript:alert(1)"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetLink("https://example.com/\n"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.InsertImage("has space", "a", null, null));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.InsertImage("a@example.com", "a", 0, null));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.SetSignature("01", "h", "t"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.ApplyTemplate("""{"type":"paragraph"}"""));
    }

    public static TheoryData<string, Type> ValidEditorMessages() => new()
    {
        { """{"type":"ready","session":"0123456789abcdef"}""", typeof(ComposeEditorReadyMessage) },
        { """{"type":"changed","session":"0123456789abcdef","revision":3,"origin":"user"}""", typeof(ComposeEditorChangedMessage) },
        {
            """{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":3,"doc":{"type":"doc","content":[]},"html":"<div></div>","text":"","userText":"","unfilledVariables":0}""",
            typeof(ComposeEditorContentMessage)
        },
        {
            """{"type":"selection","session":"0123456789abcdef","focused":true,"marks":["bold"],"color":"c2","size":null,"align":"left","blocks":["paragraph"],"link":null,"canUndo":true,"canRedo":false,"inVariable":false}""",
            typeof(ComposeEditorSelectionMessage)
        },
        { """{"type":"pasteReport","session":"0123456789abcdef","flattenedTables":1,"droppedImages":0,"droppedElements":0}""", typeof(ComposeEditorReportMessage) },
        { """{"type":"importReport","session":"0123456789abcdef","flattenedTables":0,"droppedImages":0,"droppedElements":0}""", typeof(ComposeEditorReportMessage) },
        { """{"type":"imagePasted","session":"0123456789abcdef","name":"a.png","mimeType":"image/png","data":"iVBORw0KGgo="}""", typeof(ComposeEditorImagePastedMessage) },
        { """{"type":"filesDropped","session":"0123456789abcdef"}""", typeof(ComposeEditorFilesDroppedMessage) },
        { """{"type":"focusLeave","session":"0123456789abcdef","direction":"previous"}""", typeof(ComposeEditorFocusLeaveMessage) },
        { """{"type":"requestConfirm","session":"0123456789abcdef","action":"makeQuoteEditable"}""", typeof(ComposeEditorConfirmMessage) },
        { """{"type":"rejected","session":"0123456789abcdef","reason":"composing","rejectedType":"runCommand"}""", typeof(ComposeEditorRejectedMessage) },
        { """{"type":"rejected","session":"0123456789abcdef","reason":"invalid-payload","rejectedType":null}""", typeof(ComposeEditorRejectedMessage) },
        { """{"type":"selectedText","session":"0123456789abcdef","requestId":"r2","revision":3,"from":0,"to":4,"text":"","whole":true}""", typeof(ComposeEditorSelectedTextMessage) },
        { """{"type":"composition","session":"0123456789abcdef","composing":true}""", typeof(ComposeEditorCompositionMessage) },
    };

    [Fact]
    public void The_selection_request_carries_the_revision_and_the_request_id_and_its_reply_carries_the_range()
    {
        JsonObject request = Parse(ComposeEditorProtocol.RequestSelection(Session, 9, "r4"));
        ComposeEditorProtocol.TryRead(
            """{"type":"selectedText","session":"0123456789abcdef","requestId":"r4","revision":9,"from":3,"to":12,"text":"第一行\n第二行","whole":false}""",
            Session, out ComposeEditorMessage? reply, out _, out _);
        ComposeEditorProtocol.TryRead("""{"type":"composition","session":"0123456789abcdef","composing":false}""", Session, out ComposeEditorMessage? composition, out _, out _);

        Assert.Equal(["requestId", "revision", "session", "type"], Keys(request));
        Assert.Equal(9, (long)request["revision"]!);
        Assert.Throws<ArgumentException>(() => ComposeEditorProtocol.RequestSelection(Session, 9, "r 4"));
        Assert.Equal(new ComposeEditorTextRange(9, "r4", 3, 12, "第一行\n第二行", false), Assert.IsType<ComposeEditorSelectedTextMessage>(reply).Range);
        Assert.False(Assert.IsType<ComposeEditorCompositionMessage>(composition).IsComposing);
    }

    [Fact]
    public void Replacing_and_inserting_carry_only_plain_text_with_line_feeds_and_tabs()
    {
        Assert.Equal("""{"range":"r3","expected":"","text":"您好：\n\n謝謝。\t"}""", ComposeEditorCommand.ReplaceRange("r3", string.Empty, "您好：\n\n謝謝。\t").ArgumentsJson);
        Assert.Equal("""{"text":"x"}""", ComposeEditorCommand.InsertText("x").ArgumentsJson);
        Assert.True(ComposeEditorCommand.IsValidText("a\nb"));
        Assert.False(ComposeEditorCommand.IsValidText("a\r\nb"));
        Assert.False(ComposeEditorCommand.IsValidText(string.Empty));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.ReplaceRange("r 3", "a", "b"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.ReplaceRange("r3", "a", string.Empty));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.ReplaceRange("r3", "a", "b\u0000c"));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.ReplaceRange("r3", "a", new string('x', ComposeEditorCommand.MaxTextLength + 1)));
        Assert.Throws<ArgumentException>(() => ComposeEditorCommand.InsertText("a\rb"));
    }

    [Theory]
    [MemberData(nameof(ValidEditorMessages))]
    public void Every_editor_message_type_is_read(string json, Type expected)
    {
        Assert.True(ComposeEditorProtocol.TryRead(json, Session, out ComposeEditorMessage? message, out _, out _));
        Assert.IsType(expected, message);
    }

    [Fact]
    public void Read_messages_carry_their_values()
    {
        ComposeEditorProtocol.TryRead(
            """{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":3,"doc":{"type":"doc","content":[{"type":"paragraph"}]},"html":"<div>中</div>","text":"中","userText":"中","unfilledVariables":2}""",
            Session, out ComposeEditorMessage? content, out _, out _);
        ComposeEditorProtocol.TryRead(
            """{"type":"imagePasted","session":"0123456789abcdef","name":"a.png","mimeType":"image/png","data":"iVBORw0KGgo="}""",
            Session, out ComposeEditorMessage? image, out _, out _);
        ComposeEditorProtocol.TryRead(
            """{"type":"selection","session":"0123456789abcdef","focused":true,"marks":["bold","link"],"color":"c2","size":"small","align":null,"blocks":["paragraph","listItem"],"link":"https://example.com/","canUndo":true,"canRedo":false,"inVariable":true}""",
            Session, out ComposeEditorMessage? selection, out _, out _);

        ComposeEditorContentMessage read = Assert.IsType<ComposeEditorContentMessage>(content);
        Assert.Equal("r1", read.RequestId);
        Assert.Equal(new ComposeEditorContent(3, """{"type":"doc","content":[{"type":"paragraph"}]}""", "<div>中</div>", "中", "中", 2), read.Content);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], Assert.IsType<ComposeEditorImagePastedMessage>(image).Image.Data.ToArray());
        ComposeEditorSelection state = Assert.IsType<ComposeEditorSelectionMessage>(selection).Selection;
        Assert.Equal(["bold", "link"], state.Marks);
        Assert.Equal(("c2", "small", (string?)null, "https://example.com/"), (state.Color, state.Size, state.Align, state.Link));
        Assert.Equal(["paragraph", "listItem"], state.Blocks);
        Assert.True(state.InVariable);
    }

    [Theory]
    [InlineData("not json", ComposeEditorMessageProblem.Malformed)]
    [InlineData("[]", ComposeEditorMessageProblem.Malformed)]
    [InlineData("""{"session":"0123456789abcdef"}""", ComposeEditorMessageProblem.Malformed)]
    [InlineData("""{"type":3,"session":"0123456789abcdef"}""", ComposeEditorMessageProblem.Malformed)]
    [InlineData("""{"type":"ready","type":"ready","session":"0123456789abcdef"}""", ComposeEditorMessageProblem.Malformed)]
    [InlineData("""{"type":"documentChanged","session":"0123456789abcdef"}""", ComposeEditorMessageProblem.UnknownType)]
    [InlineData("""{"type":"init","session":"0123456789abcdef"}""", ComposeEditorMessageProblem.UnknownType)]
    [InlineData("""{"type":"ready"}""", ComposeEditorMessageProblem.WrongSession)]
    [InlineData("""{"type":"ready","session":"fedcba9876543210"}""", ComposeEditorMessageProblem.WrongSession)]
    [InlineData("""{"type":"ready","session":"0123456789abcdef","revision":0}""", ComposeEditorMessageProblem.UnexpectedFields)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":1}""", ComposeEditorMessageProblem.UnexpectedFields)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":"1","origin":"user"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":-1,"origin":"user"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":1.5,"origin":"user"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":9007199254740992,"origin":"user"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"changed","session":"0123456789abcdef","revision":1,"origin":"page"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r 1","revision":3,"doc":{},"html":"","text":"","userText":"","unfilledVariables":0}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"content","session":"0123456789abcdef","requestId":"r1","revision":3,"doc":"{}","html":"","text":"","userText":"","unfilledVariables":0}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selection","session":"0123456789abcdef","focused":1,"marks":[],"color":null,"size":null,"align":null,"blocks":[],"link":null,"canUndo":true,"canRedo":false,"inVariable":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selection","session":"0123456789abcdef","focused":true,"marks":[1],"color":null,"size":null,"align":null,"blocks":[],"link":null,"canUndo":true,"canRedo":false,"inVariable":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selection","session":"0123456789abcdef","focused":true,"marks":[],"color":"red","size":null,"align":null,"blocks":[],"link":null,"canUndo":true,"canRedo":false,"inVariable":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"pasteReport","session":"0123456789abcdef","flattenedTables":-1,"droppedImages":0,"droppedElements":0}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"imagePasted","session":"0123456789abcdef","name":"a.svg","mimeType":"image/svg+xml","data":"PHN2Zz4="}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"imagePasted","session":"0123456789abcdef","name":"a.png","mimeType":"image/png","data":"not base64!"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"imagePasted","session":"0123456789abcdef","name":"","mimeType":"image/png","data":"iVBORw0KGgo="}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"focusLeave","session":"0123456789abcdef","direction":"up"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"requestConfirm","session":"0123456789abcdef","action":"deleteAll"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"rejected","session":"0123456789abcdef","reason":"malformed","rejectedType":"init"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r1","revision":3,"from":5,"to":4,"text":"","whole":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r1","revision":3,"from":-1,"to":4,"text":"","whole":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r1","revision":3,"from":0,"to":4,"text":null,"whole":false}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"selectedText","session":"0123456789abcdef","requestId":"r1","revision":3,"from":0,"to":4,"text":""}""", ComposeEditorMessageProblem.UnexpectedFields)]
    [InlineData("""{"type":"composition","session":"0123456789abcdef","composing":"yes"}""", ComposeEditorMessageProblem.InvalidField)]
    [InlineData("""{"type":"composition","session":"0123456789abcdef","composing":true,"text":"ㄓ"}""", ComposeEditorMessageProblem.UnexpectedFields)]
    public void Invalid_editor_messages_are_not_accepted(string json, ComposeEditorMessageProblem expected)
    {
        Assert.False(ComposeEditorProtocol.TryRead(json, Session, out ComposeEditorMessage? message, out ComposeEditorMessageProblem problem, out _));
        Assert.Null(message);
        Assert.Equal(expected, problem);
    }

    [Fact]
    public void Oversized_messages_are_not_accepted()
    {
        string link = new('a', ComposeEditorProtocol.MaxSmallMessageLength);
        string selection = $$"""{"type":"selection","session":"0123456789abcdef","focused":true,"marks":[],"color":null,"size":null,"align":null,"blocks":[],"link":"{{link}}","canUndo":true,"canRedo":false,"inVariable":false}""";
        string image = Convert.ToBase64String(new byte[ComposeEditorProtocol.MaxImageBytes + 3]);
        string pasted = $$"""{"type":"imagePasted","session":"0123456789abcdef","name":"a.png","mimeType":"image/png","data":"{{image}}"}""";

        Assert.False(ComposeEditorProtocol.TryRead(selection, Session, out _, out ComposeEditorMessageProblem tooLong, out _));
        Assert.Equal(ComposeEditorMessageProblem.TooLarge, tooLong);
        Assert.False(ComposeEditorProtocol.TryRead(pasted, Session, out _, out ComposeEditorMessageProblem tooBig, out _));
        Assert.Equal(ComposeEditorMessageProblem.InvalidField, tooBig);
        Assert.False(ComposeEditorProtocol.TryRead(null, Session, out _, out ComposeEditorMessageProblem missing, out _));
        Assert.Equal(ComposeEditorMessageProblem.TooLarge, missing);
    }

    [Fact]
    public void Token_filter_drops_motion_and_anything_the_editor_would_reject()
    {
        IReadOnlyDictionary<string, string> tokens = ComposeEditorAppearance.FilterTokens(new Dictionary<string, string>
        {
            ["--md-surface-content"] = "#1A1F27",
            ["--md-overlay-scrim"] = "rgb(0 0 0 / 0.4)",
            ["--md-font-family-ui"] = "\"Segoe UI Variable\", \"Microsoft JhengHei UI\", sans-serif",
            ["--md-font-body-size"] = "14px",
            ["--md-font-body-weight"] = "400",
            ["--md-space-8"] = " 8px ",
            ["--md-motion-duration-fast"] = "120ms",
            ["--md-motion-ease-standard"] = "cubic-bezier(0.2, 0, 0, 1)",
            ["--md-shadow"] = "0 1px 2px rgba(0,0,0,.2)",
            ["--md-image"] = "url(https://example.com/a.png)",
            ["--other-color"] = "#000000",
            ["--md-Upper"] = "#000000",
        });

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["--md-surface-content"] = "#1A1F27",
                ["--md-overlay-scrim"] = "rgb(0 0 0 / 0.4)",
                ["--md-font-family-ui"] = "\"Segoe UI Variable\", \"Microsoft JhengHei UI\", sans-serif",
                ["--md-font-body-size"] = "14px",
                ["--md-font-body-weight"] = "400",
                ["--md-space-8"] = "8px",
            },
            tokens);
    }

    [Fact]
    public void Token_filter_keeps_at_most_the_number_the_editor_accepts()
    {
        IEnumerable<KeyValuePair<string, string>> many = Enumerable.Range(0, 600).Select(index => KeyValuePair.Create($"--md-t{index}", "1px"));

        IReadOnlyDictionary<string, string> tokens = ComposeEditorAppearance.FilterTokens(many);

        Assert.Equal(ComposeEditorAppearance.MaxTokens, tokens.Count);
        Assert.True(tokens.ContainsKey("--md-t0"));
        Assert.False(tokens.ContainsKey("--md-t599"));
    }

    [Theory]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("en-US", "en-US")]
    [InlineData("en", "en-US")]
    [InlineData("qps-ploc", "en-US")]
    [InlineData("", "en-US")]
    public void The_editor_language_follows_the_interface_language(string culture, string expected) =>
        Assert.Equal(expected, ComposeEditorAppearance.LanguageFor(new System.Globalization.CultureInfo(culture)));

    [Fact]
    public void The_editor_strings_have_every_protocol_key_with_their_placeholders()
    {
        IReadOnlyDictionary<string, string> strings = ComposeEditorAppearance.Strings();

        Assert.Equal(ComposeEditorProtocol.StringKeys.Order(StringComparer.Ordinal), strings.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("{alt}", strings["imageAlt"], StringComparison.Ordinal);
        Assert.Contains("{name}", strings["variablePlaceholder"], StringComparison.Ordinal);
        Assert.All(strings.Values, text => Assert.InRange(text.Length, 1, 200));
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }, "image/png")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0 }, "image/gif")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, null)]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 }, null)]
    [InlineData(new byte[0], null)]
    public void Only_png_gif_jpeg_and_webp_images_are_recognized(byte[] content, string? expected) =>
        Assert.Equal(expected, ComposeEditorImage.SniffMimeType(content));
}
