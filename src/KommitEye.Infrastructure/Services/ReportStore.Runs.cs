using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using KommitEye.Models;

namespace KommitEye.Services;

public sealed record ReviewRun(long Id, string ProjectId, string Repository, string Branch, string Sha,
    string Model, string Configuration, string StartedAt, string? FinishedAt, string Status, string? Error,
    bool DetailsRetained, bool Legacy, double DurationMs, int Findings)
{
    public string? Subject { get; init; }
    public string ShortSha => Sha[..Math.Min(8, Sha.Length)];
    public string StartedLabel => DateTimeOffset.Parse(StartedAt).LocalDateTime.ToString("g");
    public string StatusLabel => Status switch
    {
        "running" => Localization.Text("Running", "В работе"),
        "completed" => Localization.Text("Completed", "Завершено"),
        "failed" => Localization.Text("Failed", "Ошибка"),
        "canceled" => Localization.Text("Canceled", "Отменено"),
        "interrupted" => Localization.Text("Interrupted", "Прервано"),
        "paused" => Localization.Text("Paused", "Пауза"),
        "skipped" => Localization.Text("Skipped", "Пропущено"),
        "imported" => Localization.Text("Imported", "Перенесено"),
        _ => Status
    };
    public string DetailsLabel => DetailsRetained ? Localization.Text("Available", "Доступен") : Localization.Text("Expired / cleared", "Удалён");
}
public sealed record RunLogEntry(long Id, string Time, string Kind, string? CallId, string Message);
public sealed record JournalEvent(long Id, string Time, string Kind, string Message, string? CallId, string? Status, double? DurationMs);
public sealed record ToolCallDetail(string CallId, long RunId, string Tool, string Model, string? ProviderCallId,
    string? RetryOf, string StartedAt, string? FinishedAt, string Status, double DurationMs,
    string Arguments, string? Result, string? Error);
public sealed record ToolPerformance(string Tool, long Calls, long Errors, long Timeouts, long Retries, double DurationMs, long OutputCharacters);
public sealed record ModelPerformance(string Model, string Provider, string Configuration, string Parameters,
    int Runs, int Completed, int Failed, int Canceled, int Skipped, double MedianMs, double P95Ms,
    long InputTokens, long OutputTokens, long TotalTokens, long Requests, long MissingUsage,
    int Findings, IReadOnlyList<ToolPerformance> Tools)
{
    public string ModelLabel => Model + " · " + Configuration[..Math.Min(8, Configuration.Length)];
    public double TokensPerRun => Runs == 0 ? 0 : (double)TotalTokens / Runs;
    public double CallsPerRun => Runs == 0 ? 0 : (double)Tools.Sum(t => t.Calls) / Runs;
}

