> Archived development report. Source: `TestOutputs/Phase7E4B_Part1_CitationIntegrity/StartupAcceptanceNotes.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Isolated acceptance launch, 2026-12-28

Interactive manual acceptance is PAUSED by user instruction. Preserve the isolated launcher, data root, authentication and testing database. No additional researcher accounts or original researcher project changes are authorized. Comprehensive manual acceptance will follow implementation of the Intelligent Research Alignment Engine and questionnaire generation functionality.

Outstanding release issues (both OPEN; investigation and regression testing required before final release acceptance):

1. Background cache cleanup database query failure before database initialisation completes.
2. EF Core default/sentinel warning concerning `ResearchWritingPreferences.ExplanationDepth`.

User requested starting acceptance. Added `--data-root <absolute-folder>` to desktop startup and a repeatable launcher, `StartIsolatedAcceptance.ps1`. The existing single-instance guard and authentication remain in force. The launcher uses `InteractiveData` beside this record; no original database was copied or migrated.

Release build of the desktop test project succeeded and all 18 desktop tests passed, including three new startup-path tests covering the default profile, isolated paths and invalid overrides. Initial compilation of the new test attributes failed; the test data declaration was corrected before the successful run. The full solution suite was not rerun. Test evidence: `StartupIsolation/startup-isolation.trx`.

Process 11952 started and created `InteractiveData/Database/scholar.db`. Its log reports startup completed at 2026-12-28 17:25:41 UTC. Process status was responding, but the available process query returned no window title; this does not certify visible UI or authentication. No checklist row has been marked passed.

Fresh startup also logged a background startup cache cleanup database query failure before database initialisation completed, and an EF default/sentinel warning for `ResearchWritingPreferences.ExplanationDepth`. Successful later startup does not resolve these observations. Review startup ordering and the warning separately before certifying a clean startup. Logs are under `InteractiveData/Logs`.

The earlier proposed account-creation and metadata-persistence steps are deferred under the pause above. Do not send authenticator secrets or recovery codes in chat. The isolated profile becomes private account data once enrolled and should not be committed or included in evidence bundles.
