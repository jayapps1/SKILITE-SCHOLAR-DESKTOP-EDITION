using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Auth;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Services;
using Xunit;

namespace SkiliteScholar.Cloud.Tests;

public sealed class DeviceProofOfPossessionTests
{
    private static (CloudDbContext Db, DeviceProofOfPossessionService PopSvc, CloudIdentityAndLinkingService IdentitySvc)
        CreateHarness()
    {
        var dbOpts = new DbContextOptionsBuilder<CloudDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        var db = new CloudDbContext(dbOpts);
        db.Database.OpenConnection();
        db.Database.EnsureCreated();

        var gwOpts = Options.Create(new CloudGatewayOptions { GrantDevTestManagedAiEntitlement = false });
        var popSvc = new DeviceProofOfPossessionService(db, gwOpts, TimeProvider.System);
        var idSvc = new CloudIdentityAndLinkingService(db, gwOpts, TimeProvider.System);
        return (db, popSvc, idSvc);
    }

    private static (string SpkiBase64, string Thumbprint, string SigBase64) SignChallenge(
        ECDsa key, Guid challengeId, string nonce, string fingerprint)
    {
        var spki = key.ExportSubjectPublicKeyInfo();
        var spkiB64 = Convert.ToBase64String(spki);
        var thumbprint = Convert.ToHexString(SHA256.HashData(spki));
        var fpHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant();
        var payload = DeviceProofOfPossessionService.BuildCanonicalPayload(challengeId, nonce, fpHash, thumbprint);
        var sig = key.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return (spkiB64, thumbprint, Convert.ToBase64String(sig));
    }