public sealed partial class ReportStore
{
    // The table rebuild removes the old UNIQUE(group_id,commit_sha), without changing review IDs.
    // Foreign keys are disabled only on this connection, outside the migration transaction.
    private static void MigrateRuns(SqliteConnection db)
    {
        using (var off = Command(db, null, "PRAGMA foreign_keys=OFF")) off.ExecuteNonQuery();
        try
        {
            using var tx = db.BeginTransaction();
            using var schema = Command(db, tx, """
                CREATE TABLE IF NOT EXISTS review_models(
                    key TEXT PRIMARY KEY, model TEXT NOT NULL, provider TEXT NOT NULL, parameters TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS review_runs(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, project_id TEXT NOT NULL, repository TEXT NOT NULL,
                    branch TEXT NOT NULL, sha TEXT NOT NULL, model_key TEXT REFERENCES review_models(key),
                    started_at TEXT NOT NULL, finished_at TEXT, status TEXT NOT NULL, error TEXT,
                    details_retained INTEGER NOT NULL DEFAULT 1, legacy INTEGER NOT NULL DEFAULT 0,
                    duration_ms REAL NOT NULL DEFAULT 0, findings INTEGER NOT NULL DEFAULT 0,
                    next_call INTEGER NOT NULL DEFAULT 0);
                CREATE INDEX IF NOT EXISTS runs_project ON review_runs(project_id,id);
                CREATE TABLE IF NOT EXISTS run_logs(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, run_id INTEGER NOT NULL REFERENCES review_runs(id),
                    time TEXT NOT NULL, kind TEXT NOT NULL, call_id TEXT, message TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS logs_run ON run_logs(run_id,id);
                CREATE INDEX IF NOT EXISTS logs_call ON run_logs(call_id,id);
                CREATE TABLE IF NOT EXISTS tool_calls(
                    run_id INTEGER NOT NULL REFERENCES review_runs(id), number INTEGER NOT NULL,
                    call_id TEXT NOT NULL UNIQUE, model_key TEXT NOT NULL REFERENCES review_models(key),
                    tool TEXT NOT NULL, provider_call_id TEXT, retry_of TEXT, started_at TEXT NOT NULL,
                    finished_at TEXT, status TEXT NOT NULL, duration_ms REAL NOT NULL DEFAULT 0,
                    arguments TEXT NOT NULL, result TEXT, error TEXT,
                    PRIMARY KEY(run_id,number));
                CREATE TABLE IF NOT EXISTS run_tool_stats(
                    run_id INTEGER NOT NULL REFERENCES review_runs(id), model_key TEXT NOT NULL REFERENCES review_models(key),
                    tool TEXT NOT NULL, calls INTEGER NOT NULL DEFAULT 0, errors INTEGER NOT NULL DEFAULT 0,
                    timeouts INTEGER NOT NULL DEFAULT 0, retries INTEGER NOT NULL DEFAULT 0,
                    duration_ms REAL NOT NULL DEFAULT 0, output_characters INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(run_id,model_key,tool));
                CREATE TABLE IF NOT EXISTS run_model_usage(
                    run_id INTEGER NOT NULL REFERENCES review_runs(id), model_key TEXT NOT NULL REFERENCES review_models(key),
                    input INTEGER NOT NULL DEFAULT 0, output INTEGER NOT NULL DEFAULT 0, total INTEGER NOT NULL DEFAULT 0,
                    requests INTEGER NOT NULL DEFAULT 0, missing INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(run_id,model_key));
                """);
            schema.ExecuteNonQuery();
            using var column = Command(db, tx, "SELECT count(*) FROM pragma_table_info('reviews') WHERE name='run_id'");
            if (Convert.ToInt32(column.ExecuteScalar()) == 0)
            {
                using var migrate = Command(db, tx, """
                    CREATE TABLE reviews_v4(
                        id INTEGER PRIMARY KEY, group_id INTEGER NOT NULL REFERENCES report_groups(id),
                        commit_sha TEXT NOT NULL, author TEXT, author_email TEXT, commit_date TEXT, subject TEXT,
                        reviewed_at TEXT, manual INTEGER, failure TEXT, empty_diff INTEGER,
                        duration_ticks INTEGER, unstructured_response TEXT, markdown TEXT NOT NULL,
                        run_id INTEGER REFERENCES review_runs(id), archived INTEGER NOT NULL DEFAULT 0);
                    INSERT INTO review_runs(id,project_id,repository,branch,sha,started_at,finished_at,status,details_retained,legacy,duration_ms)
                        SELECT r.id,'legacy:' || g.id,COALESCE(g.repository_key,g.name),COALESCE(g.branch,''),r.commit_sha,
                            COALESCE(r.reviewed_at,g.modified),r.reviewed_at,'imported',0,1,COALESCE(r.duration_ticks/10000.0,0)
                        FROM reviews r JOIN report_groups g ON r.group_id=g.id;
                    INSERT INTO reviews_v4 SELECT r.*,r.id,0 FROM reviews r;
                    DROP TABLE reviews;
                    ALTER TABLE reviews_v4 RENAME TO reviews;
                    """);
                migrate.ExecuteNonQuery();
            }
            using (var indexes = Command(db, tx, """
                CREATE UNIQUE INDEX IF NOT EXISTS current_review ON reviews(group_id,commit_sha) WHERE archived=0;
                CREATE INDEX IF NOT EXISTS reviews_run ON reviews(run_id);
                CREATE INDEX IF NOT EXISTS reviews_author_email ON reviews(lower(trim(author_email)));
                PRAGMA user_version=4;
                """)) indexes.ExecuteNonQuery();
            using (var check = Command(db, tx, "PRAGMA foreign_key_check"))
            using (var row = check.ExecuteReader())
                if (row.Read()) throw new InvalidDataException("Review migration failed foreign-key validation.");
            tx.Commit();
        }
        finally { using var on = Command(db, null, "PRAGMA foreign_keys=ON"); on.ExecuteNonQuery(); }
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");
    private static void BindImportedRuns(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var query = Command(db, tx, "SELECT r.id,COALESCE(g.repository_key,g.name),COALESCE(g.branch,''),r.commit_sha,COALESCE(r.reviewed_at,g.modified),g.id FROM reviews r JOIN report_groups g ON g.id=r.group_id WHERE run_id IS NULL");
        var pending = new List<(long Id, string Repository, string Branch, string Sha, string Date, long Group)>();
        using (var rows = query.ExecuteReader()) while (rows.Read()) pending.Add((rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetInt64(5)));
        foreach (var r in pending)
        {
            using var insert = Command(db, tx, """
                INSERT INTO review_runs(project_id,repository,branch,sha,started_at,status,details_retained,legacy)
                VALUES($project,$repository,$branch,$sha,$date,'imported',0,1);
                UPDATE reviews SET run_id=last_insert_rowid() WHERE id=$id;
                """, ("$project", "legacy:" + r.Group), ("$repository", r.Repository), ("$branch", r.Branch), ("$sha", r.Sha), ("$date", r.Date), ("$id", r.Id));
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public string RegisterModel(ModelProfile profile)
    {
        var uri = new Uri(profile.Endpoint);
        var provider = uri.GetLeftPart(UriPartial.Path);
        if (!string.IsNullOrEmpty(uri.UserInfo)) provider = new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.GetLeftPart(UriPartial.Path);
        var parameters = JsonSerializer.Serialize(profile.Parameters);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.Model + "\n" + provider + "\n" + parameters))).ToLowerInvariant();
        using var db = Open();
        using var command = Command(db, null, "INSERT OR IGNORE INTO review_models VALUES($key,$model,$provider,$parameters)",
            ("$key", key), ("$model", profile.Model), ("$provider", provider), ("$parameters", parameters));
        command.ExecuteNonQuery();
        return key;
    }

