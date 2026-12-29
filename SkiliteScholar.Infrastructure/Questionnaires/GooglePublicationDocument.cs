using System.Text.Json.Nodes;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>Forms REST payloads and strict read-back comparison, with no credentials or respondent data.</summary>
public static class GooglePublicationDocument
{
    public static string Title(GooglePublicationReadiness plan) => plan.Snapshot.IsSimulated
        ? GooglePublicationCompiler.SimulationLabel + " — " + plan.Snapshot.Title : plan.Snapshot.Title;

    public static string Description(GooglePublicationReadiness plan) => string.Join("\n\n",
        new[] { plan.Snapshot.Description, plan.Snapshot.Design.Introduction, plan.Snapshot.Design.Instructions,
            plan.Snapshot.Design.ConsentWording }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public static JsonObject InitialBatch(GooglePublicationReadiness plan, GooglePublicationOptions options)
    {
        if (!plan.CanPublish) throw new InvalidOperationException("Resolve publication blockers before preparing external writes.");
        var requests = new JsonArray
        {
            new JsonObject { ["updateFormInfo"] = new JsonObject { ["info"] = new JsonObject
                { ["title"] = Title(plan), ["description"] = Description(plan) }, ["updateMask"] = "title,description" } },
            new JsonObject { ["updateSettings"] = new JsonObject { ["settings"] = new JsonObject
                { ["emailCollectionType"] = options.CollectRespondentEmail ? "RESPONDER_INPUT" : "DO_NOT_COLLECT" }, ["updateMask"] = "emailCollectionType" } }
        };
        for (var index = 0; index < plan.Items.Count; index++)
            requests.Add(new JsonObject { ["createItem"] = new JsonObject { ["item"] = Item(plan.Items[index]),
                ["location"] = new JsonObject { ["index"] = index } } });
        return new() { ["requests"] = requests, ["includeFormInResponse"] = true };
    }

    /// <summary>Uses Google-assigned page IDs; never guesses navigation IDs from local identities.</summary>
    public static JsonObject RoutingBatch(GooglePublicationReadiness plan, JsonObject form)
    {
        Verify(plan, form, false);
        var requests = new JsonArray();
        var externalItems = (JsonArray)form["items"]!;
        var destinations = SectionIds(plan, externalItems);
        for (var index = 0; index < plan.Items.Count; index++)
        {
            var planned = plan.Items[index];
            if (!planned.QuestionId.HasValue || !plan.Snapshot.Design.Branches.Any(b => b.QuestionId == planned.QuestionId)) continue;
            var item = (JsonObject)externalItems[index]!.DeepClone();
            ApplyRoutes(item, planned.QuestionId.Value, plan, destinations);
            requests.Add(new JsonObject { ["updateItem"] = new JsonObject { ["item"] = item,
                ["location"] = new JsonObject { ["index"] = index }, ["updateMask"] = "questionItem.question.choiceQuestion.options" } });
        }
        var revision = form["revisionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(revision)) throw new InvalidOperationException("Google did not return a revision for guarded routing updates.");
        return new() { ["requests"] = requests, ["includeFormInResponse"] = true,
            ["writeControl"] = new JsonObject { ["requiredRevisionId"] = revision } };
    }

    /// <summary>Validates wording, ordering, types, labels, required flags and routing before publication.</summary>
    public static IReadOnlyList<GoogleExternalQuestionMap> Verify(GooglePublicationReadiness plan, JsonObject form,
        bool includeRouting, GooglePublicationOptions? options = null)
    {
        if (form["info"]?["title"]?.GetValue<string>() != Title(plan)
            || (form["info"]?["description"]?.GetValue<string>() ?? "") != Description(plan))
            throw new InvalidOperationException("The external title or instructions differ from the reviewed publication plan.");
        if (options is not null && form["settings"]?["emailCollectionType"]?.GetValue<string>()
            != (options.CollectRespondentEmail ? "RESPONDER_INPUT" : "DO_NOT_COLLECT"))
            throw new InvalidOperationException("The external email-collection setting could not be verified.");
        if (form["items"] is not JsonArray items || items.Count != plan.Items.Count)
            throw new InvalidOperationException("The external item count differs from the reviewed publication plan.");
        var sections = SectionIds(plan, items);
        var mappings = new List<GoogleExternalQuestionMap>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            var planned = plan.Items[index];
            var expected = Item(planned);
            if (includeRouting && planned.QuestionId.HasValue) ApplyRoutes(expected, planned.QuestionId.Value, plan, sections);
            if (!JsonNode.DeepEquals(Normalize(expected), Normalize(items[index])))
                throw new InvalidOperationException("An external question, section, response rule or route differs from the reviewed plan.");
            if (!planned.QuestionId.HasValue) continue;
            if (items[index]?["questionItem"]?["question"] is JsonObject question) Bind(question, null);
            else if (items[index]?["questionGroupItem"]?["questions"] is JsonArray rows)
                foreach (var row in rows.OfType<JsonObject>()) Bind(row, row["rowQuestion"]?["title"]?.GetValue<string>());
            void Bind(JsonObject questionNode, string? row)
            {
                var id = questionNode["questionId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    throw new InvalidOperationException("Google returned missing or repeated question identities. Reconcile before continuing.");
                mappings.Add(new(planned.QuestionId.Value, id, row));
            }
        }
        return mappings;
    }

    private static Dictionary<Guid, string> SectionIds(GooglePublicationReadiness plan, JsonArray externalItems)
    {
        if (externalItems.Count != plan.Items.Count) throw new InvalidOperationException("The external item count changed.");
        var sections = new Dictionary<Guid, string>();
        for (var index = 0; index < plan.Items.Count; index++)
            if (plan.Items[index] is { QuestionId: null, SectionId: { } section }
                && externalItems[index]?["pageBreakItem"] is not null)
            {
                var id = externalItems[index]?["itemId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Google did not return a navigation page identity.");
                sections.Add(section, id);
            }
        return sections;
    }

    private static void ApplyRoutes(JsonObject item, Guid questionId, GooglePublicationReadiness plan, Dictionary<Guid, string> sections)
    {
        var branches = plan.Snapshot.Design.Branches.Where(b => b.QuestionId == questionId).ToArray();
        if (branches.Length == 0) return;
        if (item["questionItem"]?["question"]?["choiceQuestion"]?["options"] is not JsonArray choices)
            throw new InvalidOperationException("A reviewed navigation source has no compatible external discrete choices.");
        foreach (var choice in choices.OfType<JsonObject>())
        {
            var branch = branches.SingleOrDefault(b => b.Answer == choice["value"]?.GetValue<string>());
            choice.Remove("goToAction"); choice.Remove("goToSectionId");
            if (branch?.EndParticipation == true) choice["goToAction"] = "SUBMIT_FORM";
            else if (branch?.DestinationSectionId is { } section)
                choice["goToSectionId"] = sections.TryGetValue(section, out var destination) ? destination
                    : throw new InvalidOperationException("The reviewed destination has no verified Google page identity.");
            else choice["goToAction"] = "NEXT_SECTION";
        }
    }

    private static JsonObject Item(GoogleFormPlannedItem item)
    {
        var result = JsonNode.Parse(item.PayloadJson)!.AsObject();
        result["title"] = item.Title;
        if (!string.IsNullOrEmpty(item.Description)) result["description"] = item.Description;
        return result;
    }

    private static JsonNode? Normalize(JsonNode? value)
    {
        if (value is JsonArray array) return new JsonArray(array.Select(Normalize).ToArray());
        if (value is not JsonObject obj) return value?.DeepClone();
        var result = new JsonObject();
        foreach (var (key, child) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (key is "itemId" or "questionId" || child is null) continue;
            if (child is JsonValue scalar && (key is "description" && scalar.TryGetValue<string>(out var text) && text == ""
                || key is "required" or "paragraph" or "shuffle" or "includeTime" or "shuffleQuestions"
                    && scalar.TryGetValue<bool>(out var boolean) && !boolean)) continue;
            result[key] = Normalize(child);
        }
        return result;
    }
}
