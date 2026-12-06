using MailDesk.Core.Ai.Reading;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiLanguageDetectorTests
{
    public static TheoryData<string, DetectedLanguage> Samples => new()
    {
        { "各位同事好，這週五下午三點會在三樓會議室開會，請大家準備好上個月的報告，並且確認專案的時程與預算。如果有問題請先回覆這封郵件，謝謝。", DetectedLanguage.TraditionalChinese },
        { "各位同事好，这周五下午三点会在三楼会议室开会，请大家准备好上个月的报告，并且确认项目的时间与预算。如果有问题请先回复这封邮件，谢谢。", DetectedLanguage.SimplifiedChinese },
        { "お世話になっております。来週の会議の資料を添付いたしましたので、ご確認のほどよろしくお願いいたします。ご不明な点がございましたら、お気軽にお問い合わせください。", DetectedLanguage.Japanese },
        { "안녕하세요. 다음 주 회의 자료를 첨부했습니다. 확인 부탁드리며, 궁금한 점이 있으시면 언제든지 연락 주시기 바랍니다. 감사합니다.", DetectedLanguage.Korean },
        { "Hi team, please find attached the report for this quarter. Let me know if you have any questions about the numbers, and we will review them together on Friday.", DetectedLanguage.English },
        { "Bonjour à tous, veuillez trouver ci-joint le rapport du trimestre. N'hésitez pas à me contacter si vous avez des questions sur les chiffres présentés.", DetectedLanguage.OtherLatin },
        { "Hallo zusammen, anbei finden Sie den Bericht für dieses Quartal. Bei Fragen zu den Zahlen können Sie sich gerne jederzeit bei mir melden.", DetectedLanguage.OtherLatin },
        { "Hola a todos, adjunto el informe del trimestre. Si tienen alguna pregunta sobre las cifras, no duden en ponerse en contacto conmigo.", DetectedLanguage.OtherLatin },
        { "Здравствуйте, коллеги! Во вложении отчёт за этот квартал. Если у вас есть вопросы по цифрам, пожалуйста, свяжитесь со мной.", DetectedLanguage.Cyrillic },
        { "مرحبا بالجميع، مرفق تقرير هذا الربع. إذا كانت لديكم أي أسئلة حول الأرقام، يرجى التواصل معي في أي وقت ممكن.", DetectedLanguage.Other },
        { "請在 Friday 之前把 Q4 budget report 寄給我，這份報告會在下週的 board meeting 使用，謝謝大家的協助與配合。", DetectedLanguage.TraditionalChinese },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void The_main_language_is_detected_from_the_writing_system_and_common_characters(string text, DetectedLanguage expected) =>
        Assert.Equal(expected, AiLanguageDetector.Detect(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Thanks!")]
    [InlineData("好的，謝謝你的回覆。")]
    [InlineData("OK 123 456 789 !!! ??? --- ... 2026-12-15 10:00")]
    public void Text_with_fewer_than_fifty_letters_is_not_judged(string? text) => Assert.Null(AiLanguageDetector.Detect(text));

    [Fact]
    public void Exactly_fifty_letters_are_enough_to_judge()
    {
        string text = string.Join(' ', Enumerable.Repeat("the", 16)) + " ab";

        Assert.Equal(50, text.Count(char.IsLetter));
        Assert.Equal(DetectedLanguage.English, AiLanguageDetector.Detect(text));
        Assert.Null(AiLanguageDetector.Detect(text[..^1]));
    }

    [Fact]
    public void Chinese_without_any_distinguishing_character_counts_as_traditional()
    {
        string text = string.Concat(Enumerable.Repeat("今天天氣很好我人去公園", 6));

        Assert.Equal(DetectedLanguage.TraditionalChinese, AiLanguageDetector.Detect(text));
    }

    [Theory]
    [InlineData(DetectedLanguage.TraditionalChinese, "zh-Hant")]
    [InlineData(DetectedLanguage.SimplifiedChinese, "zh-Hans")]
    [InlineData(DetectedLanguage.Japanese, "ja")]
    [InlineData(DetectedLanguage.Korean, "ko")]
    [InlineData(DetectedLanguage.English, "en")]
    [InlineData(DetectedLanguage.OtherLatin, "latin")]
    [InlineData(DetectedLanguage.Cyrillic, "cyrillic")]
    [InlineData(DetectedLanguage.Other, "other")]
    public void Every_language_has_a_stable_code(DetectedLanguage language, string code) => Assert.Equal(code, AiLanguageDetector.Code(language));
}
