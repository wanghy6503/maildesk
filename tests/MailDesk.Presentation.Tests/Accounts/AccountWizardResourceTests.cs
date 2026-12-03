using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>精靈呈現的每一段文字都來自資源檔，英文版本完整，而且每個會出現在畫面上的列舉值都有對應的說明。</summary>
public sealed partial class AccountWizardResourceTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    public static TheoryData<string> RequiredKeys()
    {
        var keys = new TheoryData<string>();
        foreach (MailErrorReason reason in Enum.GetValues<MailErrorReason>())
        {
            keys.Add("ErrorReason_" + reason);
            keys.Add("ErrorAdvice_" + reason);
        }

        foreach (MailProviderDescriptor provider in MailProviders.All)
        {
            keys.Add(provider.SetupHelpResourceKey);
        }

        foreach (OAuthClientImportProblem problem in Enum.GetValues<OAuthClientImportProblem>())
        {
            keys.Add("ImportProblem_" + problem);
        }

        foreach (OAuthProvider provider in Enum.GetValues<OAuthProvider>())
        {
            keys.Add("ImportIntro_" + provider);
            keys.Add("ImportSteps_" + provider);
            keys.Add("OpenConsole_" + provider);
        }

        foreach (AccountWizardStep step in Enum.GetValues<AccountWizardStep>())
        {
            keys.Add("Step_" + step);
        }

        foreach (ConnectionSecurity security in Enum.GetValues<ConnectionSecurity>())
        {
            keys.Add("Security_" + security);
        }

        foreach (ServerCheckStatus status in Enum.GetValues<ServerCheckStatus>())
        {
            keys.Add("ServerStatus_" + status);
        }

        foreach (CertificateProblems problem in Enum.GetValues<CertificateProblems>().Where(problem => problem != CertificateProblems.None))
        {
            keys.Add("CertificateProblem_" + problem);
        }

        return keys;
    }

    [Fact]
    public void English_resources_have_exactly_the_same_keys_and_placeholders()
    {
        SortedSet<string> neutral = WizardResources.Keys(CultureInfo.InvariantCulture);

        Assert.Equal(neutral, WizardResources.Keys(English));
        Assert.All(neutral, key => Assert.Equal(Placeholders(WizardResources.Text(key)), Placeholders(WizardResources.Text(key, English))));
    }

    [Theory]
    [MemberData(nameof(RequiredKeys))]
    public void Every_reason_provider_step_and_state_shown_by_the_wizard_has_text_in_both_languages(string key)
    {
        Assert.False(string.IsNullOrWhiteSpace(WizardResources.Text(key)));
        Assert.False(string.IsNullOrWhiteSpace(WizardResources.Text(key, English)));
    }

    [Fact]
    public async Task The_wizard_text_follows_the_interface_language()
    {
        using CultureScope culture = CultureScope.English();
        var harness = new WizardHarness();
        harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(new MailError(MailErrorReason.TimedOut), null));

        await harness.SubmitManualAsync();

        Assert.Equal(WizardResources.Text("Step_CheckResult", English), harness.Wizard.StepTitle);
        Assert.Equal(WizardResources.Text("IncomingServer", English), harness.Wizard.IncomingCheck.Title);
        Assert.Equal(WizardResources.Text("ErrorReason_TimedOut", English), harness.Wizard.IncomingCheck.ReasonText);
        Assert.Equal(WizardResources.Text("ServerStatus_Succeeded", English), harness.Wizard.OutgoingCheck.StatusText);
        Assert.Equal(WizardResources.Text("ProviderAutomatic", English), harness.Wizard.ProviderOptions[0].Label);
    }

    private static string[] Placeholders(string text) => [.. PlaceholderPattern().Matches(text).Select(match => match.Value).Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderPattern();
}
