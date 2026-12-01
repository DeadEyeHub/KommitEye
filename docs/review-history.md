# Review history and model performance (4.2.2)

## Downloads and journal behavior (4.2.2)

Web **Diagnostics → Download entire log** exports one UTF-8 `.log` file containing
all retained runs: the last 100 finished runs per project, plus active runs. It
includes project, branch, SHA, model, run/call IDs and every retained event, without
the screen's 500-record/128,000-character tail limits. **Project logs → Download
entire project log** limits this export to the chosen project. Manually cleared
or expired detail records are not restored. The export is a database snapshot;
events added after the download starts belong to the next download.

The inline project journal and diagnostic event viewer open at the bottom.
Scrolling upward preserves the reader's position during updates. English run
and tool labels no longer include Russian duplicates. Older bilingual labels
are normalized when displayed or exported; stored source data, model responses,
Git content and error details are preserved.

Model responses are assembled into one `MODEL response` block per request,
with a local response ID, provider request ID, model, start time and completion
status. Reasoning, content and assembled tool calls appear in separate sections
inside that block. The ordinary log no longer repeats raw HTTP/SSE chunks next
to the decoded text, or adds a timestamp between fragments of a word.
The block is written when the request finishes or fails; cancellation, transport
errors and invalid responses retain the received text with `status=incomplete`.
Unparsed data is included only when needed to diagnose an invalid/partial response.
This changes new log records; existing stored response fragments are not rewritten.

Select a commit in the project picker or enter its SHA, then use **Download diff**
beside **Review commit**. The `.diff` contains all changes against the first parent
(the empty tree for root commits), including binary patches and files excluded
from model review. Merge commits use their first parent; empty commits produce
empty files. Export does not change the checkout or start a review. Output is
streamed through a temporary file, removed after download; no model-size cap is
applied. Generation has a two-minute timeout and is canceled on disconnect.

Administrator-authenticated download endpoints:

- `GET /api/v1/diagnostics/log` — all retained logs; optional `project=<id>`.
- `GET /api/v1/projects/<id>/commits/<sha>/diff` — full diff; accepts a full or
  unambiguous short hexadecimal SHA (4–40 characters).

Browser regression fixture: run the Web Vite development server and open
`/checks/logs.html`. It exercises the real log component's initial positioning,
following updates, manual scroll preservation, reopening and asynchronous load,
and displays the commit picker and diagnostic download controls with fixture data.
It is not included in the production bundle. Export and API coverage lives in
`checks/Reports`, `checks/CommitPaging` and `checks/Server`.

## Commit search and report details (4.2.1)

Typing in the web commit picker or desktop commit search automatically loads up
to 500 recent commits from the selected branch. Search matches any part of the
SHA, full subject or multiline message, ignoring case. Web input is debounced
by 250 ms. Pages share a pinned branch head so concurrent branch updates cannot
skip or repeat entries. Further typing uses the same cache; **Load 100 more**
extends the searchable history. Selecting a project again or changing its branch
resets it, so the next search starts at the latest head.
Select a matching commit, or enter a hexadecimal SHA directly, to review it or
set the monitoring start commit. A title is never submitted as a SHA.

New reports preserve the full title, message and SHA. Commit size means changed
files, added/deleted text lines and binary-file count, measured against the first
parent (or the empty tree for a root commit). Renames are counted as deletion and
addition; binary files do not contribute estimated line counts. Counts describe
the whole commit, before review exclusions. Empty commits have zero counts.

Metadata is stored per report version in `review_commit_details` and exposed as
`message` and `size` on `/api/v1/report-entries`. An additive table is created on
first launch; existing reviews, IDs, archives and Markdown remain unchanged.
Old reports show “not recorded” for size (`null` in the API), rather than a
misleading zero. Re-reviewing a commit records its details in the new version.

Checks: `node checks/CommitSearch/check.mjs`, `checks/CommitPaging`,
`checks/Reports`, `checks/Server`, and `checks/ReviewUi`.

Each attempt to review a commit has a persistent `run_id` in `reports.db`.
Monitoring a project can produce many review runs. Starting/stopping monitoring,
starting a review, and its terminal outcome are separate journal events.

## Calls and diagnostics

