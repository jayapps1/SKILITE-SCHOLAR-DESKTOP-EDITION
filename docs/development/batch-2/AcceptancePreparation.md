# Researcher acceptance preparation

## Current gate

**Batch 1 acceptance: PENDING, deferred by researcher. Batch 2 implementation: COMPLETED locally; automated verification PASSED (961 cases). Consolidated manual acceptance and commercial release acceptance: PENDING.**

The existing [Batch 1 checklist](../batch-1/ManualAcceptance.md) remains the detailed procedure. The researcher explicitly deferred manual acceptance and superseded the original implementation gate; that decision is not successful acceptance. Do not mark a scenario Completed without actual observations. [ConsolidatedAcceptance.csv](ConsolidatedAcceptance.csv) retains the combined Batch 1/Batch 2 obligations.

Use `TestOutputs/Phase7E4B_Part1_CitationIntegrity/StartIsolatedAcceptance.ps1` after closing an existing app instance. It launches the Release app with a separate `InteractiveData` root. Use a disposable workspace/test profile and synthetic non-identifying fixtures; preserve original research databases and manuscripts. The launcher has been inspected but was not executed during the audit.

## Deferred Batch 1 results to record during consolidated acceptance

Record the tested application commit (currently the Batch 1 source is preserved by `7466e8873d5ecbc6cbbdd1d14484afb45bddf30a`), date, operator, synthetic fixture, steps, expected/actual behavior and private screenshot/log location where useful.

| Scenario | Minimum observation | Actual result | Researcher acceptance / date |
|---|---|---|---|
| A: Shared research context | Approved objectives, academic questions, methodology and a custom field reach relevant modules; impact review preserves existing identities/manuscript | Pending | Not provided |
| B: Questionnaire import | Wording, original sections, question types, metadata handling, counts and reviewable matches remain correct | Pending | Not provided |
| C: Whole analysis | One action chooses supported methods, shows progress, saves and presents consolidated results without mandatory per-item settings | Pending | Not provided |
| D: Findings | Section grouping, tables/charts, denominators, exclusions, interpretation edits and explicit approval retain provenance/calculations | Pending | Not provided |
| E: Writer | Relevant current approved genuine findings reach the actual configured provider; stale/unapproved/simulated statistical values do not become empirical claims; explicit exclusion works | Pending | Not provided |
| F: Persistence/freshness | Actual process restart retains results; changed responses/relationships require renewed review and preserve historical calculations/headings | Pending | Not provided |
| G: General-purpose study | An education/agriculture/business study and qualitative/documentary methodology work without irrelevant software/survey requirements; record wording/UI weaknesses separately | Pending | Not provided |
| H: Usability | Ordinary workflow works at laptop width with keyboard, scrolling, loading/error states and both themes; record unnecessary steps | Pending | Not provided |
| Integrity | Simulation labels persist in local review/export; provider statistical context excludes simulation values; another profile/workspace cannot receive private data | Pending | Not provided |

Acceptance statement to supply after real checks: “On [date], using [commit] and [isolated fixtures], I completed [scenario IDs]. I accept [relevant workflows]. Failures/blockers are [exact observations or none].” This is an empty recording template, not an acceptance assertion. Partial acceptance must identify accepted and blocked workflows rather than silently accepting everything.

Do not paste tokens, OAuth secrets, private respondent records or full sensitive prompts into the public repository. Store sensitive evidence privately and reference only sanitized findings.

## Prepared Batch 2 checks — not executed

These scenarios are **Pending / Not Executed**. They become acceptance checks for the implemented candidate in the deferred consolidated session. Their pending status does not block authorized development. Live Google/AI operations require the researcher's appropriate account/instrument authorization and normal transmission controls. No genuine questionnaire should be published, edited or populated as a test.

Use the [researcher workflow](ResearcherWorkflow.md) for the implemented discipline selection, optional app-authorized Google resource lists, link fallback and corrected cleanup/preferences behavior. Consult [CompletionReport.md](CompletionReport.md) for the actual candidate verification/backup status; retain blank tested-commit/date fields until the interactive scenario is executed.

| Scenario | Check on an authorized isolated candidate | Status |
|---|---|---|
| A: Google connection | Select authorized test account, connect through the system browser, cancel once, verify identity/capabilities, restart, reconnect and disconnect; check local profile independence | Pending / Not Executed |
| B: New research | Start a different discipline with minimal draft information, preserve custom fields, request/review suggestions, and verify optional/irrelevant fields do not prevent legitimate work | Pending / Not Executed |
| C: Instrument | Create/generate one approved test instrument from current objectives/questions/methodology and a second independent population; review wording, types, sections, scales and suggested matches | Pending / Not Executed |
| D: Publish | Explicitly approve creation in the selected test account; verify the actual Form, section/type/required/option structure, retained identity and real respondent link; retry/restart without duplicate creation | Pending / Not Executed |
| E: Synchronise | Submit only explicitly authorized synthetic test responses; compare source/previous/new/updated/duplicate/invalid/excluded/eligible counts, repeat sync, test a changed answer and permission/network/cancellation recovery | Pending / Not Executed |
| F: Analysis/Writer | Verify dataset revision and stale findings after sync; analyse once, reopen saved results, review/approve, and verify eligible genuine findings versus explicit simulated-test restrictions in Writer | Pending / Not Executed |
| G: Existing instrument | Use a separately authorized existing instrument without recreating it; start with read-only inspection. For the historical example, 133 is the researcher-reported count and 150 is not a required source count. Classify reconciled 133/133 as a non-defect | Pending / Not Executed |
| H: Simplicity/themes | Complete connect → create/import → publish/share → sync → analyse → review → Writer; check click count, primary actions, technical details behind secondary controls, themes, keyboard and layout | Pending / Not Executed |
| I: QA-33/QA-34 | In disposable data only, test first-run/delayed initialization, cleanup cancellation/locked/protected files; save/reload each enum/boolean preference including explicit zero-valued choices, restart and legacy migration | Pending / Not Executed |

For native response-destination linking, distinguish an independent mirrored spreadsheet from a real native link. Use the existing manual linking or reviewed setup-script path where needed, then verify actual Form readback. Do not assume that creating a spreadsheet links it to Forms.

After each executed scenario record Completed, Failed, Blocked or Pending, with actual evidence and the researcher's decision. Mocked automated HTTP tests are not live Google acceptance, and headless WPF commands are not visual acceptance.
