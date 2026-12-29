using System.Text;
using System.Text.Json.Nodes;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>Compares only instrument structure. Respondents, credentials and collection payloads are never inputs.</summary>
public static class GoogleCollectionStructureComparison
{
    private sealed record Field(string Title, string Definition, string Options, string Routing, string Validation, int Position);

    public static IReadOnlyList<GoogleStructureChange> Compare(string publishedJson, string currentJson)
    {
        var old = Flatten(JsonNode.Parse(publishedJson)!.AsObject());
        var current = Flatten(JsonNode.Parse(currentJson)!.AsObject());
        var changes = new List<GoogleStructureChange>();
        foreach (var key in old.Keys.Union(current.Keys, StringComparer.Ordinal))
        {
            old.TryGetValue(key, out var before); current.TryGetValue(key, out var after);
            if (before is null) changes.Add(new("External vs published", "Added question or section", "", after!.Title, false, false, false));
            else if (after is null) changes.Add(new("External vs published", "Removed question or section", before.Title, "", false, false, false));
            else if (before != after) changes.Add(new("External vs published", "Modified question, section or order", before.Title, after.Title,
                before.Options != after.Options, before.Routing != after.Routing || before.Position != after.Position, before.Validation != after.Validation));
        }
        return changes;
    }

    public static string Preview(string json)
    {
        var form = JsonNode.Parse(json)!.AsObject();
        var result = new StringBuilder();
        result.AppendLine(form["info"]?["title"]?.GetValue<string>() ?? "External instrument");
        result.AppendLine(form["info"]?["description"]?.GetValue<string>() ?? "");
        foreach (var field in Flatten(form).Values.OrderBy(f => f.Position))
        {
            result.AppendLine(field.Title);
            if (field.Options.Length > 0) result.AppendLine("Response options: " + field.Options);
            if (field.Routing.Length > 0) result.AppendLine("Routing: " + field.Routing);
            if (field.Validation.Length > 0) result.AppendLine("Response rules: " + field.Validation);
        }
        return result.ToString();
    }

    private static Dictionary<string, Field> Flatten(JsonObject form)
    {
        var result = new Dictionary<string, Field>(StringComparer.Ordinal);
        result["form-info"] = new(form["info"]?["title"]?.GetValue<string>() ?? "", form["info"]?["description"]?.ToJsonString() ?? "", "", "", "", -1);
        if (form["items"] is not JsonArray items) return result;
        var sectionTitles = items.OfType<JsonObject>().Where(i => i["pageBreakItem"] is not null && i["itemId"] is not null)
            .ToDictionary(i => i["itemId"]!.GetValue<string>(), i => i["title"]?.GetValue<string>() ?? "Untitled section", StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index] is not JsonObject item) continue;
            var title = item["title"]?.GetValue<string>() ?? "Untitled external item";
            if (item["questionItem"]?["question"] is JsonObject question) AddQuestion(question, title, null);
            else if (item["questionGroupItem"] is JsonObject group && group["questions"] is JsonArray rows)
                foreach (var row in rows.OfType<JsonObject>()) AddQuestion(row, title + " / " + row["rowQuestion"]?["title"]?.GetValue<string>(), group["grid"]?["columns"]);
            else
            {
                var key = "item:" + (item["itemId"]?.GetValue<string>() ?? index.ToString());
                result[key] = new(title, item.ToJsonString(), "", "", "", index);
            }
            void AddQuestion(JsonObject question, string label, JsonNode? gridColumns)
            {
                var key = "question:" + (question["questionId"]?.GetValue<string>() ?? "unidentified-" + index);
                var choice = question["choiceQuestion"] ?? gridColumns;
                var options = choice?["options"] is JsonArray values ? string.Join(" | ", values.Select(v => v?["value"]?.GetValue<string>())) : "";
                var routes = choice?["options"] is JsonArray choices ? string.Join(" | ", choices.Select(v =>
                    v?["goToAction"]?.GetValue<string>() ?? (v?["goToSectionId"]?.GetValue<string>() is { } destination
                        ? sectionTitles.GetValueOrDefault(destination, "Unrecognised destination section") : "Continue"))) : "";
                var rules = new JsonObject { ["required"] = question["required"]?.DeepClone() ?? JsonValue.Create(false),
                    ["text"] = question["textQuestion"]?.DeepClone(), ["date"] = question["dateQuestion"]?.DeepClone(), ["scale"] = question["scaleQuestion"]?.DeepClone() };
                result[key] = new(label, question.ToJsonString() + (gridColumns?.ToJsonString() ?? ""), options, routes, rules.ToJsonString(), index);
            }
        }
        return result;
    }
}
