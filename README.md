# KommitEye

<img src="KommitEye/Assets/app-icon.png" alt="KommitEye logo" width="160" />

Review Git commits with a local or cloud OpenAI-compatible model. The repository
contains two applications sharing the same review engine:

| Application | Interface | Windows x64 distribution |
| --- | --- | --- |
| Desktop 4.2.2 | WPF desktop app with a system tray icon | Self-contained EXE |
| Service 4.2.2 | ASP.NET Core server with a bundled React browser UI | Windows service MSI or portable ZIP |

Both support multiple repositories, review reports and mail notifications.
Version 4.2.2 adds a full retained-log download in Web Diagnostics and a commit
diff download beside **Review commit**. The project journal opens at its newest
events; run/tool service messages no longer repeat their labels in Russian.
Model responses are logged as complete blocks without duplicate HTTP fragments;
interrupted responses preserve the received text and failure status.
Version 4.2.1 searches the latest 500 commits automatically as you type part of a
SHA, title or description. New reports include the full commit message and SHA,
changed-file and line counts, and the number of binary files.
Version 4.2.0 adds persistent run/call IDs, full logs for the last 100 review
attempts per project, archived report versions and model performance comparison.
See [review history and model statistics](docs/review-history.md) for retention,
migration and diagnostic lookup.
Service also provides an email-code author portal: authors see their own reviewed
commits, confirm bugs or mark false positives, and leave comments. Administrators
configure sign-in limits and optional false-positive email alerts. See
[author portal setup](docs/server-web.md#commit-author-portal).
Both editions share `Version` in `Directory.Build.props`. The server and React UI are
packaged together. Shared libraries and the server now target portable .NET 10;
Windows keeps its existing DPAPI credential format. Linux server execution requires
an explicitly configured key certificate. Published installers remain Windows-only;
A Linux Docker image with Compose is available; the Avalonia desktop remains follow-up work. See
[platform architecture](docs/platform-architecture.md).

### Docker Server

Build and run the server with its web interface using
[Docker Compose](deploy/docker/README.md). Configuration, data and protection keys
remain outside the image. The container runs as a non-root user; initial setup
creates its administrator password and persistent protection certificate.

## Requirements and setup

- Windows 10/11 and Git in `PATH`.
- A model endpoint supporting tool calls (for example vLLM, Ollama, LM Studio,
  or a compatible cloud API).
- Published packages include the .NET 10 runtime.
- Building from source requires the .NET 10 SDK. Building the web UI also requires
  Node.js 24 and pnpm 11.25.0, matching GitHub Actions.

### Service

Run `KommitEye-Service-<version>-win-x64.msi` as an administrator. Select the
application/data folders, port, network access and the Git executable. New services
use `NT SERVICE\KommitEye` without a user password. The persistent configuration is
`%ProgramData%\KommitEye\Server\server.json`, with data in its `data` subdirectory. Setup requires .NET Framework
4.7.2 or newer for installer actions, in addition to the bundled server runtime.

Alternatively, extract the portable ZIP and run `KommitEye.Server.exe` directly
(or `Start-KommitEye.ps1`); service installation is optional. On first startup the
executable creates the same default `server.json` in both modes, with an explicit
data path, `http://127.0.0.1:5080`, `git.exe` for PATH discovery, and `CurrentUser`
credential protection. Existing files are preserved. Use
`--config "D:\KommitEye\server.json"` for another location, including a missing file.
Existing files and folder permissions are preserved. See the
[configuration fields, defaults and precedence](docs/server-web.md#configuration-initialization-and-location).
On the server computer, open `http://localhost:5080` (or your selected port) and
create the web administrator password. MSI uses only the managed service identity; it has no legacy account/password screen or automatic data migration. Repository paths and Git credentials refer
to the server computer, not the browser computer.

The MSI delegates registration to `KommitEye.Server.exe --install-service`.
ZIP users can run that command with `--config "<absolute path>"` from an elevated
terminal, then use `--start-service`. `--uninstall-service` stops and removes only
the service. All installation methods preserve folder ACLs and inheritance;
administrators must provide the service account with access to existing data.
See [service commands and permissions](docs/windows-installer.md#executable-service-commands).
For an existing data folder that denies service access, follow the
[manual permissions guide (Russian)](docs/service-permissions/README.md).
The MSI installs the `KommitEye` service. Uninstall through Windows Installed apps
or the MSI's **Remove** option. Application files, the service and installer-created
firewall rules are removed; data and saved installation settings are retained.

See [server configuration and migration](docs/server-web.md) and
[MSI setup, upgrades and removal](docs/windows-installer.md).

### Desktop

Run the published `KommitEye-Desktop-<version>-win-x64.exe`, or start from source:

```powershell
dotnet run --project KommitEye/KommitEye.csproj
```

Select a repository and branch, configure and test a model profile, then click
**Start**. Projects can run concurrently; Start/Stop affect the selected project.
Closing the window keeps the app in the system tray. Use **Exit** to quit.

## Build packages

Run from the repository root:

```powershell
./build/publish.ps1 -Product Desktop
./build/publish.ps1 -Product Service
./build/publish.ps1                     # both products
```

Outputs in `artifacts/`:

- `KommitEye-Desktop-3.7.0-win-x64.exe`
- `KommitEye-Service-3.7.0-win-x64.zip`
- `KommitEye-Service-3.7.0-win-x64.msi`
- `SHA256SUMS-<product>.txt`

WiX is restored through NuGet; a global WiX installation is not needed. MSI builds
run package and read-only preflight checks, without installing the service.
To verify a Service ZIP locally, run `./build/verify-service-package.ps1 -Path <zip>`.
This starts the packaged EXE with isolated fixture data and checks its API and
bundled React assets. Both packaging workflows run this check before uploading.
Local installers are unsigned. The desktop-only helper
`./KommitEye/publish-win-x64.ps1` also places its EXE in `KommitEye/dist/`.

### GitHub Actions

- **Build and Release** verifies the code and builds both Desktop and Service
  on pushes to `master`/`codex/**`, pull requests to `master`, and manual runs.
  Download `KommitEye-Desktop` and `KommitEye-Service` from the run's **Artifacts**.
  Successful push/manual runs on `master` publish one `KommitEye <version>` release
  with tag `v<version>`, containing Desktop EXE, Service MSI, Service ZIP and a
  combined SHA-256 list. Publication waits for both packages and all checks.
  Windows, Linux and macOS platform checks are required before packaging and release.
  Bump `Version` and push to `master` for the next complete release.
  Existing releases are left unchanged; use a new version if its tag is already published.
- **Build Service Installer** is a manual server-only build: **Actions → Build Service
  Installer → Run workflow**. Download `KommitEye-Service-Installer` for the MSI,
  portable ZIP and checksums. This workflow does not publish a release.

Workflow artifacts are retained for 14 days. Build outputs are not committed to Git.

## Repository layout

| Path | Contents |
| --- | --- |
| `KommitEye/` | WPF desktop UI, assets and default configuration templates |
| `src/KommitEye.Core/` | Shared models and platform contracts |
| `src/KommitEye.Platform/` | Windows credential protection and platform Git tools |
| `src/KommitEye.Infrastructure/` | Git, model API, mail and persistence |
| `src/KommitEye.Engine/` | Review execution and project coordination |
| `src/KommitEye.Server/` | API, authentication, background work and web hosting |
| `src/KommitEye.Web/` | React/TypeScript browser UI |
| `build/` | Publishing, migration, service scripts and WiX installer sources |
| `checks/` | Automated fixture and integration checks |
| `docs/` | Deployment and installer documentation |
| `.github/workflows/` | CI builds and release automation |

`artifacts/`, `bin/`, `obj/`, `dist/`, `node_modules/`, local data and `authMail/`
are ignored. Keep local secrets out of source files; `.gitignore` does not remove
files already committed to Git. Commit example configuration and the pnpm lockfile,
not real credentials or generated packages.

## Reviewing commits

The window/button instructions below describe Desktop. For the browser interface
and its mail authentication flows, see [Service documentation](docs/server-web.md).

- Automatic monitoring tracks progress separately for each repository and branch.
- **Find commit** searches loaded hashes and descriptions; **Load 100 more**
  extends the list. Review any SHA manually or choose an automatic starting point.
- The model explores committed content using read-only Git tools. Reports contain
  findings with file and line locations; the Journal and Log show review progress.
- With fetch enabled, a checked-out local branch can advance by fast-forward
  after review. This requires a clean working copy. Select a remote-tracking
  branch to leave working files unchanged.
- Local-only repositories, linked worktrees, submodules, and private remotes
  are supported. Configure SSH/HTTPS authentication in **Project**.

Temporary API/network failures use bounded exponential retries (the model's **Max retries**),
respecting `Retry-After`. Retries preserve the current conversation and share the original
review deadline. Authentication, endpoint/model configuration and context-overflow errors
are reported directly; configuration errors stop automatic review. Exhausting the deadline
always produces an incomplete-review report, including when the model is silent.
Optional model metadata times out after 5 seconds and falls back to manual model entry.
**Stop** cancels the operation. HTTP errors retain status, request ID and a bounded,
sanitized response excerpt even if reading the error body times out (3 seconds).

The main window shows the project dashboard. Sidebar buttons open Project, Models,
Mail, System prompt, Journal, and Reports in separate windows. **Apply changes** saves and
keeps the window open; **OK** saves and closes it. **Cancel** or closing the window
discards edits since the last Apply, including checkbox changes. Model and prompt
changes affect subsequent reviews, not an active request.

## Project review exclusions

In **Project → Review exclusions** (Desktop or Web), enter one rule per line:

```text
generated/
assets/*.png
*.html
!web/index.html
```

These rules skip the `generated` folder, PNG files anywhere under `assets`, and
HTML files throughout the repository, but still review `web/index.html`.
Paths are relative to the repository root and case-sensitive on every platform.
Folder rules end in `/` and include subfolders. A filename without a folder
matches anywhere; a literal path such as `web/index.html` matches that exact file.
`*` matches characters within a filename, `?` matches one character, and `**`
can span folders. A folder plus filename mask, such as `assets/*.png`, includes
that folder's descendants. Prefix a rule with `!` to include matching files again,
even inside an excluded folder. The last matching rule wins. Blank lines and
lines starting with `#` are ignored; an empty field reviews everything.

Rules apply before patch preparation and also to model file reads and searches,
including the parent revision and changed submodules (using paths from the main
repository root). Excluded contents do not consume model context. Reports list
excluded changed files; an entirely excluded commit is recorded as **All files
excluded**, without a model request, and automatic monitoring advances normally.
The result for a mixed commit applies only to included files. Rule changes apply
to subsequent reviews and invalidate saved packet progress for a changed scope;
already saved reports are not automatically re-reviewed.

## Reports and SQLite storage

Desktop and Service store reports in `reports.db` inside their data directory.
All repositories and branches share the same review table; findings are stored
in a separate table. Each repository/branch pair has one current result per
commit SHA.

Open **Reports** in Desktop's sidebar or the Service web UI to browse individual
commit reviews. Search across SHA, author, subject, repository, branch and report
text, including imported Markdown. Search is case-insensitive and supports
Cyrillic. Select a repository/branch to narrow the results, and sort by saved date,
commit date, author, subject, branch, repository or SHA in either direction.
Results are paged in groups of 50; search and sorting apply to all active reports,
not just the current page. Cleared reports are excluded.

Desktop shows the selected review in the same window and can save it as Markdown.
The web UI opens individual reviews as HTML and offers Markdown/HTML downloads.
Both interfaces retain access to the full branch report, including legacy reports
without recognizable commit entries. For imported reviews, the saved date is the
original report file's modification date; unknown commit metadata remains empty.

The **Bug / No bug** column and filter distinguish reviews with findings from
completed reviews without findings. Failed reviews, empty diffs and unknown or
unstructured results have separate states. Imported reports use their recognized
English/Russian result line; an unrecognized result is never treated as clean.
The result filter combines with text search and branch selection before pagination.

- Reviewing a new commit adds its result to the branch report.
- Rechecking the same SHA in the same branch replaces its previous result and
  findings, keeping its original position. Findings from successive checks are
  not merged.
- The same SHA in another branch or repository has a separate result.
- Clearing a report archives its group in SQLite. Subsequent checks start a new
  report; archived data remains in the database.

The Service Reports page provides Markdown and HTML exports generated from
SQLite. Desktop opens a generated Markdown file in `report-exports/`. Exported
files can be shared independently; editing an export does not update the database.

### Upgrading existing reports

Existing `reports/*.md` files are imported automatically when the report store is
first opened. No manual conversion is needed. Original files remain unchanged,
and their complete text is also retained in the database.

The importer recognizes commit blocks and older manual-review entries. If a file
contains multiple entries for the same SHA, the last result is retained at the
first entry's position. The complete original text, including duplicates, remains
available in `legacy_imports`. Unrecognized reports are preserved as text.

Legacy findings remain in the imported Markdown; they are not reconstructed as
structured finding rows. New checks populate structured fields and findings.
Import is transactional per file and recorded by filename, so restarting neither
duplicates imported reports nor restores cleared ones. Later edits to imported
Markdown files are not synchronized back to SQLite.

### Backup and transfer

Stop the application or service before backing up its data directory. Include
`reports.db` and `reports.db-wal` if present: the WAL may contain the latest saved
reviews. Keep the original `reports/` directory as well.

To transfer Desktop data to a new, empty directory:

```powershell
./build/Import-DesktopData.ps1 -Source "<desktop-data-directory>" -Destination "<new-data-directory>"
```

The script preserves the source and copies the database together with its WAL;
it requires exclusive access to those files. Older file-only application versions
cannot read new SQLite reports. Export reports before downgrading if needed.
See [report storage and migration](docs/server-web.md#html-report-export) for details.

## Gmail notifications

1. Enable Gmail API in Google Cloud and configure the OAuth consent screen.
   In Testing mode, add your account to the test users.
2. Create a **Desktop app** OAuth client and download its JSON.
3. In **Mail**, select the JSON and click Connect, then **Apply changes**
   to authorize Google through your browser.
4. Set recipients (separated by `;`), enable notifications, and apply changes.
   **Send test email** checks delivery using a message without repository data.

The app requests `gmail.send`, `openid`, and `email`; it does not read your inbox.
Tokens refresh automatically and are stored with Windows DPAPI for the current
Windows user. Authorization errors pause delivery until reconnection. Disconnect
removes local authorization and attempts to revoke Google access.

Reports can be attached as HTML or Markdown. Sending clean reviews or sending to
commit authors is optional; enable author delivery only for trusted repositories.
Terminal review failures are sent to the configured **Recipients**, without adding
the commit author, even when clean-review notifications are disabled. Notifications
must be enabled. Canceled reviews and temporary model outages do not send failure mail.
Pending messages survive restarts and stay tied to their original account.
Provider acceptance does not guarantee inbox delivery, and retries after an
ambiguous network failure can produce duplicates.

Google Testing refresh tokens generally expire after seven days; see
[Google OAuth token expiration](https://developers.google.com/identity/protocols/oauth2#expiration).
Keep OAuth JSON files and token caches out of Git; `authMail/` and
`client_secret_*.json` are ignored.

## Outlook / Microsoft 365

The Mail section has separate Google, Outlook, and SMTP tabs; connections and
settings are retained. Switching tabs does not change the sender. Use
**Use this account**, then **Apply changes**, to select the sender for new reports.
Connecting and disconnecting accounts also take effect only after Apply or OK.

For SMTP, open **Mail → SMTP → SMTP server settings…**. The separate dialog contains
the host, port, security mode, username, password, and sender address. Port 587 with
StartTLS is the default; SSL-on-connect and unencrypted connections are also available.
A blank password keeps the saved password; use **Clear saved password** to remove it.
Passwords are protected with Windows DPAPI. Confirm the dialog, set recipients and
notification preferences in Mail, and click **Apply changes** or **OK** to save.
Use **Send test email** to test the current settings without saving them.

Register a Microsoft Entra application for your organization or for personal and work/school accounts.
Add the **Mobile and desktop applications** platform with `http://localhost`
as its redirect URI and Microsoft Graph delegated permissions `User.Read` and
`Mail.Send`. Enter **Application (client) ID** and **Directory (tenant) ID** from Overview in the Outlook tab (use `common` for personal/multitenant apps), then connect
through your browser. No client secret is required; organization policies may
require administrator consent.

Tokens refresh automatically and the MSAL cache is protected with Windows DPAPI.
Disconnect removes local tokens; it does not revoke Microsoft consent or sign out
the browser. Queued messages stay tied to their original provider and account.

## Data and compatibility

Desktop settings, review positions, reports, queues, and logs live in
`%LOCALAPPDATA%\KommitEye`. Set `KOMMITEYE_DATA_DIR` for an isolated data directory.
Server uses `%PROGRAMDATA%\KommitEye\Server\server.json` in both console and
Windows service modes, with data in `%PROGRAMDATA%\KommitEye\Server\data` by
default. Use `--config` to select another configuration file and `DataDirectory`
to select another data directory. Do not share a data directory between Desktop
and Server.
Model profiles may contain API keys; detailed logs can contain repository content.
Inspect logs and crash reports before sharing them.

See [Reports and SQLite storage](#reports-and-sqlite-storage) for report migration,
exports, and backup instructions.

Previously called **Git Reviewer**. Existing installations keep using
`%LOCALAPPDATA%\GitReviewer` if the new directory does not exist.
`GITREVIEWER_DATA_DIR` and `GITREVIEWER_SNAPSHOT_MB` remain supported; the new
`KOMMITEYE_*` names take precedence. Existing data is not deleted by the rename.

## Checks

Run from the repository root on Windows; these use fixtures instead of real
model or email accounts:

```powershell
dotnet build KommitEye/KommitEye.csproj
dotnet run --project checks/Gmail/Gmail.csproj
dotnet run --project checks/Outlook/Outlook.csproj
dotnet run --project checks/ApplyChanges/ApplyChanges.csproj
dotnet run --project checks/CommitPaging/CommitPaging.csproj
dotnet run --project checks/Reports/Reports.csproj
dotnet run --project checks/ReportRepair/ReportRepair.csproj
dotnet run --project checks/ModelAvailability/ModelAvailability.csproj
dotnet run --project checks/Server/Server.csproj
dotnet run --project checks/Installer/Installer.csproj
```

### Project autostart and operational email

Failed reviews also save a diagnostic snapshot in `diagnostics.db` in the application
data directory (Desktop and Server). Table `review_failures` stores the project,
repository, branch, commit SHA, model, timestamp, error and `logs_json`: the last
50 lines from the current run's journal, Git/model logs and stage events, in time
order. Each line is bounded to 8,192 characters and known credentials are redacted.
The journal records the snapshot ID and database path. Snapshots survive log
rotation/clearing and are separate from `reports.db`, so report-storage errors can
still be diagnosed. If diagnostic storage is also unavailable, the journal records
that failure while preserving the original error and stopping the project.

Project settings support three submodule fetch modes: disable **Fetch submodules**
for no recursive fetch; enable it with **Always fetch changes** unchecked for
`on-demand`; check both to fetch initialized submodules on every repository fetch.
Existing settings retain their previous behavior. Both modes require **Fetch before
each check**, do not initialize new submodules, and do not change their checkout.
`FetchSubmodulesAlways` (`fetchSubmodulesAlways` in the API,
`fetch_submodules_always` in settings.conf) defaults to false.

The web project status separates **Running** (the project is active) from its current
action. **Waiting for model response** means a model request is in progress;
**Waiting for the next repository check** is the normal polling interval, with a
countdown. **Paused by schedule** means the configured quiet hours are active.
**Stopped with error** requires fixing the error and starting the project again.

Repository, access, storage, configuration and other non-transient review errors stop
the affected project immediately. The failed commit is not marked as processed; after
fixing the error, press Start to retry it before later commits. The journal and stop
email include the reason and commit SHA when available. Incomplete reviews (including
an exhausted review deadline) also stop the project. Temporary model availability
errors retain their existing recovery behavior.

In Project settings, enable **Start this project when the application/server starts** and Apply/Save.
The setting is per project (`AutoStart` in `projects.json`, API field `autoStart`), disabled by default,
and works in Desktop and all Server deployments (console, Windows service, Docker/Linux).
On the next application/server startup, selected projects resume monitoring with the saved model,
repository settings and review cursor. An invalid project does not prevent other projects from starting.
This setting does not register a Windows service or change its Windows startup type.

When email notifications are enabled, repository/model/review failures, failed project starts,
manual review cancellation and monitoring stops also queue operational email. These alerts use the
explicit **Recipients** list, never the commit author, and are independent of the clean-review filter.
Configure at least one explicit recipient to receive them. The existing delivery queue and bounded
retries apply. At normal application/service shutdown, workers stop first and mail gets up to ten
seconds to flush; unsent messages remain on disk for the next startup. Power loss or forced process
termination cannot send a notification at the moment of interruption.

In the web Reports page, **Open review** and **Open** for a full branch report open an inline dialog.
Close it with **Close** or Escape; Markdown and HTML downloads remain available.

## 3.8.2-experimental: budget-limited review skips

Automatic review may request one separate model decision after exhausting the tool-output
character budget or model-round budget. The request contains bounded file numstats and diff
coverage, never the full exhausted conversation. Only a valid SKIP with a reason permits
continuation. STOP, malformed responses, timeouts, API errors, unresolved tool errors and
notification/storage failures stop the project. Manual reviews do not automatically skip.

Skipped reviews have a separate `skipped` outcome (never `clean`). The report and a durable
email notification to explicitly configured recipients must be saved before branch/cursor
advancement. Enable email and configure recipients to use this feature; temporary delivery
failures are retried by the existing mail queue. No validated findings exist before the agent
produces its final report; internal reasoning is not promoted to confirmed findings.

Three consecutive budget skips are allowed. The next commit is still reviewed normally.
If the model proposes another SKIP while the counter is three, the project stops and that
commit remains pending. A successful complete review resets the counter. The counter is
stored in state.json alongside the cursor, outside the reports database, and survives restart.
A skipped commit can be reviewed manually without rewinding the queue.
Manual Start with a nonzero skip counter asks for confirmation in Web and Desktop.
Confirming resets the counter; cancel leaves it unchanged. Autostart never resets it.

Reports retain schema version 2: no additional columns are needed. The skipped status uses
an explicit marker in the existing failure text, so older versions can read reports and
replace them normally. Databases produced by 3.8.0-experimental are converted back to schema
2 automatically, preserving reports and skipped statuses.
Validation: `dotnet run --project checks/BudgetSkip/BudgetSkip.csproj`.

## 3.8.3-experimental — large commit reviews

Desktop and Service automatically plan patches exceeding 16,000 characters. Each
review packet includes the changed-path map, a hunk or bounded patch fragment and
literal symbol matches from the reviewed commit, including unchanged callers.
The model can request additional committed source. Each packet starts a fresh
conversation. The host counts validated packets and runs a final cross-file pass
with outstanding questions before accepting a report. Requests, time and evidence
share the configured commit budget.

For added and deleted C# string arrays with a recognized initializer, the host
checks the structure of consecutive literal rows and supplies their count, samples
and duplicate count. The underlying values remain accessible through Git tools.
Submodule changes and patches beyond the planner's local size limits use the
existing paged review protocol.

### Resuming packet reviews

Desktop and Service save each validated packet before starting the next one. The
project setting **Retry model response errors after saving packet progress** is
off by default. Enable it to retry a malformed or empty model response once
from the last saved packet. A further automatic retry requires another validated
packet. The same rule applies to the final cross-file review. Manual Stop,
scheduled pauses, and Git or configuration errors keep their existing behavior.

In 3.8.14 each draft finding goes through a separate final check against the
committed source on both sides of the change. A nonempty draft gets one audit
request and at most one clarification request within the review deadline. The
auditor can request a specific file and line, correct the location, merge a
duplicate, or withdraw a claim. An unresolved claim is listed under **Needs
verification** and is excluded from the confirmed finding count. A clean draft
requires no audit request.
