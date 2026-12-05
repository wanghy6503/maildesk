using MailDesk.Core.Compose;

namespace MailDesk.Core.Tests.Compose;

public sealed class DraftSubjectTests
{
    [Theory]
    [InlineData("Hello", "Re: Hello")]
    [InlineData("Re: Hello", "Re: Hello")]
    [InlineData("RE: Hello", "Re: Hello")]
    [InlineData("re:Hello", "Re: Hello")]
    [InlineData("Re: Fwd: AW: 標題", "Re: 標題")]
    [InlineData("Re : Re: Re:  Hello", "Re: Hello")]
    [InlineData("RE：標題", "Re: 標題")]
    [InlineData("回覆：轉寄: 會議", "Re: 會議")]
    [InlineData("回复：答复：转发：会议", "Re: 会议")]
    [InlineData("轉送: 轉發：Sv: Vs: Tr: Rv: Antw: Wg: Fw: x", "Re: x")]
    [InlineData("Re:", "Re:")]
    [InlineData("Re: Fwd:", "Re:")]
    [InlineData("", "Re:")]
    [InlineData("   ", "Re:")]
    [InlineData("Reply needed", "Re: Reply needed")]
    [InlineData("Return of the report", "Re: Return of the report")]
    [InlineData("Status: done", "Re: Status: done")]
    [InlineData("Hello Re: there", "Re: Hello Re: there")]
    public void Reply_subject_strips_known_prefixes_repeatedly_and_adds_Re(string subject, string expected)
    {
        Assert.Equal(expected, DraftSubject.ForReply(subject));
    }

    [Theory]
    [InlineData("Hello", "Fwd: Hello")]
    [InlineData("Re: Hello", "Fwd: Hello")]
    [InlineData("FW: Hello", "Fwd: Hello")]
    [InlineData("Fwd:", "Fwd:")]
    [InlineData("", "Fwd:")]
    public void Forward_subject_strips_known_prefixes_and_adds_Fwd(string subject, string expected)
    {
        Assert.Equal(expected, DraftSubject.ForForward(subject));
    }
}
