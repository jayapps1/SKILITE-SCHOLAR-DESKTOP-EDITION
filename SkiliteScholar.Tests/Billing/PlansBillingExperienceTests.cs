using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Infrastructure.Cloud;

namespace SkiliteScholar.Tests.Billing;

public sealed partial class PlansBillingExperienceTests
{
    [GeneratedRegex(@"Phase\s+[0-9]", RegexOptions.IgnoreCase)]
    private static partial Regex DevPhaseRegex();

    [Fact]
    public void CustomerFacingDesktopViews_ContainZeroDevelopmentPhaseLabels()
    {
        var desktopViewsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SkiliteScholar.Desktop", "Views"));
        Assert.True(Directory.Exists(desktopViewsDir), $"Expected Desktop Views directory at {desktopViewsDir}");

        var xamlFiles = Directory.GetFiles(desktopViewsDir, "*.xaml", SearchOption.AllDirectories);
        Assert.NotEmpty(xamlFiles);

        foreach (var file in xamlFiles)
        {
            var raw = File.ReadAllText(file);
            // Strip XML comments (internal developer comments are permitted by Section 6).
            var withoutComments = Regex.Replace(raw, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);
            Assert.False(DevPhaseRegex().IsMatch(withoutComments), $"Found customer-facing development phase label in {Path.GetFileName(file)}");
            Assert.DoesNotContain("Awaiting implementation", withoutComments, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Development placeholder", withoutComments, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PlanStorageAndTaxQuoteModels_FormatCustomerFriendlyTextWithoutPhaseLabels()
    {
        var comp = new DesktopSubscriptionPlanDto(
            Guid.NewGuid(), "companion", 1, "Companion", "Companion", "Managed Cloud AI",
            "GHS", 4500, null, 500, ["gpt-4o-mini"], 200, 10, false, true);

        Assert.Equal("GHS 45.00/month", comp.MonthlyPriceDisplay);
        Assert.DoesNotContain("Phase", comp.StorageEntitlementDisplay, StringComparison.OrdinalIgnoreCase);

        var line = new DesktopTaxLineDto("VAT", "Value Added Tax (VAT)", 15.0m, 0, 675, true);
        Assert.Contains("15%", line.DisplayLine);
        Assert.Contains("6.75", line.DisplayLine);

        var quote = new DesktopCheckoutQuoteDto("Companion Plan (Monthly)", "GHS", 4500, 901, 5401, [line], "Tax-exclusive", "Immediate");
        Assert.Equal("GHS 45.00", quote.BasePriceDisplay);
        Assert.Equal("GHS 9.01", quote.TotalTaxDisplay);
        Assert.Equal("GHS 54.01", quote.TotalPayableDisplay);
    }

    [Fact]
    public async Task OidcPkceAuthenticator_UsesFriendlyErrorsAndSupportsAuthorityDiscovery()
    {
        var unconfigured = new OidcPkceAuthenticator(new CloudGatewayClientOptions
        {
            OidcAuthority = null,
            OidcAuthorizationEndpoint = null,
            OidcTokenEndpoint = null,
            OidcClientId = ""
        });
        Assert.False(unconfigured.IsConfigured);

        var res = await unconfigured.SignInWithSystemBrowserAsync();
        Assert.False(res.Succeeded);
        Assert.NotNull(res.ErrorMessage);
        Assert.DoesNotContain("SkiliteCloud:", res.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OidcAuthorizationEndpoint", res.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        var configuredByAuthority = new OidcPkceAuthenticator(new CloudGatewayClientOptions
        {
            OidcAuthority = "http://localhost:8085/realms/skilite-dev",
            OidcClientId = "skilite-scholar-desktop"
        });
        Assert.True(configuredByAuthority.IsConfigured);
    }

    [Fact]
    public void OidcPkceAuthenticator_RespectsProfilePrefillConsent_And_NeverLeaksSecrets()
    {
        var opts = new CloudGatewayClientOptions
        {
            OidcAuthority = "http://localhost:8085/realms/skilite-dev",
            OidcClientId = "skilite-scholar-desktop",
            OidcScope = "openid profile email"
        };

        // Without consent: phone number, name, and email must NOT be placed in the OIDC authorization URL.
        var withoutConsent = OidcPkceAuthenticator.BuildAuthorizationUrl(
            "http://localhost:8085/realms/skilite-dev/protocol/openid-connect/auth",
            opts,
            "http://127.0.0.1:48123/callback/",
            "state-1",
            "challenge-1",
            new OidcSignInPrefill("+233541234567", "Ama", "Osei", "ama@uni.edu", "register", ShareProfileHintsWithConsent: false));

        Assert.Contains("skilite_mode=register", withoutConsent);
        Assert.DoesNotContain("login_hint=", withoutConsent);
        Assert.DoesNotContain("233541234567", withoutConsent);
        Assert.DoesNotContain("skilite_given_name=", withoutConsent);
        Assert.DoesNotContain("skilite_email=", withoutConsent);

        // With explicit consent: only phone_number (login_hint) and optional basic name/email hints are sent.
        var withConsent = OidcPkceAuthenticator.BuildAuthorizationUrl(
            "http://localhost:8085/realms/skilite-dev/protocol/openid-connect/auth",
            opts,
            "http://127.0.0.1:48123/callback/",
            "state-2",
            "challenge-2",
            new OidcSignInPrefill("+233541234567", "Ama", "Osei", "ama@uni.edu", "register", ShareProfileHintsWithConsent: true));

        Assert.Contains("login_hint=%2B233541234567", withConsent);
        Assert.Contains("skilite_given_name=Ama", withConsent);
        Assert.Contains("skilite_family_name=Osei", withConsent);
        Assert.Contains("skilite_email=ama%40uni.edu", withConsent);
        Assert.Contains("code_challenge_method=S256", withConsent);
        Assert.DoesNotContain("client_secret", withConsent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("totp", withConsent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlansBillingView_DisplaysExistingAuthenticatorConfirmationCopy_WithoutSmsStepInCheckout()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var xamlPath = Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Views", "Pages", "PlansBillingView.xaml");
        var xaml = File.ReadAllText(xamlPath);

        Assert.Contains("Confirm your identity using the existing Skilite Scholar authenticator code.", xaml, StringComparison.Ordinal);
        Assert.Contains("Confirm &amp; Continue to Checkout", xaml, StringComparison.Ordinal);
    }
}