    public long StartRun(string projectId, string repository, string branch, string sha, string modelKey)
    {
        using var db = Open();
        using var command = Command(db, null, """
            INSERT INTO review_runs(project_id,repository,branch,sha,model_key,started_at,status)
            VALUES($project,$repository,$branch,$sha,$model,$now,'running') RETURNING id
            """, ("$project", projectId), ("$repository", RepositoryKey(repository)), ("$branch", branch),
            ("$sha", sha), ("$model", modelKey), ("$now", Now()));
        return (long)command.ExecuteScalar()!;
    }

    public void FinishRun(long id, string status, double durationMs, int findings, string? error)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using (var command = Command(db, tx, """
            UPDATE review_runs SET status=$status,finished_at=$now,duration_ms=$duration,findings=$findings,error=$error
            WHERE id=$id AND status='running'
            """, ("$id", id), ("$status", status), ("$now", Now()), ("$duration", durationMs),
            ("$findings", findings), ("$error", error is null ? null : ReviewTrace.Redact(error)))) command.ExecuteNonQuery();
        using (var prune = Command(db, tx, """
            UPDATE review_runs SET details_retained=0 WHERE id IN (
                SELECT id FROM review_runs WHERE project_id=(SELECT project_id FROM review_runs WHERE id=$id)
                AND status<>'running' AND legacy=0 ORDER BY id DESC LIMIT -1 OFFSET 100);
            DELETE FROM run_logs WHERE run_id IN (SELECT id FROM review_runs WHERE details_retained=0);
            DELETE FROM tool_calls WHERE run_id IN (SELECT id FROM review_runs WHERE details_retained=0);
            """, ("$id", id))) prune.ExecuteNonQuery();
        tx.Commit();
    }

    public void AppendRunLog(long runId, string kind, string message, string? callId = null)
    {
        using var db = Open();
        using var command = Command(db, null, """
            INSERT INTO run_logs(run_id,time,kind,call_id,message)
            SELECT id,$now,$kind,$call,$message FROM review_runs WHERE id=$id AND details_retained=1
            """, ("$id", runId), ("$now", Now()), ("$kind", kind), ("$call", callId), ("$message", ReviewTrace.Redact(message)));
        command.ExecuteNonQuery();
    }

    public (string Id, string? RetryOf) StartTool(long runId, string modelKey, string tool, string arguments, string? providerId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var number = Command(db, tx, "UPDATE review_runs SET next_call=next_call+1 WHERE id=$id AND status='running' RETURNING next_call", ("$id", runId));
        var ordinal = number.ExecuteScalar() as long? ?? throw new InvalidOperationException("Review run is not active.");
        var id = $"{runId}_{ordinal:000}";
        arguments = ReviewTrace.Redact(arguments);
        using var previous = Command(db, tx, """
            SELECT CASE WHEN status IN ('failed','timeout') THEN call_id END
            FROM tool_calls WHERE run_id=$id AND tool=$tool AND arguments=$arguments
            ORDER BY number DESC LIMIT 1
            """, ("$id", runId), ("$tool", tool), ("$arguments", arguments));
        var retry = previous.ExecuteScalar() as string;
        using (var insert = Command(db, tx, """
            INSERT INTO tool_calls(run_id,number,call_id,model_key,tool,provider_call_id,retry_of,started_at,status,arguments)
            VALUES($run,$number,$id,$model,$tool,$provider,$retry,$now,'running',$arguments);
            INSERT INTO run_tool_stats(run_id,model_key,tool,calls,retries) VALUES($run,$model,$tool,1,$retries)
            ON CONFLICT(run_id,model_key,tool) DO UPDATE SET calls=calls+1,retries=retries+$retries;
            """, ("$run", runId), ("$number", ordinal), ("$id", id), ("$model", modelKey), ("$tool", tool),
            ("$provider", providerId), ("$retry", retry), ("$retries", retry is null ? 0 : 1), ("$now", Now()), ("$arguments", arguments))) insert.ExecuteNonQuery();
        tx.Commit();
        return (id, retry);
    }

    public void FinishTool(string id, string status, double duration, string? result, string? error)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var update = Command(db, tx, """
            UPDATE tool_calls SET status=$status,finished_at=$now,duration_ms=$duration,result=$result,error=$error
            WHERE call_id=$id AND status='running' RETURNING run_id,model_key,tool
            """, ("$id", id), ("$status", status), ("$now", Now()), ("$duration", duration),
            ("$result", result is null ? null : ReviewTrace.Redact(result)), ("$error", error is null ? null : ReviewTrace.Redact(error)));
        long run; string model, tool;
        using (var row = update.ExecuteReader()) { if (!row.Read()) return; run = row.GetInt64(0); model = row.GetString(1); tool = row.GetString(2); }
        using (var stats = Command(db, tx, """
            UPDATE run_tool_stats SET errors=errors+$error,timeouts=timeouts+$timeout,
                duration_ms=duration_ms+$duration,output_characters=output_characters+$output
            WHERE run_id=$run AND model_key=$model AND tool=$tool
            """, ("$run", run), ("$model", model), ("$tool", tool), ("$error", status == "completed" ? 0 : 1),
            ("$timeout", status == "timeout" ? 1 : 0), ("$duration", duration), ("$output", result?.Length ?? 0))) stats.ExecuteNonQuery();
        tx.Commit();
    }

    public void RecordRunUsage(long runId, string modelKey, TokenUsage? usage)
    {
        using var db = Open();
        using var command = Command(db, null, """
            INSERT INTO run_model_usage VALUES($run,$model,$input,$output,$total,1,$missing)
            ON CONFLICT(run_id,model_key) DO UPDATE SET input=input+$input,output=output+$output,total=total+$total,
                requests=requests+1,missing=missing+$missing
            """, ("$run", runId), ("$model", modelKey), ("$input", usage?.Input ?? 0), ("$output", usage?.Output ?? 0),
            ("$total", usage?.Total ?? 0), ("$missing", usage is null || !usage.HasInput || !usage.HasOutput ? 1 : 0));
        command.ExecuteNonQuery();
    }

    // Called by the host once at startup, never by readers or constructors.
    public void RecoverInterruptedRuns()
    {
        using var db = Open();
        using var calls = Command(db, null, "SELECT call_id FROM tool_calls WHERE status='running'");
        var ids = new List<string>();
        using (var rows = calls.ExecuteReader()) while (rows.Read()) ids.Add(rows.GetString(0));
        foreach (var id in ids) FinishTool(id, "interrupted", 0, null, "Application stopped before the tool finished; duration unknown.");
        foreach (var run in Runs(null, status: "running", limit: int.MaxValue))
        {
            AppendRunLog(run.Id, "journal", $"run={run.Id} interrupted: application stopped before review completed.");
            FinishRun(run.Id, "interrupted", 0, 0, "Application stopped; duration unknown.");
        }
    }

    public IReadOnlyList<ReviewRun> Runs(string? project, long? before = null, string? status = null, int limit = 100,
        string? search = null, long? id = null) =>
        ReadRunPage(project, before, status, limit, search, id, null).Items;

    public DiagnosticPage<ReviewRun> DiagnosticRunPage(string? search, string? status, int page) =>
        ReadRunPage(null, null, status, 25, search, null, page);

    private DiagnosticPage<ReviewRun> ReadRunPage(string? project, long? before, string? status, int limit,
        string? search, long? id, int? page) =>
        ReadDiagnosticPage<ReviewRun>("""
            SELECT r.id,r.project_id,r.repository,r.branch,r.sha,COALESCE(m.model,''),COALESCE(r.model_key,''),
                r.started_at,r.finished_at,r.status,r.error,r.details_retained,r.legacy,r.duration_ms,r.findings,
                (SELECT subject FROM reviews WHERE run_id=r.id ORDER BY id DESC LIMIT 1) AS commit_title
            FROM review_runs r LEFT JOIN review_models m ON m.key=r.model_key
            WHERE ($project IS NULL OR r.project_id=$project) AND ($before IS NULL OR r.id<$before)
                AND ($status IS NULL OR r.status=$status) AND ($id IS NULL OR r.id=$id)
                AND ($search='' OR instr(lower(r.sha),lower($search))>0 OR instr(lower(r.branch),lower($search))>0
                    OR instr(lower(r.repository),lower($search))>0 OR instr(lower(commit_title),lower($search))>0
                    OR cast(r.id as text)=$search)
            """, "r.id DESC", page, limit,
            rows => new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetString(4),
            rows.GetString(5), rows.GetString(6), rows.GetString(7), rows.IsDBNull(8) ? null : rows.GetString(8), rows.GetString(9),
            rows.IsDBNull(10) ? null : rows.GetString(10), rows.GetBoolean(11), rows.GetBoolean(12), rows.GetDouble(13), rows.GetInt32(14)) { Subject = rows.IsDBNull(15) ? null : rows.GetString(15) },
            ("$project", project), ("$before", before), ("$status", status), ("$search", search?.Trim() ?? ""), ("$id", id));

    public IReadOnlyList<RunLogEntry> RunLogs(long runId, long after = 0, string? callId = null, int limit = 500)
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT id,time,kind,call_id,message FROM run_logs WHERE run_id=$run AND id>$after
                AND ($call IS NULL OR call_id=$call) ORDER BY id LIMIT $limit
            """, ("$run", runId), ("$after", after), ("$call", callId), ("$limit", Math.Clamp(limit, 1, 2000)));
        using var rows = command.ExecuteReader();
        var entries = new List<RunLogEntry>();
        while (rows.Read()) entries.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3),
            rows.GetString(2) == "journal" ? JournalText.ForDisplay(rows.GetString(4)) : rows.GetString(4)));
        return entries;
    }

    public string RunLogText(long runId, string? callId = null)
    {
        var text = new StringBuilder(); long after = 0;
        while (true)
        {
            var page = RunLogs(runId, after, callId);
            if (page.Count == 0) break;
            foreach (var line in page) text.AppendLine($"{line.Time} | run={runId}{(line.CallId is null ? "" : " call_id=" + line.CallId)} | {line.Kind} | {line.Message}");
            after = page[^1].Id;
        }
        return text.ToString();
    }

    public List<JournalEvent>? HumanJournal(string project, long? latest)
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT l.id,l.time,l.kind,CASE WHEN l.kind='tool' THEN t.tool ELSE l.message END,
                l.call_id,t.status,t.duration_ms
            FROM review_runs r JOIN run_logs l ON l.run_id=r.id
            LEFT JOIN tool_calls t ON l.kind='tool' AND t.call_id=l.call_id
            WHERE r.project_id=$project AND (
                (l.kind='model' AND (l.message GLOB 'MODEL response |*' OR l.message GLOB 'Confirmed finding *'
                    OR l.message GLOB 'Finding [0-9]* needs verification:*'))
                OR (l.kind='tool' AND t.call_id IS NOT NULL AND substr(l.message,1,length(t.tool)+8) <> t.tool || ' started')
                OR (l.kind='journal' AND (l.message GLOB 'Review * | run=*' OR l.message GLOB 'run=* interrupted:*')))
            ORDER BY l.id DESC LIMIT 80
            """, ("$project", project));
        using var rows = command.ExecuteReader();
        var entries = new List<JournalEvent>();
        var characters = 0;
        while (rows.Read())
        {
            if (entries.Count == 0 && rows.GetInt64(0) == latest) return null;
            var kind = rows.GetString(2);
            var message = kind == "journal" ? JournalText.ForDisplay(rows.GetString(3)) : rows.GetString(3);
            entries.Add(new(rows.GetInt64(0), rows.GetString(1), kind, message,
                rows.IsDBNull(4) ? null : rows.GetString(4), rows.IsDBNull(5) ? null : rows.GetString(5),
                kind == "model" && message.StartsWith("MODEL response |", StringComparison.Ordinal)
                    ? ParseResponseHeader(message).DurationMs : rows.IsDBNull(6) ? null : rows.GetDouble(6)));
            characters += message.Length;
            if (characters >= 256000) break; // Keep a model response whole, including its JSON.
        }
        entries.Reverse();
        return entries;
    }

    public string DetailTail(string? project, long? runId = null)
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT l.time,l.run_id,l.call_id,l.message,l.kind FROM run_logs l JOIN review_runs r ON r.id=l.run_id
            WHERE ($project IS NULL OR r.project_id=$project) AND ($run IS NULL OR r.id=$run)
            ORDER BY l.id DESC LIMIT 500
            """, ("$project", project), ("$run", runId));
        using var rows = command.ExecuteReader();
        var lines = new List<string>(); var length = 0;
        while (rows.Read() && length < 128000)
        {
            var message = rows.GetString(4) == "journal" ? JournalText.ForDisplay(rows.GetString(3)) : rows.GetString(3);
            var line = $"{rows.GetString(0)} | run={rows.GetInt64(1)}{(rows.IsDBNull(2) ? "" : " call_id=" + rows.GetString(2))} | {message}\n";
            if (line.Length > 128000 - length) line = line[^(128000 - length)..];
            lines.Add(line); length += line.Length;
        }
        lines.Reverse(); return string.Concat(lines);
    }

    public ToolCallDetail? ToolCall(string id)
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT t.call_id,t.run_id,t.tool,m.model,t.provider_call_id,t.retry_of,t.started_at,t.finished_at,
                t.status,t.duration_ms,t.arguments,t.result,t.error
            FROM tool_calls t JOIN review_models m ON m.key=t.model_key WHERE t.call_id=$id
            """, ("$id", id));
        using var row = command.ExecuteReader();
        return !row.Read() ? null : new(row.GetString(0), row.GetInt64(1), row.GetString(2), row.GetString(3),
            row.IsDBNull(4) ? null : row.GetString(4), row.IsDBNull(5) ? null : row.GetString(5), row.GetString(6),
            row.IsDBNull(7) ? null : row.GetString(7), row.GetString(8), row.GetDouble(9), row.GetString(10),
            row.IsDBNull(11) ? null : row.GetString(11), row.IsDBNull(12) ? null : row.GetString(12));
    }

    public void ClearRunDetails(string project)
    {
        using var db = Open(); using var tx = db.BeginTransaction();
        using var command = Command(db, tx, """
            UPDATE review_runs SET details_retained=0 WHERE project_id=$project AND status<>'running';
            DELETE FROM run_logs WHERE run_id IN (SELECT id FROM review_runs WHERE project_id=$project AND details_retained=0);
            DELETE FROM tool_calls WHERE run_id IN (SELECT id FROM review_runs WHERE project_id=$project AND details_retained=0);
            """, ("$project", project));
        command.ExecuteNonQuery(); tx.Commit();
    }
}