    [Fact]
    public async Task DevicePop_EnrollsNewServerIdentity_TreatsLocalPhoneAsUnverified_And_NeverAttachesExistingAccountByPhone()
    {
        var (db, popSvc, idSvc) = CreateHarness();
        await using var _ = db;

        // Pre-existing cloud account with verified phone +233541234567 and Companion tier
        var existing = await idSvc.LinkDeviceAsync(
            new VerifiedOnlineIdentity("http://localhost:8085/realms/skilite-dev", "existing-sub", "pro@uni.edu", "Existing Pro", "+233541234567", true),
            new LinkDesktopDeviceRequest("Old-PC", "fp-old"));
        var existingEntity = await db.CloudAccounts.FirstAsync(a => a.Id == existing.Account.CloudAccountId);
        existingEntity.PlanTier = CloudPlanTier.Companion;
        await db.SaveChangesAsync();

        // New desktop device enrolls via ECDSA P-256 PoP supplying the SAME local phone number as unverified profile info
        using var newDeviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var thumb = Convert.ToHexString(SHA256.HashData(newDeviceKey.ExportSubjectPublicKeyInfo()));
        var ch = await popSvc.CreateChallengeAsync(new DevicePopChallengeRequest("fp-new-device", thumb));
        var (spkiB64, _, sigB64) = SignChallenge(newDeviceKey, ch.ChallengeId, ch.Nonce, "fp-new-device");

        var enrolled = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch.ChallengeId, "New-Laptop", "fp-new-device", spkiB64, sigB64,
            DisplayName: "Researcher", Email: null, UnverifiedProfilePhone: "+233541234567"));

        Assert.True(enrolled.Succeeded);
        Assert.True(enrolled.IsNewCloudAccount);
        Assert.NotNull(enrolled.Account);
        // MUST NOT attach to existing pro account by phone number!
        Assert.NotEqual(existing.Account.CloudAccountId, enrolled.Account!.CloudAccountId);
        // Server-generated new account starts on Starter with PhoneVerified = false!
        Assert.Equal(CloudPlanTier.Starter, enrolled.Account.PlanTier);
        Assert.False(enrolled.Account.PhoneVerified);
        Assert.Null(enrolled.Account.NormalizedPhoneNumber);
    }

    [Fact]
    public async Task DevicePop_ReconnectsExistingEnrolledDevice_RejectsReplayedChallenge_And_RejectsRevokedDevice()
    {
        var (db, popSvc, idSvc) = CreateHarness();
        await using var _ = db;

        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var thumb = Convert.ToHexString(SHA256.HashData(deviceKey.ExportSubjectPublicKeyInfo()));

        // 1. Initial enrollment
        var ch1 = await popSvc.CreateChallengeAsync(new DevicePopChallengeRequest("fp-1", thumb));
        var (spki1, _, sig1) = SignChallenge(deviceKey, ch1.ChallengeId, ch1.Nonce, "fp-1");
        var first = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch1.ChallengeId, "Workstation-1", "fp-1", spki1, sig1));
        Assert.True(first.Succeeded);
        Assert.True(first.IsNewCloudAccount);

        // 2. Replaying the exact same challenge is rejected
        var replay = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch1.ChallengeId, "Workstation-1", "fp-1", spki1, sig1));
        Assert.False(replay.Succeeded);
        Assert.Equal("CHALLENGE_REPLAYED", replay.ErrorCode);

        // 3. Reconnecting with a fresh challenge and the SAME DPAPI device key resumes the EXACT existing CloudAccount
        var ch2 = await popSvc.CreateChallengeAsync(new DevicePopChallengeRequest("fp-1", thumb));
        var (spki2, _, sig2) = SignChallenge(deviceKey, ch2.ChallengeId, ch2.Nonce, "fp-1");
        var reconnected = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch2.ChallengeId, "Workstation-1", "fp-1", spki2, sig2));
        Assert.True(reconnected.Succeeded);
        Assert.False(reconnected.IsNewCloudAccount);
        Assert.Equal(first.Account!.CloudAccountId, reconnected.Account!.CloudAccountId);

        // 4. Forged signature using a different key is rejected
        using var attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ch3 = await popSvc.CreateChallengeAsync(new DevicePopChallengeRequest("fp-1", thumb));
        var (_, _, badSig) = SignChallenge(attackerKey, ch3.ChallengeId, ch3.Nonce, "fp-1");
        var forged = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch3.ChallengeId, "Workstation-1", "fp-1", spki1, badSig));
        Assert.False(forged.Succeeded);
        Assert.Equal("INVALID_SIGNATURE", forged.ErrorCode);

        // 5. Revoked device is rejected on subsequent reconnection attempts
        Assert.True(await idSvc.RevokeConnectionAsync(first.Account.CloudAccountId, first.ConnectionId!.Value));
        var ch4 = await popSvc.CreateChallengeAsync(new DevicePopChallengeRequest("fp-1", thumb));
        var (spki4, _, sig4) = SignChallenge(deviceKey, ch4.ChallengeId, ch4.Nonce, "fp-1");
        var revokedRes = await popSvc.EnrollOrAuthenticateDeviceAsync(new DevicePopAuthenticateRequest(
            ch4.ChallengeId, "Workstation-1", "fp-1", spki4, sig4));
        Assert.False(revokedRes.Succeeded);
        Assert.Equal("DEVICE_REVOKED", revokedRes.ErrorCode);
    }

    [Fact]
    public async Task HttpEndToEnd_DevicePopEnrollment_Reconnect_And_CheckoutContinuation()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"skilite_pop_e2e_{Guid.NewGuid():N}.db");
        try
        {
            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(b =>
                {
                    b.UseEnvironment("Testing");
                    b.UseSetting("CloudDatabase:Provider", "Sqlite");
                    b.UseSetting("ConnectionStrings:CloudDatabase", $"Data Source={tempDb}");
                    b.UseSetting("Paystack:UseMockGateway", "true");
                    b.UseSetting("Paystack:IsTestMode", "true");
                });

            using var client = factory.CreateClient();
            using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var thumb = Convert.ToHexString(SHA256.HashData(deviceKey.ExportSubjectPublicKeyInfo()));
            const string fp = "desktop-fp-http-e2e";

            // 1. Challenge -> ECDSA P-256 PoP Enroll (NO SMS, NO second authenticator, NO local TOTP secret uploaded)
            var chResp = await client.PostAsJsonAsync("/api/v1/account/devices/challenge", new DevicePopChallengeRequest(fp, thumb));
            chResp.EnsureSuccessStatusCode();
            var ch = (await chResp.Content.ReadFromJsonAsync<DevicePopChallengeResponse>())!;
            var (spki, _, sig) = SignChallenge(deviceKey, ch.ChallengeId, ch.Nonce, fp);

            var authResp = await client.PostAsJsonAsync("/api/v1/account/devices/authenticate-key",
                new DevicePopAuthenticateRequest(ch.ChallengeId, "Desktop-E2E", fp, spki, sig, "Ama", "ama@uni.edu", "+233541234567"));
            authResp.EnsureSuccessStatusCode();
            var auth = (await authResp.Content.ReadFromJsonAsync<DevicePopAuthenticateResponse>())!;
            Assert.True(auth.Succeeded);
            Assert.True(auth.IsNewCloudAccount);
            Assert.False(auth.Account!.PhoneVerified);

            // 2. Directly fetch plans, quote Companion, and initialize Paystack checkout using issued device token
            client.DefaultRequestHeaders.Add("X-Skilite-Device-Token", auth.DeviceSessionToken);
            var plans = (await client.GetFromJsonAsync<List<SubscriptionPlanDto>>("/api/v1/billing/plans"))!;
            var companion = plans.First(p => p.Tier == CloudPlanTier.Companion);

            var quoteResp = await client.PostAsJsonAsync("/api/v1/billing/quote",
                new CheckoutQuoteRequest(PaymentPurpose.SubscriptionUpgrade, companion.PlanDefinitionId, null, BillingCycle.Monthly));
            quoteResp.EnsureSuccessStatusCode();
            var quote = (await quoteResp.Content.ReadFromJsonAsync<CheckoutQuoteDto>())!;
            Assert.Equal(4500, quote.TaxQuote.BasePricePesewas);
            Assert.Equal(5401, quote.TaxQuote.TotalPayablePesewas);

            var initResp = await client.PostAsJsonAsync("/api/v1/billing/checkout/initialize",
                new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "ama@uni.edu", companion.PlanDefinitionId, null, BillingCycle.Monthly));
            initResp.EnsureSuccessStatusCode();
            var checkout = (await initResp.Content.ReadFromJsonAsync<InitializeCheckoutResponse>())!;
            Assert.True(checkout.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(checkout.AuthorizationUrl));

            // 3. Reconnect with same device key resumes the exact same CloudAccount
            client.DefaultRequestHeaders.Remove("X-Skilite-Device-Token");
            var ch2 = (await (await client.PostAsJsonAsync("/api/v1/account/devices/challenge", new DevicePopChallengeRequest(fp, thumb)))
                .Content.ReadFromJsonAsync<DevicePopChallengeResponse>())!;
            var (spki2, _, sig2) = SignChallenge(deviceKey, ch2.ChallengeId, ch2.Nonce, fp);
            var auth2 = (await (await client.PostAsJsonAsync("/api/v1/account/devices/authenticate-key",
                new DevicePopAuthenticateRequest(ch2.ChallengeId, "Desktop-E2E", fp, spki2, sig2)))
                .Content.ReadFromJsonAsync<DevicePopAuthenticateResponse>())!;
            Assert.True(auth2.Succeeded);
            Assert.False(auth2.IsNewCloudAccount);
            Assert.Equal(auth.Account.CloudAccountId, auth2.Account!.CloudAccountId);
        }
        finally
        {
            try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
        }
    }
}
