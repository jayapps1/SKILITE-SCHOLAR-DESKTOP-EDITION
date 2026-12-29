using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>
/// Compiles only documented Forms REST representations. Unsupported validation is blocking;
/// warnings never silently waive a change in measurement or respondent interpretation.
/// </summary>
public static class GooglePublicationCompiler
{
    public const string SimulationLabel = "SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Builds a structure-only plan without any provider call, response serialization or AI dependency.</summary>
    public static GooglePublicationReadiness Assess(Guid workspaceId, QuestionnaireDetailDto questionnaire,
        QuestionnaireInstrumentDesign design, GooglePublicationOptions options, string destinationAccount,
        IReadOnlySet<Guid>? unsupportedExternalQuestions = null)
    {
        var findings = new List<GoogleCompatibilityFinding>();
        var items = new List<GoogleFormPlannedItem>();
        void Block(string code, string message, Guid? question = null) => findings.Add(new(code, GoogleCompatibilitySeverity.Blocking, message, question));
        void Warn(string code, string message, Guid? question = null) => findings.Add(new(code, GoogleCompatibilitySeverity.Warning, message, question, true));
        // Imported/corrupt design metadata must produce a reviewable blocker rather than an
        // ambiguous SingleOrDefault failure or an arbitrarily selected publication definition.
        var ambiguousIdentity = questionnaire.Questions.Select(q => q.Id).Distinct().Count() != questionnaire.Questions.Count
            || design.Items.Select(i => i.QuestionId).Distinct().Count() != design.Items.Count
            || design.Sections.Select(s => s.Id).Distinct().Count() != design.Sections.Count;
        if (ambiguousIdentity)
        {
            Block("AmbiguousIdentity", "Resolve duplicate question, item or section identities before publication.");
            var blockedSnapshot = new GoogleInstrumentSnapshot(questionnaire.Id, questionnaire.DatasetRevision,
                questionnaire.Title, questionnaire.Description, questionnaire.TargetPopulation, questionnaire.ResearchPurpose,
                questionnaire.IsSimulated, design, questionnaire.Questions);
            return new(workspaceId, questionnaire.Id, questionnaire.DatasetRevision, destinationAccount,
                Hash(new { workspaceId, destinationAccount, blockedSnapshot, options }), "", "", blockedSnapshot, [], findings);
        }
        if (questionnaire.Status == QuestionnaireStatus.Archived) Block("Archived", "Restore the instrument before publication.");
        if (questionnaire.InstrumentApproval is not (InstrumentApprovalState.Approved or InstrumentApprovalState.ReadyForCollection))
            Block("ApprovalRequired", "Approve the current saved instrument before publication. Local approval is not ethics approval.");
        if (string.IsNullOrWhiteSpace(destinationAccount)) Block("AccountIdentity", "Reconnect Google and verify the destination account identity.");
        if (questionnaire.Questions.Count == 0) Block("EmptyInstrument", "Add and approve questionnaire questions.");
        if (string.IsNullOrWhiteSpace(questionnaire.TargetPopulation)) Block("Population", "Document the target population.");
        if (string.IsNullOrWhiteSpace(questionnaire.ResearchPurpose)) Block("Purpose", "Document the instrument purpose.");
        if (string.IsNullOrWhiteSpace(design.CollectionStage) || design.CollectionStage.Equals("Undocumented", StringComparison.OrdinalIgnoreCase))
            Block("CollectionStage", "Document the research collection stage.");
        foreach (var finding in QuestionnaireQualityReview.Check(questionnaire).Concat(QuestionnaireBranching.Validate(questionnaire, design)))
            findings.Add(new("LocalValidation:" + finding.Reason,
                finding.Severity == QuestionnaireQualitySeverity.BlockingStructuralError ? GoogleCompatibilitySeverity.Blocking : GoogleCompatibilitySeverity.Warning,
                finding.Reason, finding.QuestionId, finding.Severity != QuestionnaireQualitySeverity.BlockingStructuralError));
        if (design.Items.Any(i => i.ContentReview == QuestionnaireContentReviewState.Rejected)) Block("RejectedContent", "Resolve rejected item content before publication.");
        var consent = design.Items.Where(i => i.IsConsent).ToArray();
        if (consent.Length > 1) Block("MultipleConsentGates", "Review a single explicit participation-consent gate for this publication path.");
        if (options.RequireExplicitConsent && consent.Length == 0) Block("ConsentRequired", "Configure an explicit consent question and refusal exit.");
        if (!options.RequireExplicitConsent && consent.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(options.ConsentExceptionJustification)) Block("ConsentExceptionReason", "Record the researcher justification for proceeding without an explicit consent question.");
            Warn("ConsentException", "No explicit consent question is configured. Confirm applicable institutional requirements; publication does not grant ethics approval.");
        }
        foreach (var item in consent)
        {
            var question = questionnaire.Questions.SingleOrDefault(q => q.Id == item.QuestionId);
            if (question is null) continue;
            if (!item.SectionId.HasValue || design.Items.Count(i => i.SectionId == item.SectionId) != 1)
                Block("ConsentSeparatePage", "Put consent on its own section so refusal does not request research answers on the same Google page.", question.Id);
            if (!question.IsRequired) Block("ConsentMustBeRequired", "An explicit participation-consent gate must be required.", question.Id);
            if (question.FieldRole != QuestionnaireFieldRole.ScreeningReview)
                Block("ConsentClassification", "Review consent as a screening/consent field rather than a substantive research item.", question.Id);
            if (QuestionnaireQuestionTypes.AnalysisType(question.QuestionType) is not (QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.YesNo))
                Block("ConsentDiscreteAnswer", "Use a single discrete consent answer so refusal can exit before research questions.", question.Id);
            var consentBranches = design.Branches.Where(b => b.QuestionId == question.Id).ToArray();
            if (!consentBranches.Any(b => b.EndParticipation)
                || !consentBranches.Any(b => !b.EndParticipation && b.DestinationSectionId.HasValue)
                || question.Options.Any(o => !consentBranches.Any(b => b.Answer == o.Label)))
                Block("ConsentRefusalExit", "Explicitly route each consent option: refusal must end participation and acceptance must continue to a later section.", question.Id);
            var consentOrder = design.Sections.FirstOrDefault(s => s.Id == item.SectionId)?.DisplayOrder;
            if (consentOrder.HasValue && questionnaire.Questions.Any(q => q.Id != question.Id
                && q.FieldRole == QuestionnaireFieldRole.ResearchItem
                && (design.Sections.FirstOrDefault(s => s.Id == design.Items.FirstOrDefault(i => i.QuestionId == q.Id)?.SectionId)?.DisplayOrder ?? -1) <= consentOrder))
                Block("ResearchBeforeConsent", "Move substantive research questions after the consent gate.", question.Id);
        }
        if (questionnaire.Respondents.Any(r => string.IsNullOrWhiteSpace(r.ExternalResponseId))
            && (!options.ConfirmMixedCollection || string.IsNullOrWhiteSpace(options.MixedCollectionReason)))
            Block("MixedCollection", "Existing local responses require explicit mixed-collection approval and a reason before connecting an external collection.");
        if (questionnaire.IsSimulated) Warn("Simulation", SimulationLabel + ". Confirm isolated test publication; genuine collection must remain separate.");
        if (questionnaire.Questions.Any(q => QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) == QuestionnaireQuestionType.OpenEndedText))
            Warn("CanonicalTextStorage", "The canonical dataset supports up to 4,000 characters per answer. Forms REST cannot enforce that limit; longer incoming answers are retained privately for review rather than truncated or silently imported.");
        Warn("GoogleAccess", "Google account/domain access restrictions are not changed or certified here. Disabling email collection does not certify anonymity.");
        if (options.CollectRespondentEmail) Warn("EmailCollection", "The external form will collect respondent-entered email addresses. Review privacy and consent requirements.");
        if (!string.IsNullOrWhiteSpace(design.ClosingStatement))
        {
            if (!options.ClosingAsFinalInstruction) Block("ClosingPlacement", "Forms REST cannot set a general confirmation message. Explicitly choose a final pre-submission instruction or amend the local instrument.");
            else Warn("ClosingBeforeSubmit", "The closing statement appears before submission, not as Google's post-submission confirmation message.");
        }

        void AddText(string key, string title, string? description = null, Guid? sectionId = null, bool pageBreak = false)
        {
            var body = new JsonObject { [pageBreak ? "pageBreakItem" : "textItem"] = new JsonObject() };
            items.Add(new(key, title, description, null, sectionId, body.ToJsonString()));
        }
        var sectionOrder = design.Sections.OrderBy(s => s.DisplayOrder).ToArray();
        var ordered = questionnaire.Questions.OrderBy(q =>
            design.Sections.SingleOrDefault(s => s.Id == design.Items.SingleOrDefault(i => i.QuestionId == q.Id)?.SectionId)?.DisplayOrder ?? -1)
            .ThenBy(q => q.DisplayOrder).ToArray();
        Guid? lastSection = null; var hasSection = false;
        foreach (var q in ordered)
        {
            var metadata = design.Items.SingleOrDefault(i => i.QuestionId == q.Id) ?? new(q.Id, null, QuestionnaireItemOrigin.ResearcherCreated);
            if (metadata.SectionId.HasValue && (!hasSection || metadata.SectionId != lastSection))
            {
                var section = sectionOrder.SingleOrDefault(s => s.Id == metadata.SectionId);
                if (section is not null) AddText("section:" + section.Id.ToString("N"), section.Title, section.Instructions, section.Id, hasSection || items.Count > 0);
                lastSection = metadata.SectionId; hasSection = true;
            }
            if (unsupportedExternalQuestions?.Contains(q.Id) == true)
            { Block("UnsupportedImportedType", "This imported question has an unsupported original external type. Review a faithful alternative.", q.Id); continue; }
            if (metadata.MinimumNumericValue.HasValue || metadata.MaximumNumericValue.HasValue
                || metadata.MinimumTextLength.HasValue || metadata.MaximumTextLength.HasValue)
                Block("ValidationUnavailable", "Forms REST does not expose the approved numeric/text validation. Publication is blocked rather than silently weakening it.", q.Id);
            var optionCount = QuestionnaireQuestionTypes.IsGrid(q.QuestionType) ? metadata.GridColumns.Count : q.Options.Count + (metadata.AllowOtherOption ? 1 : 0);
            var multipleSelection = QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) == QuestionnaireQuestionType.MultipleChoice
                || q.QuestionType == QuestionnaireQuestionType.CheckboxGrid;
            if (multipleSelection && (metadata.MinimumSelections > 1
                || metadata.MaximumSelections.HasValue && metadata.MaximumSelections < optionCount))
                Block("SelectionValidationUnavailable", "The approved selection-count restriction has no verified Forms REST representation.", q.Id);
            JsonObject? payload = null;
            var answer = new JsonObject { ["required"] = q.IsRequired };
            var type = QuestionnaireQuestionTypes.AnalysisType(q.QuestionType);
            if (q.QuestionType == QuestionnaireQuestionType.Ranking)
                Block("RankingUnavailable", "Ranking is not an ordinary choice question and has no faithful supported REST representation.", q.Id);
            else if (q.QuestionType == QuestionnaireQuestionType.Numeric)
                Block("NumericValidationUnavailable", "A numeric question requires verified numeric validation, which is absent from the Forms REST schema.", q.Id);
            else if (QuestionnaireQuestionTypes.IsGrid(q.QuestionType))
            {
                var rows = new JsonArray();
                foreach (var row in metadata.GridRows) rows.Add(new JsonObject { ["required"] = q.IsRequired, ["rowQuestion"] = new JsonObject { ["title"] = row } });
                payload = new JsonObject { ["questionGroupItem"] = new JsonObject { ["questions"] = rows,
                    ["grid"] = new JsonObject { ["columns"] = Choice(q.QuestionType == QuestionnaireQuestionType.CheckboxGrid ? "CHECKBOX" : "RADIO", metadata.GridColumns), ["shuffleQuestions"] = false } } };
            }
            else if (type == QuestionnaireQuestionType.OpenEndedText)
                answer["textQuestion"] = new JsonObject { ["paragraph"] = q.QuestionType != QuestionnaireQuestionType.ShortText };
            else if (type == QuestionnaireQuestionType.Date)
                answer["dateQuestion"] = new JsonObject { ["includeTime"] = false, ["includeYear"] = true };
            else if (type is QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.MultipleChoice or QuestionnaireQuestionType.YesNo or QuestionnaireQuestionType.LikertScale)
            {
                var labels = q.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label).ToArray();
                if (labels.Length < 2 || labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() != labels.Length)
                    Block("ChoiceOptions", "Provide distinct approved response options.", q.Id);
                if (type == QuestionnaireQuestionType.YesNo && !labels.SequenceEqual(new[] { "Yes", "No" }, StringComparer.OrdinalIgnoreCase))
                    Block("YesNoLabels", "This Yes/No item uses labels incompatible with the installed Yes/No response validator. Review an explicit choice alternative.", q.Id);
                if (type == QuestionnaireQuestionType.LikertScale) Warn("OrderedScale:" + q.Id, "Approved scale labels and scoring will be preserved as ordered radio choices, not replaced by a differently labelled linear scale.", q.Id);
                if (q.QuestionType == QuestionnaireQuestionType.Dropdown && metadata.AllowOtherOption)
                    Block("DropdownOther", "Forms does not support an Other option on dropdown items. Review a compatible radio alternative.", q.Id);
                if (q.QuestionType == QuestionnaireQuestionType.Dropdown && design.Branches.Any(b => b.QuestionId == q.Id))
                    Block("DropdownRouting", "Dropdown routing requires a separately verified external mapping. Use a reviewed radio alternative for this publication path.", q.Id);
                var choices = Choice(q.QuestionType == QuestionnaireQuestionType.Dropdown ? "DROP_DOWN" : type == QuestionnaireQuestionType.MultipleChoice ? "CHECKBOX" : "RADIO", labels);
                if (metadata.AllowOtherOption) ((JsonArray)choices["options"]!).Add(new JsonObject { ["value"] = metadata.OtherOptionLabel, ["isOther"] = true });
                answer["choiceQuestion"] = choices;
            }
            else Block("UnknownType", "Select a supported, faithfully represented question type.", q.Id);
            if (payload is null && answer.Count > 1) payload = new JsonObject { ["questionItem"] = new JsonObject { ["question"] = answer } };
            if (payload is not null)
            {
                var attribution = metadata.Origin == QuestionnaireItemOrigin.AdaptedPublishedInstrument
                    ? string.Join("\n", new[] { metadata.Attribution, metadata.UseRestrictions }.Where(s => !string.IsNullOrWhiteSpace(s))) : null;
                items.Add(new("question:" + q.Id.ToString("N"), q.QuestionText, attribution, q.Id, metadata.SectionId, payload.ToJsonString()));
            }
        }
        foreach (var section in sectionOrder.Where(s => design.Items.All(i => i.SectionId != s.Id)))
            Block("EmptySection:" + section.Id, "Remove or complete the empty section: " + section.Title);
        if (!string.IsNullOrWhiteSpace(design.ClosingStatement) && options.ClosingAsFinalInstruction) AddText("closing", design.ClosingStatement);
        var snapshot = new GoogleInstrumentSnapshot(questionnaire.Id, questionnaire.DatasetRevision, questionnaire.Title, questionnaire.Description,
            questionnaire.TargetPopulation, questionnaire.ResearchPurpose, questionnaire.IsSimulated, design, questionnaire.Questions);
        var measurement = Hash(new { snapshot.Population, snapshot.Purpose, snapshot.Description, design.CollectionStage, design.Introduction, design.Instructions,
            design.ConsentWording, design.ClosingStatement, design.Sections, design.Branches,
            Questions = ordered.Select(q => new { q.Id, q.QuestionText, q.QuestionType, q.IsRequired, q.ScaleMin, q.ScaleMax, q.ScaleMinLabel, q.ScaleMaxLabel,
                Options = q.Options.Select(o => new { o.Label, o.NumericValue, o.DisplayOrder }),
                SectionId = design.Items.SingleOrDefault(i => i.QuestionId == q.Id)?.SectionId,
                Rules = QuestionnaireResponseRules.Signature(design.Items.SingleOrDefault(i => i.QuestionId == q.Id)) }) });
        var fingerprint = Hash(new { workspaceId, destinationAccount, snapshot, options, items });
        var preview = QuestionnaireInstrumentRendering.PlainText(QuestionnaireInstrumentRendering.Build(questionnaire, design, QuestionnaireExportAudience.Respondent));
        return new(workspaceId, questionnaire.Id, questionnaire.DatasetRevision, destinationAccount, fingerprint, measurement, preview, snapshot, items, findings)
            { StructureFingerprint = Hash(new { questionnaire.Id, questionnaire.Title, measurement, options, items }) };
    }

    private static JsonObject Choice(string type, IEnumerable<string> labels)
    {
        var options = new JsonArray();
        foreach (var label in labels) options.Add(new JsonObject { ["value"] = label });
        return new() { ["type"] = type, ["options"] = options, ["shuffle"] = false };
    }

    /// <summary>Stable local fingerprinting; no raw response data is included by callers.</summary>
    public static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json))));
}
