# AI usage verification

Generation calls the existing IAiGenerationService with a pinned Research Assistant route. Existing entitlement, credit reservation/settlement, provider configuration and cancellation behavior remain authoritative. Questionnaire code does not implement a second billing route or promise refunds after a cancelled provider request.

The researcher must explicitly consent to external transmission. The preview lists saved planning context, selected provider/model and selected instrument scope. Input is restricted to saved planning text and selected instrument wording/options. Source response rows, respondent identities, managed evidence paths and owner/session IDs are not provider inputs. Planning text can still contain researcher-entered personal information; the preview explicitly requests review before consent.

A durable owner-scoped receipt claims each digest before the provider call. Completed output is reused after service recreation. Failed attempts require a new explicit retry identity. Pending receipts after an uncertain crash are blocked from automatic replay; a complete recovery/resume interface remains a documented limit. Batch operation identity reuses successful canonical drafts and retries failures without discarding earlier successes.

Automated generation uses mocked provider output. Tests verify call count, foreign identifier rejection, selected-item scope, no response transport, cancellation and durable duplicate prevention. Passing these tests does not establish live model quality, provider pricing accuracy, network reliability or scientific validity. No live paid AI generation was executed for Part B.
