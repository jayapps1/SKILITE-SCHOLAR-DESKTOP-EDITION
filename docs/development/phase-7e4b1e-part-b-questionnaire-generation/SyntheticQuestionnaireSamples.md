# Synthetic questionnaire samples

These are test fixtures and original example wording, not actual research data, validated instruments or evidence of participant recruitment.

## Local service questionnaire

SECTION: Service experience

Q01. Describe the service experience during the last month.
TYPE: Long Text
REQUIRED: false

Q02. Select the service used during the last month.
TYPE: Dropdown
OPTIONS: Alpha | Beta
REQUIRED: true

The service supports a separately configured Other option, numeric/text/selection limits and explicit item metadata. Bulk parsing previews errors before an atomic append; these examples contain no answers.

## Structured grid

SECTION: Service review

Q01. Rate each documented service characteristic.
TYPE: Multiple Choice Grid
ROWS: Availability | Accessibility
COLUMNS: Good | Adequate | Poor
REQUIRED: true

Grid responses retain their structure; scalar analysis is unavailable. The actual synthetic multi-instrument export fixture contains this grid plus long questions in two independent instruments with repeated Q01 identifiers. Generated DOCX/PDF samples are retained in the ignored Exports directory with hashes in ExportVerificationResults.json.
