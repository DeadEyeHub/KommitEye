using System.Text;

namespace KommitEye.Services;

public sealed partial class ReportStore
{
    public async Task WriteRetainedLogAsync(Stream destination, string? project = null, CancellationToken token = default)
    {
        // A single SQLite read snapshot keeps retention/cleanup from mixing versions
        // during an export. Stream records rather than allocating the complete log.
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        using var command = Command(db, transaction, """
            SELECT r.id,r.project_id,r.repository,r.branch,r.sha,COALESCE(m.model,''),r.model_key,
                r.started_at,r.finished_at,r.status,r.error,l.id,l.time,l.kind,l.call_id,l.message
            FROM review_runs r LEFT JOIN review_models m ON m.key=r.model_key
            LEFT JOIN run_logs l ON l.run_id=r.id
            WHERE r.details_retained=1 AND ($project IS NULL OR r.project_id=$project)
            ORDER BY r.id,l.id
            """, ("$project", project));
        using var rows = command.ExecuteReader();
        await using var writer = new StreamWriter(destination, new UTF8Encoding(false), 65536, leaveOpen: true);
        await writer.WriteLineAsync("KommitEye full retained review log".AsMemory(), token);
        await writer.WriteLineAsync("Last 100 finished runs per project plus active runs. Snapshot at download time; cleared details are excluded.".AsMemory(), token);
        long? previous = null;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            var run = rows.GetInt64(0);
            if (previous != run)
            {
                await writer.WriteLineAsync($"\n===== run={run} =====".AsMemory(), token);
                foreach (var (index, label) in new[] { (1, "project"), (2, "repository"), (3, "branch"), (4, "commit"),
                    (5, "model"), (6, "configuration"), (7, "started"), (8, "finished"), (9, "status"), (10, "error") })
                    await writer.WriteLineAsync($"{label}: {(rows.IsDBNull(index) ? "" : rows.GetString(index))}".AsMemory(), token);
                previous = run;
            }
            if (rows.IsDBNull(11)) continue;
            var message = rows.GetString(13) == "journal" ? JournalText.ForDisplay(rows.GetString(15)) : rows.GetString(15);
            await writer.WriteLineAsync($"{rows.GetString(12)} | run={run}{(rows.IsDBNull(14) ? "" : " call_id=" + rows.GetString(14))} | {rows.GetString(13)} | {message}".AsMemory(), token);
        }
        if (previous is null) await writer.WriteLineAsync("No retained runs.".AsMemory(), token);
        await writer.FlushAsync(token);
        transaction.Commit();
    }
}