Every model tool invocation and automatic finding-audit tool invocation receives
`call_id = <run_id>_<sequence>`, for example `42_003`. SQLite allocates the sequence
atomically before execution, so it remains unique across concurrent calls and
store restarts. The model provider's own ID is a separate `provider_call_id`.
An identical tool/argument invocation following a failed or timed-out invocation
records `retry_of`; successful earlier calls are not classified as retries.

The call record contains its start/end timestamps, status, duration, arguments,
result and error. The same local ID appears in detailed log events and in the
project journal when a tool fails. Credentials are redacted before persistence.
On host startup, unfinished calls/runs become `interrupted`; their duration is
unknown, not a completed-review timing sample.

## Retention and old data

Full logs and individual tool-call payloads are retained for the last **100
finished attempts per project**, ordered by run ID, plus active attempts.
Completed, failed, canceled, paused and skipped attempts all count. Cleanup
removes entire run details; it preserves run metadata, reports, model usage and
compact per-run/tool counters. Manual detail cleanup also preserves active runs.
Compact counters are retained per run, allowing date-range aggregation and
same-commit comparisons after raw details expire.

Existing `journal.log` and `model.log` files remain separate. Legacy rotated
history and Git activity outside a review can be opened through the legacy-log
option. New review details are written to SQLite instead of those rotating files.
Journal retention remains independent of the 100-attempt detailed-log policy.

Before migrating an existing database, the application writes a consistent SQLite
backup named `reports.pre-4.2.0.db`. The migration preserves review IDs, Markdown,
findings and author responses, and assigns old reviews imported run records.
Unknown model/call information is not fabricated. Imported runs do not contribute
to model comparisons. Previously overwritten review versions cannot be recovered
from the current database; the migration cannot recreate them.

Each repeated review saves a new report version and archives the prior current
version in one transaction. Old report URLs and author responses remain valid.
Current branch exports omit archived versions. The archive toggle shows previous
versions; reports are never subject to the 100-run log limit. Canceling before a
new report is saved leaves the current report unchanged. A persisted failure report
is itself a new report version.

## Comparing models

The model configuration key snapshots model ID, provider endpoint (without URL
credentials/query) and parameters. Profile display-name and API-key changes do
not reassign historical statistics. Distinct parameter configurations remain
separate, even if they use the same model ID.

Statistics include review outcomes, median/p95 duration of completed reviews,
input/output/total tokens, missing usage, tool calls, errors, timeouts, repeats,
tool duration and result characters. Token averages include all attempts and can
be understated when provider usage is missing; the UI identifies missing usage.
Finding counts are descriptive, not a quality score.

Select a project, date interval and model configurations. Same-commit mode requires
two different configurations and uses the latest attempt of each on the same
project/repository/branch/SHA within the interval, excluding unmatched commits.
Dates are stored in UTC; UI date filters use the user's local day boundaries.

## Interface and API

Desktop: open **Log → Review history / Model performance**. The report browser
has an archive toggle. Logs open at the bottom, preserve the reader's position
when they scroll upward, and have a button to return to the newest entries.

Web: open project logs and select **Review history** or **Model performance**.
Use the call-ID field to find a call, or download a full run/call log. Visible
tails are bounded to 500 records / 128,000 characters; downloads contain all
retained events. Expired detail records are identified explicitly.

Administrator-authenticated endpoints under `/api/v1`:

- `GET /review-runs?project=<id>&before=<run_id>` — newest 100 run summaries.
- `GET /review-runs/<id>/logs?after=<event_id>&call=<call_id>` — paged events.
- `GET /review-runs/<id>/log?tail=true` — bounded tail; `download=true` downloads
  the full retained log; optional `call` restricts the full log to one call.
- `GET /tool-calls/<call_id>` — arguments, outcome and diagnostic details.
- `GET /model-performance?project=<id>&from=<ISO>&to=<ISO>` — model statistics;
  `to` is exclusive; `modelA`, `modelB`, `paired=true` select a paired comparison.
- `GET /report-entries?archives=true` — include archived report versions;
  each entry includes `runId` and `archived`.
- `GET /projects/<id>/log?details=true&legacy=true` — legacy/shared Git log.

Regression coverage: `checks/Reports` (including v3 migration, retention,
concurrency, redaction and model comparisons), `checks/Authors`, `checks/Server`,
`checks/ProjectLifecycle`, `checks/BudgetSkip`, `checks/Streaming`, and the Windows
`checks/ReviewUi` fixture for native rendering and log-scroll behavior.
