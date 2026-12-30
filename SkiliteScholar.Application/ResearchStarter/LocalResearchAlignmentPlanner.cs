using System.Text.RegularExpressions;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>Explainable offline recommendations. Construct matches are review cues, never probabilities or proof.</summary>
public static class LocalResearchAlignmentPlanner
{
    private static readonly (string Name, string[] Terms)[] Constructs =
    [
        ("existing practices and challenges", ["challenge", "discrepanc", "error", "delay", "existing", "current", "barrier", "difficulty"]),
        ("requirements and stakeholder needs", ["requirement", "need", "prefer", "feature", "expectation"]),
        ("usability evaluation", ["usability", "easy", "ease", "learnab", "first transaction", "navigation"]),
        ("satisfaction and service quality", ["satisf", "service", "quality", "customer", "experience"]),
        ("technical design", ["design", "architecture", "prototype", "specification"]),
        ("implementation", ["implement", "develop", "construct", "build"]),
        ("evaluation", ["evaluat", "test", "performance", "effectiveness", "assess"]),
        ("qualitative experiences", ["interview", "qualitative", "lived", "perception", "explore"]),
        ("literature and document evidence", ["literature", "document", "review", "synthesis", "archiv"]),
        ("experimental evidence", ["experiment", "laboratory", "treatment", "trial"]),
        ("observational evidence", ["observ", "fieldwork", "behaviour"])
    ];
    public static IReadOnlyList<string> IdentifyConstructs(string text) => Constructs
        .Where(c => c.Terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))).Select(c => c.Name).ToArray();
    private static HashSet<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(m => m.Value).Where(w => w.Length > 3).ToHashSet();
    public static bool Related(string a, string b) => IdentifyConstructs(a).Intersect(IdentifyConstructs(b)).Any()
        || Words(a).Intersect(Words(b)).Count() >= 2;

    public static IReadOnlyList<AlignmentSuggestion> Recommend(ResearchAlignmentInput input, ResearchPlanningTask task, Guid? selectedId = null)
    {
        var result = new List<AlignmentSuggestion>();
        var objectives = input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).ToArray();
        var questions = input.Components.Where(c => c.Kind == AlignmentComponentKind.Question).ToArray();
        var questionnaires = input.Components.Where(c => c.Kind == AlignmentComponentKind.Questionnaire).ToArray();
        var context = input.Title + " " + input.Description;
        var exploratory = input.DataCollectionStarted ? "Retrospective exploratory proposal; not an original objective. " : "Proposed planning content; researcher review required. ";
        bool Wants(params ResearchPlanningTask[] tasks) => task == ResearchPlanningTask.CompletePlan || tasks.Contains(task);
        if (Wants(ResearchPlanningTask.Aim) && !input.Components.Any(c => c.Kind == AlignmentComponentKind.Aim))
            result.Add(new(AlignmentComponentKind.Aim, $"To investigate {input.Title.TrimEnd('.')}, within the documented research scope.", exploratory + "Confirm the research problem, intended contribution and scope before approval.", AlignmentConfidence.ContextRequired));
        if (Wants(ResearchPlanningTask.CompletePlan) && !input.Components.Any(c => c.Kind == AlignmentComponentKind.Problem))
            result.Add(new(AlignmentComponentKind.Problem, $"The study will examine the documented problem concerning {input.Title.TrimEnd('.')}.", "Draft framing only: supply documented conditions, affected groups and supporting evidence; no gap or institution is asserted.", AlignmentConfidence.ContextRequired));

        if (Wants(ResearchPlanningTask.Objectives, ResearchPlanningTask.ObjectivesAndQuestions, ResearchPlanningTask.Questionnaires))
        {
            if (questions.Length > 0)
                foreach (var q in questions)
                {
                    var construct = IdentifyConstructs(q.Text).FirstOrDefault();
                    result.Add(new(AlignmentComponentKind.Objective, construct is null ? "To investigate the issue expressed in the academic question: “" + q.Text.Trim() + "”." : $"To investigate {construct} within the documented study scope.", exploratory + "Derived from the academic question; confirm construct, population and scope.", SourceId: q.Id));
                }
            else
            {
                // Cluster instrument wording, not response outcomes. Demographics are absent from analytical item components.
                var themes = input.Components.Where(c => c.Kind == AlignmentComponentKind.Item)
                    .SelectMany(i => IdentifyConstructs(i.Text)).Distinct().Take(6).ToArray();
                if (themes.Length == 0) themes = IdentifyConstructs(context).Take(4).ToArray();
                foreach (var theme in themes)
                    result.Add(new(AlignmentComponentKind.Objective, $"To investigate {theme} in the context of {input.Title.TrimEnd('.')}.", exploratory + "Grouped from research context and instrument constructs; this is not a question-per-item conversion.", AlignmentConfidence.ContextRequired));
            }
        }
        if (Wants(ResearchPlanningTask.Questions, ResearchPlanningTask.ObjectivesAndQuestions, ResearchPlanningTask.Questionnaires))
        {
            foreach (var o in objectives)
                result.Add(new(AlignmentComponentKind.Question, QuestionForObjective(o.Text), exploratory + "Academic question draft derived from this objective; specify construct, setting and feasible evidence.", SourceId: o.Id, RelatedIds: [o.Id]));
            if (objectives.Length == 0)
                foreach (var theme in input.Components.Where(c => c.Kind == AlignmentComponentKind.Item).SelectMany(c => IdentifyConstructs(c.Text)).Distinct().Take(6))
                    result.Add(new(AlignmentComponentKind.Question, $"What characterises {theme} within the documented study scope?", exploratory + "Construct-level exploratory question; approve objectives and relationships separately.", AlignmentConfidence.ContextRequired));
        }
        if (task is ResearchPlanningTask.ImproveObjective or ResearchPlanningTask.ImproveQuestion)
        {
            var selected = input.Components.SingleOrDefault(c => c.Id == selectedId && c.Kind == (task == ResearchPlanningTask.ImproveObjective ? AlignmentComponentKind.Objective : AlignmentComponentKind.Question))
                ?? throw new ArgumentException("Choose an existing objective or academic research question.");
            result.Add(new(selected.Kind, selected.Text.Trim(), "Review the construct, scope, population and evidence source; local mode does not assert a semantic rewrite.", AlignmentConfidence.ContextRequired, TargetId: selected.Id));
        }
        if (Wants(ResearchPlanningTask.Methodology))
        {
            var qualitative = (input.Components.FirstOrDefault(c => c.Kind == AlignmentComponentKind.Methodology)?.Text + context).Contains("qualitative", StringComparison.OrdinalIgnoreCase);
            result.Add(new(AlignmentComponentKind.Methodology, qualitative ? "Qualitative design: consider interviews, document analysis or observation, with explicit sampling and analysis procedures."
                : "Compare qualitative, quantitative and mixed-method designs against the objectives, available evidence, sampling and ethical requirements.", "Methodology options, not an assertion that a design or ethics approval has been adopted.", AlignmentConfidence.ContextRequired));
        }
        if (Wants(ResearchPlanningTask.Populations))
        {
            foreach (var pop in questionnaires.Select(q => q.Population).Concat(input.Components.Where(c => c.Kind == AlignmentComponentKind.Population).Select(c => (string?)c.Text)).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct())
                result.Add(new(AlignmentComponentKind.Population, pop!, "Population already documented in the research plan or instrument metadata; confirm inclusion criteria and sampling.", AlignmentConfidence.Supported));
        }
        foreach (var objective in objectives)
        {
            var constructs = IdentifyConstructs(objective.Text);
            var technical = constructs.Contains("technical design") || constructs.Contains("implementation");
            var type = constructs.Contains("technical design") ? "Design specifications and prototype review"
                : constructs.Contains("implementation") ? "Implementation records and verification"
                : constructs.Contains("experimental evidence") ? "Experimental protocol"
                : constructs.Contains("literature and document evidence") ? "Document analysis protocol"
                : constructs.Contains("observational evidence") ? "Observation protocol"
                : constructs.Contains("qualitative experiences") ? "Interview guide"
                : constructs.Contains("usability evaluation") ? "Post-use usability study"
                : constructs.Contains("evaluation") ? "Evaluation and measurement protocol"
                : input.Components.Any(c => c.Kind == AlignmentComponentKind.Methodology && c.Text.Contains("qualitative", StringComparison.OrdinalIgnoreCase)) ? "Interview guide" : "Survey or interview plan";
            var evidence = technical ? "Use appropriate design artefacts or implementation records and tests; opinion surveys alone cannot establish technical completion."
                : "Plan appropriate evidence, sampling and analysis; an instrument plan does not establish a completed objective.";
            if (task is ResearchPlanningTask.CheckAlignment or ResearchPlanningTask.CompletePlan or ResearchPlanningTask.Instruments or ResearchPlanningTask.Questionnaires)
            {
                result.Add(new(AlignmentComponentKind.Evidence, type, evidence, SourceId: objective.Id));
                if (Wants(ResearchPlanningTask.Instruments, ResearchPlanningTask.Questionnaires))
                {
                    var populations = technical ? new string?[] { "No respondent group required for artefact evidence" }
                        : questionnaires.Where(q => Related(q.Purpose ?? q.Text, objective.Text)).Select(q => q.Population)
                            .Concat(input.Components.Where(c => c.Kind == AlignmentComponentKind.Population).Select(c => (string?)c.Text)).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToArray();
                    if (populations.Length == 0) populations = ["Researcher to specify population or evidence corpus"];
                    foreach (var pop in populations)
                        result.Add(new(AlignmentComponentKind.Instrument, type, evidence, SourceId: objective.Id,
                            Instrument: new(type, pop!, objective.Text, RequiresPostUseEvidence(objective.Text) ? "After the relevant intervention or actual system use" : "As specified in the approved research design; distinguish baseline assessment from intervention evaluation",
                                [objective.Id], questions.Where(q => q.RelatedIds?.Contains(objective.Id) == true).Select(q => q.Id).ToArray(), constructs,
                                "Confirm meaning, population, sampling, stage and ethical requirements. Planned evidence is not an approved finding.")));
                }
            }
        }
        if (task is ResearchPlanningTask.CheckAlignment or ResearchPlanningTask.CompletePlan or ResearchPlanningTask.Questionnaires)
            foreach (var objective in objectives)
            {
                foreach (var q in questions.Where(q => Related(objective.Text, q.Text) && q.RelatedIds?.Contains(objective.Id) != true))
                    result.Add(new(AlignmentComponentKind.Relationship, "Link objective and academic question", "Related construct vocabulary; confirm academic meaning and study scope.", SourceId: objective.Id, TargetId: q.Id));
                foreach (var item in input.Components.Where(c => c.Kind == AlignmentComponentKind.Item && Related(objective.Text, c.Text)))
                {
                    var parent = questionnaires.Single(q => q.Id == item.ParentId);
                    var evaluation = RequiresPostUseEvidence(objective.Text);
                    var pre = !HasPostUseContext(parent.Purpose);
                    result.Add(new(AlignmentComponentKind.Relationship, "Review questionnaire evidence relationship", evaluation && pre
                        ? "Pre-implementation or undocumented-stage preferences cannot establish post-use evaluation; document administration after actual use and collect appropriate evidence."
                        : "Construct vocabulary connects this item to the objective. Confirm meaning, administration stage, population and response scale.",
                        evaluation && pre ? AlignmentConfidence.ContextRequired : AlignmentConfidence.Possible, objective.Id, item.Id));
                }
            }
        return result.Distinct().ToArray();
    }

    private static string QuestionForObjective(string objective) => IdentifyConstructs(objective).FirstOrDefault() switch
    {
        "existing practices and challenges" => "What challenges characterise existing practices within the documented study scope?",
        "requirements and stakeholder needs" => "What requirements and stakeholder needs should the study address?",
        "usability evaluation" => "How usable is the intervention or platform after actual use, according to the approved evaluation criteria?",
        "satisfaction and service quality" => "How do relevant participants describe satisfaction and service quality within the documented study scope?",
        "technical design" => "What design meets the documented requirements and constraints?",
        "implementation" => "How can the proposed design be implemented and verified against documented requirements?",
        "evaluation" => "How does the intervention perform against the approved evaluation criteria?",
        "qualitative experiences" => "How do relevant participants describe their experiences of the phenomenon under study?",
        "literature and document evidence" => "What does the selected literature or document corpus establish about the research problem?",
        "experimental evidence" => "How do the specified experimental conditions affect the outcomes defined in the approved protocol?",
        "observational evidence" => "What patterns can be observed under the conditions specified in the research design?",
        _ => "What evidence would address the objective: “" + objective.TrimEnd('.') + "”?"
    };
    public static bool HasPostUseContext(string? purpose) => purpose is not null && new[] { "post-use", "post-implementation", "after actual use", "after system use", "following actual use" }.Any(p => purpose.Contains(p, StringComparison.OrdinalIgnoreCase));
    private static bool HasKnownPreUseContext(string? purpose) => purpose is not null && new[] { "pre-use", "pre-implementation", "before implementation", "before system use" }.Any(p => purpose.Contains(p, StringComparison.OrdinalIgnoreCase));
    // Generic assessment/evaluation is also used in baseline, literature and observational research. It does not
    // imply a new intervention or software deployment. Restrict the post-use guard to context that actually calls for it.
    public static bool RequiresPostUseEvidence(string objective) => IdentifyConstructs(objective).Contains("usability evaluation")
        || objective.Contains("post-use", StringComparison.OrdinalIgnoreCase) || objective.Contains("post-implementation", StringComparison.OrdinalIgnoreCase)
        || objective.Contains("implemented", StringComparison.OrdinalIgnoreCase) && IdentifyConstructs(objective).Contains("evaluation");

    public static IReadOnlyList<AlignmentIssue> Audit(ResearchAlignmentInput input)
    {
        var issues = new List<AlignmentIssue>();
        foreach (var (kind, message) in new[] { (AlignmentComponentKind.Aim, "Define the research aim."), (AlignmentComponentKind.Objective, "Review whether specific objectives are required for this project."), (AlignmentComponentKind.Question, "Review whether the active institution requires separate academic research questions.") })
            if (!input.Components.Any(c => c.Kind == kind)) issues.Add(new("Recommendation", message));
        var objectives = input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).ToArray();
        foreach (var group in objectives.GroupBy(o => Regex.Replace(o.Text.ToLowerInvariant(), @"\W+", " ").Trim()).Where(g => g.Count() > 1))
            issues.Add(new("Review required", "Duplicate objectives: review whether these express different research purposes.", group.First().Id));
        foreach (var q in input.Components.Where(c => c.Kind == AlignmentComponentKind.Question && c.RelatedIds?.Count == 0))
            issues.Add(new("Review required", "This academic question has no approved objective relationship.", q.Id));
        foreach (var q in input.Components.Where(c => c.Kind == AlignmentComponentKind.Question
            && c.RelatedIds?.Any(id => !objectives.Any(o => o.Id == id)) == true))
            issues.Add(new("Review required", "This research question retains a historical relationship to an unavailable or archived objective. Review its current applicability; the historical identity was preserved.", q.Id));
        foreach (var instrument in input.Components.Where(c => c.Kind == AlignmentComponentKind.Questionnaire))
        {
            var items = input.Components.Where(c => c.ParentId == instrument.Id && c.Kind == AlignmentComponentKind.Item).ToArray();
            var unmapped = items.Count(c => c.RelatedIds is not { Count: > 0 });
            if (unmapped > 0) issues.Add(new("Recommendation", $"{instrument.Text}: {unmapped} research items have no current approved planning relationship. Review their purpose together.", instrument.Id, "Questionnaires & Data"));
            if (string.IsNullOrWhiteSpace(instrument.Population)) issues.Add(new("Review required", $"{instrument.Text}: document the intended population or evidence corpus.", instrument.Id, "Questionnaires & Data"));
            if (input.Components.Any(c => c.Kind == AlignmentComponentKind.Methodology && c.Text.Contains("literature-only", StringComparison.OrdinalIgnoreCase)))
                issues.Add(new("Review required", $"{instrument.Text}: confirm whether this questionnaire is consistent with the documented literature-only methodology.", instrument.Id));
        }
        foreach (var objective in objectives)
        {
            var linkedItems = input.Components.Where(c => c.Kind == AlignmentComponentKind.Item && c.RelatedIds?.Contains(objective.Id) == true).ToArray();
            var constructs = IdentifyConstructs(objective.Text);
            if (linkedItems.Length > 0 && constructs.Intersect(["technical design", "implementation"]).Any())
                issues.Add(new("Review required", "Questionnaire opinions can inform this objective but cannot establish technical design or implementation completion. Review artefact and verification evidence.", objective.Id));
            if (RequiresPostUseEvidence(objective.Text) && linkedItems.Any(i => !HasPostUseContext(input.Components.First(c => c.Id == i.ParentId && c.Kind == AlignmentComponentKind.Questionnaire).Purpose)))
            {
                var knownPreUse = linkedItems.Any(i => HasKnownPreUseContext(input.Components.First(c => c.Id == i.ParentId && c.Kind == AlignmentComponentKind.Questionnaire).Purpose));
                issues.Add(new(knownPreUse ? "Serious inconsistency" : "Review required", knownPreUse
                    ? "Post-use evaluation is linked to an explicitly pre-use instrument. Review the study stage before treating these as evaluation evidence."
                    : "Document the administration stage before treating these responses as post-use evaluation evidence. An unspecified stage is not proof of invalidity.", objective.Id));
            }
            if (input.Components.Any(c => c.Kind == AlignmentComponentKind.Problem) && !input.Components.Where(c => c.Kind == AlignmentComponentKind.Problem).Any(c => Related(c.Text, objective.Text)))
                issues.Add(new("Recommendation", "Review this objective against the documented problem and scope. Local wording/construct rules could not establish a connection; this is not proof of irrelevance.", objective.Id));
        }
        if (string.IsNullOrWhiteSpace(input.Description)) issues.Add(new("Information", "Add the problem, scope, design and population before relying on semantic recommendations."));
        if (input.DataCollectionStarted) issues.Add(new("Review required", "Data collection has started. Material planning changes require an explicit prospective, corrective or exploratory amendment reason."));
        return issues;
    }
}
