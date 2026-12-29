using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>Private transport data. These objects must never be passed to AI, application logs or instrument exports.</summary>
public sealed record GoogleIncomingCollectionResponse(string? ResponseId, DateTime? SubmittedUtc,
    DateTime? LastSubmittedUtc, IReadOnlyDictionary<string, string[]> Answers, string OriginalJson,
    bool RequiresReview, string? ReviewReason);

public sealed record GoogleCollectionResponseRetrieval(IReadOnlyList<GoogleIncomingCollectionResponse> Records,
    IReadOnlyList<GoogleIncomingCollectionResponse> UniqueResponses, int DuplicateRecords, int UnidentifiedRecords,
    DateTime? LatestTimestampUtc);

/// <summary>Retrieves every page or fails; a safety cap is never represented as a complete reconciliation.</summary>
public sealed class GoogleCollectionResponseReader(GoogleCollectionTransport transport)
{
    public async Task<GoogleCollectionResponseRetrieval> ReadAsync(string formId, string accessToken,
        DateTime? inclusiveCursorUtc = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(formId) || formId.Length > 200 || formId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("A valid Google form identity is required.", nameof(formId));
        var records = new List<GoogleIncomingCollectionResponse>();
        long receivedBytes = 0;
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? pageToken = null;
        for (var page = 0; ; page++)
        {
            if (page >= 500) throw new InvalidOperationException("Response retrieval exceeded its page safety limit. No partial reconciliation is permitted.");
            var endpoint = "https://forms.googleapis.com/v1/forms/" + formId + "/responses?pageSize=200";
            if (pageToken is not null) endpoint += "&pageToken=" + Uri.EscapeDataString(pageToken);
            if (inclusiveCursorUtc.HasValue)
                endpoint += "&filter=" + Uri.EscapeDataString("timestamp >= " + inclusiveCursorUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            using var result = await transport.SendAsync(HttpMethod.Get, new(endpoint), accessToken, cancellationToken: cancellationToken).ConfigureAwait(false);
            var body = JsonNode.Parse(result.RootElement.GetRawText())!.AsObject();
            if (body["responses"] is not null && body["responses"] is not JsonArray)
                throw new InvalidOperationException("Google returned an invalid response-page shape. No partial reconciliation is permitted.");
            if (body["responses"] is JsonArray responses)
                foreach (var node in responses)
                {
                    var parsed = Parse(node);
                    receivedBytes += Encoding.UTF8.GetByteCount(parsed.OriginalJson);
                    if (receivedBytes > 128L * 1024 * 1024)
                        throw new InvalidOperationException("The response batch exceeded its safe in-memory size. No truncated or partial reconciliation was accepted.");
                    records.Add(parsed);
                }
            pageToken = body["nextPageToken"]?.GetValue<string>();
            if (string.IsNullOrEmpty(pageToken)) break;
            if (!tokens.Add(pageToken)) throw new InvalidOperationException("Google repeated a response page token. No partial reconciliation is permitted.");
        }
        var identified = records.Where(r => r.ResponseId is not null).GroupBy(r => r.ResponseId!, StringComparer.Ordinal).ToArray();
        var unique = identified.Select(group =>
        {
            var latest = group.OrderByDescending(r => r.LastSubmittedUtc ?? r.SubmittedUtc).First();
            var sameTime = group.Where(r => (r.LastSubmittedUtc ?? r.SubmittedUtc) == (latest.LastSubmittedUtc ?? latest.SubmittedUtc));
            if (sameTime.Any(r => !SameAnswers(r.Answers, latest.Answers)))
                return latest with { RequiresReview = true, ReviewReason = "Repeated response identity has contradictory answers at the same external timestamp." };
            return latest;
        }).ToArray();
        return new(records, unique, identified.Sum(g => g.Count() - 1), records.Count(r => r.ResponseId is null),
            records.Select(r => r.LastSubmittedUtc ?? r.SubmittedUtc).Where(t => t.HasValue).Max());
    }

    private static GoogleIncomingCollectionResponse Parse(JsonNode? node)
    {
        if (node is not JsonObject record)
            return new(null, null, null, new Dictionary<string, string[]>(), node?.ToJsonString() ?? "null", true, "The incoming record is not a response object.");
        var review = false;
        string? reason = null;
        void Invalid(string message) { review = true; reason = message; }
        string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
        var responseId = Text(record["responseId"]);
        if (string.IsNullOrWhiteSpace(responseId) || responseId.Length > 200)
        { responseId = null; Invalid("The incoming response identity is missing or exceeds supported storage."); }
        DateTime? Timestamp(JsonNode? value)
        {
            var text = Text(value);
            if (text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
                return timestamp.UtcDateTime;
            Invalid("An incoming response timestamp is missing or unreadable."); return null;
        }
        var created = Timestamp(record["createTime"]);
        var updated = Timestamp(record["lastSubmittedTime"]);
        var answers = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (record["answers"] is JsonObject answerMap)
        {
            foreach (var (id, answer) in answerMap)
            {
                if (answer is not JsonObject answerObject || answerObject["textAnswers"] is not JsonObject textAnswers
                    || textAnswers["answers"] is not JsonArray values)
                { Invalid("An incoming answer has an unsupported external representation."); continue; }
                var strings = values.Select(v => v is JsonObject valueObject ? Text(valueObject["value"]) : null).ToArray();
                if (strings.Any(s => s is null)) { Invalid("An incoming answer is not text."); continue; }
                answers[id] = strings.Select(s => s!).ToArray();
            }
        }
        else if (record["answers"] is not null) Invalid("The incoming answer map has an unsupported shape.");
        return new(responseId, created, updated, answers, record.ToJsonString(), review, reason);
    }

    private static bool SameAnswers(IReadOnlyDictionary<string, string[]> left, IReadOnlyDictionary<string, string[]> right)
        => left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var values) && pair.Value.SequenceEqual(values, StringComparer.Ordinal));
}
