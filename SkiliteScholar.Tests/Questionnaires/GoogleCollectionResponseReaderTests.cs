using System.Net;
using System.Text.Json.Nodes;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed class GoogleCollectionResponseReaderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(150)]
    [InlineData(1500)]
    public async Task PaginatedDistinctIdentitiesWithIdenticalAnswersRemainDistinct(int count)
    {
        var rows = Enumerable.Range(0, count).Select(i => Response("response-" + i)).ToArray();
        var page = 0;
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Contains("pageSize=200", request.RequestUri!.Query);
            if (page > 0) Assert.Contains("pageToken=page-" + page, request.RequestUri.Query);
            var offset = page++ * 75;
            return Page(rows.Skip(offset).Take(75), offset + 75 < count ? "page-" + page : null);
        }));
        var result = await new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic");
        Assert.Equal(count, result.Records.Count);
        Assert.Equal(count, result.UniqueResponses.Count);
        Assert.Equal(0, result.DuplicateRecords);
        Assert.Equal(0, result.UnidentifiedRecords);
        Assert.Equal(Math.Max(1, (int)Math.Ceiling(count / 75d)), page);
        Assert.All(result.UniqueResponses, r => Assert.Equal("Same legitimate answer", r.Answers["question-1"][0]));
    }

    [Fact]
    public async Task OneHundredFiftyFetchedRecordsWithSeventeenRepeatedIdsReportOneHundredThirtyThreeUnique()
    {
        var rows = Enumerable.Range(0, 133).Select(i => Response("response-" + i))
            .Concat(Enumerable.Range(0, 17).Select(i => Response("response-" + i))).ToArray();
        using var client = new HttpClient(new Handler(_ => Page(rows)));
        var result = await new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic");
        Assert.Equal(150, result.Records.Count);
        Assert.Equal(133, result.UniqueResponses.Count);
        Assert.Equal(17, result.DuplicateRecords);
        Assert.DoesNotContain(result.UniqueResponses, r => r.RequiresReview);
    }

    [Fact]
    public async Task RepeatedPageTokenFailsInsteadOfCertifyingPartialReconciliation()
    {
        var calls = 0;
        using var client = new HttpClient(new Handler(_ => { calls++; return Page([Response("response-1")], "repeated-token"); }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LaterSubmissionWinsButSameTimestampContradictionsRequireReview()
    {
        var newer = Response("edited-response", "Corrected answer", "2026-12-29T13:00:00Z");
        using var client = new HttpClient(new Handler(_ => Page([Response("edited-response"), newer,
            Response("conflict", "First"), Response("conflict", "Second")])));
        var result = await new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic");
        Assert.Equal("Corrected answer", result.UniqueResponses.Single(r => r.ResponseId == "edited-response").Answers["question-1"][0]);
        Assert.True(result.UniqueResponses.Single(r => r.ResponseId == "conflict").RequiresReview);
        Assert.Equal(2, result.DuplicateRecords);
        Assert.Equal(4, result.Records.Count); // All original payloads remain available for private history/quarantine.
    }

    [Fact]
    public async Task MissingIdentityIsRetainedForPrivateReviewRatherThanInvented()
    {
        var row = Response("temporary"); row.Remove("responseId");
        using var client = new HttpClient(new Handler(_ => Page([row])));
        var result = await new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic");
        Assert.Empty(result.UniqueResponses);
        Assert.Equal(1, result.UnidentifiedRecords);
        Assert.True(Assert.Single(result.Records).RequiresReview);
        Assert.Contains("Same legitimate answer", result.Records[0].OriginalJson);
    }

    [Fact]
    public async Task IncrementalCursorUsesInclusiveUtcOverlapAndRawTextIsUnchanged()
    {
        const string raw = "  Māori; café\nOriginal wording  ";
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Contains("timestamp >= 2026-12-29T12:00:00Z", Uri.UnescapeDataString(request.RequestUri!.Query));
            return Page([Response("response", raw)]);
        }));
        var result = await new GoogleCollectionResponseReader(new(client)).ReadAsync("synthetic-form", "synthetic",
            new DateTime(2026, 12, 29, 12, 0, 0, 150, DateTimeKind.Utc));
        Assert.Equal(raw, Assert.Single(result.UniqueResponses).Answers["question-1"][0]);
    }

    private static JsonObject Response(string id, string value = "Same legitimate answer", string timestamp = "2026-12-29T12:00:00Z")
        => new() { ["responseId"] = id, ["createTime"] = "2026-12-29T12:00:00Z", ["lastSubmittedTime"] = timestamp,
            ["answers"] = new JsonObject { ["question-1"] = new JsonObject { ["textAnswers"] = new JsonObject
                { ["answers"] = new JsonArray(new JsonObject { ["value"] = value }) } } } };
    private static HttpResponseMessage Page(IEnumerable<JsonObject> rows, string? next = null)
        => new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject
            { ["responses"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()), ["nextPageToken"] = next }.ToJsonString()) };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(response(request));
    }
}
