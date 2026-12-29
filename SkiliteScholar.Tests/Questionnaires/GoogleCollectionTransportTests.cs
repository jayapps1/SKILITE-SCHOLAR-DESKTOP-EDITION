using System.Net;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed class GoogleCollectionTransportTests
{
    private static readonly Uri Endpoint = new("https://forms.googleapis.com/v1/forms/synthetic");

    [Fact]
    public async Task ReadRateLimitHonorsBoundedRetryAndDisposesFailedResponse()
    {
        var calls = 0;
        var waits = new List<TimeSpan>();
        using var client = new HttpClient(new Handler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(calls == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
            { Content = new StringContent(calls == 1 ? "private error payload" : "{\"formId\":\"synthetic\"}") };
            if (calls == 1) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(90));
            return response;
        }));
        var transport = new GoogleCollectionTransport(client, (duration, _) => { waits.Add(duration); return Task.CompletedTask; });
        using var result = await transport.SendAsync(HttpMethod.Get, Endpoint, "synthetic-test-token");
        Assert.Equal(2, calls);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(waits));
        Assert.Equal("synthetic", result.RootElement.GetProperty("formId").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    public async Task MutationNeverRetriesAndDoesNotExposeErrorBody(HttpStatusCode status, bool uncertain)
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(_ => { calls++; return new(status) { Content = new StringContent("PRIVATE-API-PAYLOAD") }; }));
        var transport = new GoogleCollectionTransport(client);
        var error = await Assert.ThrowsAsync<GoogleCollectionTransportException>(() =>
            transport.SendAsync(HttpMethod.Post, Endpoint, "synthetic-test-token", "{}"));
        Assert.Equal(1, calls);
        Assert.Equal(uncertain, error.OutcomeUncertain);
        Assert.DoesNotContain("PRIVATE-API-PAYLOAD", error.ToString());
        Assert.DoesNotContain("synthetic-test-token", error.ToString());
    }

    [Fact]
    public async Task ExhaustedReadRetriesNeverReturnPartialSuccess()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(_ => { calls++; return new(HttpStatusCode.ServiceUnavailable); }));
        var transport = new GoogleCollectionTransport(client, (_, _) => Task.CompletedTask);
        var error = await Assert.ThrowsAsync<GoogleCollectionTransportException>(() => transport.SendAsync(HttpMethod.Get, Endpoint, "synthetic"));
        Assert.Equal(4, calls);
        Assert.False(error.OutcomeUncertain);
    }

    [Fact]
    public async Task UnknownDestinationIsRejectedBeforeCredentialsAreSent()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(_ => { calls++; return new(HttpStatusCode.OK); }));
        var transport = new GoogleCollectionTransport(client);
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(HttpMethod.Get,
            new Uri("https://forms.googleapis.com.attacker.invalid/v1/forms"), "synthetic"));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task LostMutationResponseIsUncertainAndNeverReplayed()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(_ => { calls++; throw new HttpRequestException("PRIVATE-DIAGNOSTIC"); }));
        var transport = new GoogleCollectionTransport(client);
        var error = await Assert.ThrowsAsync<GoogleCollectionTransportException>(() => transport.SendAsync(HttpMethod.Post, Endpoint, "synthetic", "{}"));
        Assert.True(error.OutcomeUncertain);
        Assert.Equal(1, calls);
        Assert.DoesNotContain("PRIVATE-DIAGNOSTIC", error.ToString());
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(response(request));
    }
}
