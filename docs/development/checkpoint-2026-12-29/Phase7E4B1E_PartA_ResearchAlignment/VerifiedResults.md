> Archived development report. Source: `TestOutputs/Phase7E4B1E_PartA_ResearchAlignment/VerifiedResults.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Verified automated results

Selected complete unfiltered Release run: `FinalDomainVerified`.

**647 passed, 0 failed, 0 skipped/not executed, 647 total.**

- Desktop: 18 passed, 0 failed, 0 skipped. Evidence: `FinalDomainVerified\Admin_BEAUTY-ICON_2026-12-28_23_13_33_net10.0.trx`.
- Cloud: 34 passed, 0 failed, 0 skipped. Evidence: `FinalDomainVerified\Admin_BEAUTY-ICON_2026-12-28_23_13_33_net10.0[1].trx`.
- Application: 595 passed, 0 failed, 0 skipped. Evidence: `FinalDomainVerified\Admin_BEAUTY-ICON_2026-12-28_23_13_34_net10.0.trx`.

Final build: `build-final-domain-ready.log`, zero warnings/errors. Dependencies used existing restored assets (`--no-restore`); tests used current Release outputs (`--no-build`).

Final EF design-model check: `model-consistency-final.log`, no pending model changes. The additive pre-upgrade migration fixture is included in the full suite.

The normal-user-context baseline is a separate 625-test full run. Earlier historical 622-test questionnaire results and 18-test desktop evidence were not added together. Focused runs, intermediate failures and earlier complete runs remain in `FinalTestResults.json`.

Retained intermediate failures include sandbox DPAPI failures, a file-lock build overlap, test compilation/import corrections and the Writer prompt assertion that exposed missing approved planning context. `FinalCurrent` also retains 644 passes / 1 failure from the unchanged preflight timing assertion (6,354 ms against 5,000 ms). The unused-feature alignment audit path was optimized before the later run; see PerformanceInvestigation.md. Assertions and project parallelism settings were retained.

The final suite covers the privacy/provider changes and stale/orphaned-suggestion discard regression. The separate stale-discard check is not added to the solution total.

The final application run completed on 2026-12-29 after spanning the paused session; its log records 4 h 56 m and several test cases have hours-long elapsed durations. No test process was stopped or restarted during resumption. These anomalous elapsed times are retained and are not evidence of cold/warm performance or normal execution duration.

These results do not establish signed-in WPF, external Word, broad live-model quality or full release acceptance. Manual acceptance remains paused; Part A remains partially implemented as detailed in ImplementationReport.md and RemainingIssues.md.
