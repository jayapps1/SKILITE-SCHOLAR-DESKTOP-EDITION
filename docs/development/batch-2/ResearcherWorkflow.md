# Research workflow

Start Research → Create or Import Questionnaire → Connect Google → Collect Responses → Analyse → Review Findings → Write Research.

This guide describes the implemented workflow. Interactive, visual and live Google acceptance remains Pending in [ConsolidatedAcceptance.csv](ConsolidatedAcceptance.csv).

## Start with your research

Create a workspace and choose a discipline. New desktop workspaces start with General academic research and Research Report; choose another discipline and document purpose as appropriate. Existing workspaces retain their stored classification. Research mode controls manual/AI assistance; it does not determine your research methodology.

In Research Starter, supply the topic and whatever draft information you have. Choose a research type or enter your own wording. Save drafts before all readiness requirements are complete. Add the problem, aim, objectives, academic questions and methods as they become known. Qualitative, quantitative, mixed, experimental and documentary approaches are supported. Optional technical details and suggested software fields are collapsed; they are relevant only to appropriate studies.

Use local recommendations without an AI connection, or explicitly approve sending the displayed planning context to the configured provider. Review suggested aims, objectives, questions, methodology, populations, evidence requirements and instrument relationships before applying them. Academic research questions and questionnaire items have different purposes. Mappings do not prove an objective was achieved.

Change an existing discipline in Research Starter. Protected plans require impact review and explicit amendment approval; collected-data amendments also need a reason. Prior wording, component identities, manuscripts, datasets and calculations are retained. Affected relationships and findings require renewed review. A discipline change does not rewrite an existing institutional template.

When choosing a new built-in template, Software development retains its existing software template; other disciplines receive an editable academic structure. Institutional uploads and manual templates remain available. Adapt sections to your methods and institution; questionnaires and a fixed chapter count are not universal requirements.

## Create or import an instrument

Use Questionnaires & Data to create manually, generate a reviewed draft, use an approved instrument plan, import a document or import Google data. Keep instruments for different populations or purposes independent. Duplicate only when an independent draft is intended. Generation does not publish or approve an instrument.

For an existing Google Form, paste its editor link or Form ID and preview it. A public respondent link is not an editor link. For Sheets, paste the spreadsheet link, select the worksheet and preview the data. Review wording, sections, types, metadata/exclusions and suggested matches before committing.

The optional **Find Forms/spreadsheets available to this app** controls list only files accessible under an already granted per-file permission. They do not request full Drive access or open a consent flow. Read-only connections and platform connections use link-based import. An empty or partial list does not mean the connected account has no other files; paste their link to try existing read access. Selecting a resource only fills the existing preview input.

## Connect and collect with Google

Connect in Settings using the system browser. Review the selected account and capabilities. Default reading permissions support authorized existing Forms, Sheets and response imports. Creating/publishing Forms or creating spreadsheets requires the separate limited app-file permission and explicit operation approval in the collection workflow. Reconnect, cancellation, expiry, revocation and disconnect preserve local imported data. Each local researcher profile has separate protected credentials.

Before publishing, review the approved instrument, target account, readiness and any warnings. Publication verifies the external structure and actual respondent link before reporting success. If a write outcome is uncertain, reconcile its saved operation before retrying to avoid duplicates. Never use a genuine questionnaire as a disposable test.

An independent mirrored spreadsheet is different from a native Forms response destination. Native linking uses Google's supported manual or researcher-reviewed setup-script path and actual Form readback. Creating a spreadsheet alone does not establish that link. The desktop does not execute the setup script.

## Synchronize, analyse and write

Synchronize the selected instrument and review source, previous, new, updated, duplicate, invalid, excluded and analysis-eligible counts. Stable response identities make repeat sync idempotent. Resolve schema changes and cleaned-value conflicts explicitly; raw provenance and prior dataset revisions remain available. Missing remote responses are marked for review rather than silently deleted. Cancelled or failed sync retains the previous successful state.

The reported historical Form count is 133; 150 was an intended simulated target. A verified source/import reconciliation of 133/133 is a non-defect. Private original records were unavailable during implementation, so no live historical reconciliation is claimed.

Use the whole-questionnaire analysis action, reopen saved results, review section groupings, tables/charts, denominators, exclusions and interpretations, then approve eligible findings. Changed data or relationships require renewed review. Writer receives relevant, current, approved genuine findings through the configured provider route. Simulations remain labelled and cannot supply empirical statistical claims; use explicit finding exclusions when needed.

## Preferences and practical checks

Concise, Balanced and Comprehensive writing depth persist as chosen, including explicit Concise on first save. Cleanup waits for successful database initialization and loads persisted settings before considering startup cleanup. Disabling startup cleanup remains effective after restart.

Use the isolated acceptance launcher and disposable synthetic fixtures described in [AcceptancePreparation.md](AcceptancePreparation.md). Record actual application commit, steps, expected/observed behavior, fixture, date, researcher decision and defects. Automated tests and headless WPF commands do not certify laptop layout, both themes, keyboard usability, live Google behavior or commercial readiness.
