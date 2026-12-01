using System.Text;
using System.Text.RegularExpressions;
using KommitEye.Models;
using Microsoft.Data.Sqlite;

namespace KommitEye.Services;

public sealed record ReportSummary(string Name, DateTimeOffset Modified, long Size);

/// <summary>SQLite is authoritative; Markdown files are legacy input or disposable exports.</summary>
public sealed partial class ReportStore
{
    private readonly string _connection;

    public ReportStore(string directory)
    {
        Directory.CreateDirectory(directory);
        var existing = File.Exists(Path.Combine(directory, "reports.db"));
        _connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "reports.db"),
            ForeignKeys = true,
            DefaultTimeout = 15
        }.ToString();
        using var db = Open();
        using var version = Command(db, null, "PRAGMA user_version");
        var current = Convert.ToInt32(version.ExecuteScalar());
        if (current > 4) throw new InvalidOperationException("Unsupported reports database version.");
        if (existing && current < 4 && !File.Exists(Path.Combine(directory, "reports.pre-4.2.0.db")))
        {
            using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "reports.pre-4.2.0.db"), Pooling = false }.ToString());
            backup.Open(); db.BackupDatabase(backup);
        }
        using (var wal = Command(db, null, "PRAGMA journal_mode=WAL")) wal.ExecuteNonQuery();
        using (var transaction = db.BeginTransaction())
        {
            using var schema = Command(db, transaction, """
                CREATE TABLE IF NOT EXISTS report_groups(
                    id INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    repository_key TEXT,
                    branch TEXT,
                    header TEXT NOT NULL,
                    modified TEXT NOT NULL,
                    archived INTEGER NOT NULL DEFAULT 0);
                CREATE UNIQUE INDEX IF NOT EXISTS report_names ON report_groups(name) WHERE archived=0;
                CREATE UNIQUE INDEX IF NOT EXISTS report_identity
                    ON report_groups(repository_key,branch) WHERE archived=0 AND repository_key IS NOT NULL;
                CREATE TABLE IF NOT EXISTS reviews(
                    id INTEGER PRIMARY KEY,
                    group_id INTEGER NOT NULL REFERENCES report_groups(id),
                    commit_sha TEXT NOT NULL,
                    author TEXT, author_email TEXT, commit_date TEXT, subject TEXT,
                    reviewed_at TEXT, manual INTEGER, failure TEXT, empty_diff INTEGER,
                    duration_ticks INTEGER, unstructured_response TEXT,
                    markdown TEXT NOT NULL,
                    UNIQUE(group_id,commit_sha));
                CREATE TABLE IF NOT EXISTS findings(
                    review_id INTEGER NOT NULL REFERENCES reviews(id) ON DELETE CASCADE,
                    ordinal INTEGER NOT NULL,
                    file TEXT NOT NULL, line INTEGER, side TEXT NOT NULL, description TEXT NOT NULL,
                    PRIMARY KEY(review_id,ordinal));
                CREATE TABLE IF NOT EXISTS legacy_imports(
                    name TEXT PRIMARY KEY, original_markdown TEXT NOT NULL,
                    imported_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS pending_review_checks(
                    review_id INTEGER PRIMARY KEY REFERENCES reviews(id) ON DELETE CASCADE);
                CREATE TABLE IF NOT EXISTS excluded_reviews(
                    review_id INTEGER PRIMARY KEY REFERENCES reviews(id) ON DELETE CASCADE);
                """);
            schema.ExecuteNonQuery();
            // Repair the first experimental build's schema without losing its reports.
            // New skips use the existing failure field; old builds can read and overwrite it.
            using (var columns = Command(db, transaction, "SELECT COUNT(*) FROM pragma_table_info('reviews') WHERE name='budget_skipped'"))
            {
                if (Convert.ToInt32(columns.ExecuteScalar()) != 0)
                {
                    using var repair = Command(db, transaction, """
                        UPDATE reviews SET failure='[budget-skip] ' || COALESCE(failure,'Review incomplete')
                        WHERE budget_skipped=1 AND substr(COALESCE(failure,''),1,14) <> '[budget-skip] ';
                        ALTER TABLE reviews DROP COLUMN budget_skipped;
                        """);
                    repair.ExecuteNonQuery();
                }
            }
            CreateAuthorSchema(db, transaction);
            transaction.Commit();
        }
        MigrateRuns(db);
        using (var details = Command(db, null, """
            CREATE TABLE IF NOT EXISTS review_commit_details(
                review_id INTEGER PRIMARY KEY REFERENCES reviews(id) ON DELETE CASCADE,
                message TEXT NOT NULL, files INTEGER, added_lines INTEGER, deleted_lines INTEGER, binary_files INTEGER);
            """)) details.ExecuteNonQuery();
        ImportLegacy(db, Path.Combine(directory, "reports"));
        BindImportedRuns(db);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static string RepositoryKey(string identity)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(identity));
        return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }

    private static long? FindGroup(SqliteConnection db, SqliteTransaction? transaction, string name)
    {
        using var command = Command(db, transaction,
            "SELECT id FROM report_groups WHERE name=$name AND archived=0", ("$name", name));
        return command.ExecuteScalar() is long id ? id : null;
    }

    private static void ImportLegacy(SqliteConnection db, string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory, "*.md").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            using var transaction = db.BeginTransaction();
            using var imported = Command(db, transaction, "SELECT 1 FROM legacy_imports WHERE name=$name", ("$name", name));
            if (imported.ExecuteScalar() is not null) { transaction.Commit(); continue; }
            // Never re-import a generated export, including one belonging to an archived group.
            using var known = Command(db, transaction, "SELECT 1 FROM report_groups WHERE name=$name", ("$name", name));
            if (known.ExecuteScalar() is not null) { transaction.Commit(); continue; }
            var markdown = File.ReadAllText(path);
            var entries = SplitLegacy(markdown);
            var header = entries.Count == 0 ? markdown : markdown[..entries[0].Offset];
            using var group = Command(db, transaction, """
                INSERT INTO report_groups(name,header,modified) VALUES($name,$header,$modified) RETURNING id
                """, ("$name", name), ("$header", header), ("$modified", File.GetLastWriteTimeUtc(path).ToString("O")));
            var groupId = (long)group.ExecuteScalar()!;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var end = i + 1 < entries.Count ? entries[i + 1].Offset : markdown.Length;
                using var review = Command(db, transaction, """
                    INSERT INTO reviews(group_id,commit_sha,markdown) VALUES($group,$sha,$markdown)
                    ON CONFLICT(group_id,commit_sha) WHERE archived=0 DO UPDATE SET markdown=excluded.markdown
                    """, ("$group", groupId), ("$sha", entry.Sha), ("$markdown", markdown[entry.Offset..end]));
                review.ExecuteNonQuery();
            }
            using var source = Command(db, transaction,
                "INSERT INTO legacy_imports VALUES($name,$markdown,$now)",
                ("$name", name), ("$markdown", markdown), ("$now", DateTimeOffset.UtcNow.ToString("O")));
            source.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    private static List<(int Offset, string Sha)> SplitLegacy(string markdown)
    {
        var result = new List<(int, string)>();
        var offset = 0;
        var inFence = false;
        var lines = markdown.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.StartsWith("```", StringComparison.Ordinal)) inFence = !inFence;
            if (!inFence && i + 1 < lines.Length && lines[i + 1].StartsWith("## `", StringComparison.Ordinal))
            {
                var match = Regex.Match(line, @"^<!-- (?:commit:([0-9a-fA-F]+)|manual-review:([0-9a-fA-F]+):.*?) -->$");
                if (match.Success) result.Add((offset, (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).ToLowerInvariant()));
            }
            offset += lines[i].Length + 1;
        }
        return result;
    }

    public void Save(string name, string legacyName, string repositoryIdentity, string branch,
        CommitInfo commit, ReviewResult result, bool manual, string markdown, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var db = Open();
        using var transaction = db.BeginTransaction();
        var key = RepositoryKey(repositoryIdentity);
        using var lookup = Command(db, transaction,
            "SELECT id FROM report_groups WHERE repository_key=$key AND branch=$branch AND archived=0",
            ("$key", key), ("$branch", branch));
        var groupId = lookup.ExecuteScalar() as long? ?? FindGroup(db, transaction, name) ?? FindGroup(db, transaction, legacyName);
        var now = DateTimeOffset.UtcNow.ToString("O");
        if (groupId is null)
        {
            using var insert = Command(db, transaction, """
                INSERT INTO report_groups(name,repository_key,branch,header,modified)
                VALUES($name,$key,$branch,$header,$now) RETURNING id
                """, ("$name", name), ("$key", key), ("$branch", branch),
                ("$header", Localization.Text("# Git review report", "# Отчет проверки Git") + Environment.NewLine + Environment.NewLine),
                ("$now", now));
            groupId = (long)insert.ExecuteScalar()!;
        }
        else
        {
            using var bind = Command(db, transaction, """
                UPDATE report_groups SET repository_key=$key,branch=$branch,modified=$now WHERE id=$id
                """, ("$key", key), ("$branch", branch), ("$now", now), ("$id", groupId));
            bind.ExecuteNonQuery();
        }
        var runId = ReviewTrace.Current?.RunId;
        if (runId is null)
        {
            using var run = Command(db, transaction, """
                INSERT INTO review_runs(project_id,repository,branch,sha,started_at,finished_at,status,details_retained,legacy)
                VALUES($project,$repository,$branch,$sha,$now,$now,'imported',0,1) RETURNING id
                """, ("$project", "legacy:" + groupId), ("$repository", key), ("$branch", branch), ("$sha", commit.Sha), ("$now", now));
            runId = (long)run.ExecuteScalar()!;
        }
        using (var archive = Command(db, transaction,
            "UPDATE reviews SET archived=1 WHERE group_id=$group AND commit_sha=$sha AND archived=0",
            ("$group", groupId), ("$sha", commit.Sha.ToLowerInvariant()))) archive.ExecuteNonQuery();
        using var save = Command(db, transaction, """
            INSERT INTO reviews(group_id,commit_sha,author,author_email,commit_date,subject,reviewed_at,
                manual,failure,empty_diff,duration_ticks,unstructured_response,markdown,run_id)
            VALUES($group,$sha,$author,$email,$date,$subject,$now,$manual,$failure,$empty,$duration,$raw,$markdown,$run)
            RETURNING id
            """, ("$group", groupId), ("$sha", commit.Sha.ToLowerInvariant()), ("$author", commit.Author),
            ("$email", commit.AuthorEmail), ("$date", commit.Date.ToString("O")), ("$subject", commit.Subject),
            ("$now", now), ("$manual", manual), ("$failure", result.BudgetSkipped ? "[budget-skip] " + result.Failure : result.Failure), ("$empty", result.EmptyDiff),
            ("$duration", result.AnalysisDuration?.Ticks), ("$raw", result.UnstructuredResponse), ("$markdown", markdown), ("$run", runId));
        var reviewId = (long)save.ExecuteScalar()!;
        using (var details = Command(db, transaction, "INSERT INTO review_commit_details VALUES($id,$message,$files,$added,$deleted,$binary)",
            ("$id", reviewId), ("$message", commit.Message), ("$files", commit.Size?.Files), ("$added", commit.Size?.AddedLines),
            ("$deleted", commit.Size?.DeletedLines), ("$binary", commit.Size?.BinaryFiles))) details.ExecuteNonQuery();
        using (var scope = Command(db, transaction, result.AllFilesExcluded
            ? "INSERT OR IGNORE INTO excluded_reviews(review_id) VALUES($id)"
            : "DELETE FROM excluded_reviews WHERE review_id=$id", ("$id", reviewId)))
            scope.ExecuteNonQuery();
        using (var pending = Command(db, transaction, result.NeedsVerification.Count > 0
            ? "INSERT OR IGNORE INTO pending_review_checks(review_id) VALUES($id)"
            : "DELETE FROM pending_review_checks WHERE review_id=$id", ("$id", reviewId)))
            pending.ExecuteNonQuery();
        using (var clear = Command(db, transaction, "DELETE FROM findings WHERE review_id=$id", ("$id", reviewId)))
            clear.ExecuteNonQuery();
        for (var i = 0; i < result.Findings.Count; i++)
        {
            var finding = result.Findings[i];
            using var insert = Command(db, transaction, """
                INSERT INTO findings VALUES($id,$ordinal,$file,$line,$side,$description)
                """, ("$id", reviewId), ("$ordinal", i), ("$file", finding.File),
                ("$line", finding.Line), ("$side", finding.Side), ("$description", finding.Description));
            insert.ExecuteNonQuery();
        }
        if (string.IsNullOrEmpty(result.Failure) && result.UnstructuredResponse is null)
        {
            using var notice = Command(db, transaction,
                "INSERT INTO portal_notices(kind,email,payload) VALUES('review',$email,$payload) ON CONFLICT DO NOTHING",
                ("$email", commit.AuthorEmail.Trim().ToLowerInvariant()), ("$payload", reviewId.ToString()));
            notice.ExecuteNonQuery();
        }
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public IReadOnlyList<ReportSummary> List()
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT g.name,g.modified,length(CAST(g.header AS BLOB)) +
                COALESCE((SELECT SUM(length(CAST(r.markdown AS BLOB))) FROM reviews r WHERE r.group_id=g.id AND r.archived=0),0)
            FROM report_groups g WHERE g.archived=0 ORDER BY g.modified DESC,g.id DESC
            """);
        using var rows = command.ExecuteReader();
        var result = new List<ReportSummary>();
        while (rows.Read()) result.Add(new(rows.GetString(0), DateTimeOffset.Parse(rows.GetString(1)), rows.GetInt64(2)));
        return result;
    }

    public string? Read(string name)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        using var header = Command(db, transaction, "SELECT id,header FROM report_groups WHERE name=$name AND archived=0", ("$name", name));
        long id;
        var text = new StringBuilder();
        using (var row = header.ExecuteReader())
        {
            if (!row.Read()) return null;
            id = row.GetInt64(0);
            text.Append(row.GetString(1));
        }
        using var entries = Command(db, transaction, "SELECT markdown FROM reviews r WHERE group_id=$id AND archived=0 ORDER BY (SELECT MIN(h.id) FROM reviews h WHERE h.group_id=r.group_id AND h.commit_sha=r.commit_sha)", ("$id", id));
        using (var rows = entries.ExecuteReader()) while (rows.Read()) text.Append(rows.GetString(0));
        transaction.Commit();
        return text.ToString();
    }

    public void Clear(string name, string legacyName, string identity, string branch)
    {
        using var db = Open();
        using var command = Command(db, null, """
            UPDATE report_groups SET archived=1 WHERE archived=0 AND
                (name=$name OR name=$legacy OR (repository_key=$key AND branch=$branch))
            """, ("$name", name), ("$legacy", legacyName), ("$key", RepositoryKey(identity)), ("$branch", branch));
        command.ExecuteNonQuery();
    }

    public string? ReadForRepository(string name, string legacyName, string identity, string branch)
    {
        using var db = Open();
        using var command = Command(db, null, """
            SELECT name FROM report_groups WHERE repository_key=$key AND branch=$branch AND archived=0
            """, ("$key", RepositoryKey(identity)), ("$branch", branch));
        var storedName = command.ExecuteScalar() as string;
        return storedName is not null ? Read(storedName) : Read(name) ?? Read(legacyName);
    }
}
