using Microsoft.Data.Sqlite;

namespace KommitEye.Services;

public sealed partial class ReportStore
{
    public IReadOnlyList<ModelPerformance> Performance(string? project = null, string? from = null, string? to = null,
        bool paired = false, string? modelA = null, string? modelB = null)
    {
        if (paired && (string.IsNullOrEmpty(modelA) || string.IsNullOrEmpty(modelB) || modelA == modelB))
            throw new ArgumentException("Select two different model configurations for same-commit comparison / Выберите две разные конфигурации для сравнения на одинаковых коммитах.");
        static string? DateBound(string? value) => string.IsNullOrWhiteSpace(value) ? null
            : DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime().ToString("O");
        from = DateBound(from); to = DateBound(to);
        // Paired mode uses the latest attempt per configuration on each identical repository/branch/SHA.
        const string source = """
            WITH eligible AS (
                SELECT r.*,ROW_NUMBER() OVER(PARTITION BY project_id,repository,branch,sha,model_key ORDER BY id DESC) AS latest
                FROM review_runs r WHERE legacy=0 AND status<>'running'
                AND ($project IS NULL OR project_id=$project)
                AND ($from IS NULL OR started_at >= $from) AND ($to IS NULL OR started_at < $to)
                AND (($a IS NULL AND $b IS NULL) OR model_key=$a OR model_key=$b)
            ), selected AS (
                SELECT * FROM eligible e WHERE $paired=0 OR (latest=1 AND EXISTS(
                    SELECT 1 FROM eligible other WHERE other.project_id=e.project_id AND other.repository=e.repository
                    AND other.branch=e.branch AND other.sha=e.sha AND other.model_key<>e.model_key AND other.latest=1))
            )
            """;
        using var db = Open(); using var tx = db.BeginTransaction(deferred: true);
        SqliteCommand Query(string sql) => Command(db, tx, source + sql, ("$project", project), ("$from", from),
            ("$to", to), ("$paired", paired), ("$a", modelA), ("$b", modelB));
        var result = new List<ModelPerformance>();
        using var models = Command(db, tx, "SELECT key,model,provider,parameters FROM review_models ORDER BY model,key");
        var configurations = new List<(string Key, string Model, string Provider, string Parameters)>();
        using (var rows = models.ExecuteReader()) while (rows.Read()) configurations.Add((rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3)));
        foreach (var model in configurations)
        {
            using var runs = Query("SELECT status,duration_ms,findings FROM selected WHERE model_key=$model");
            runs.Parameters.AddWithValue("$model", model.Key);
            var durations = new List<double>(); int count = 0, completed = 0, failed = 0, canceled = 0, skipped = 0, findings = 0;
            using (var rows = runs.ExecuteReader()) while (rows.Read())
            {
                count++; var status = rows.GetString(0);
                if (status == "completed") { completed++; durations.Add(rows.GetDouble(1)); }
                else if (status is "canceled" or "paused") canceled++;
                else if (status == "skipped") skipped++; else failed++;
                findings += rows.GetInt32(2);
            }
            if (count == 0) continue;
            durations.Sort();
            double Percentile(double p) => durations.Count == 0 ? 0 : durations[(int)Math.Ceiling(p * durations.Count) - 1];
            var median = durations.Count == 0 ? 0 : durations.Count % 2 == 0
                ? (durations[durations.Count / 2 - 1] + durations[durations.Count / 2]) / 2 : durations[durations.Count / 2];
            using var usage = Query("""
                SELECT COALESCE(SUM(input),0),COALESCE(SUM(output),0),COALESCE(SUM(total),0),
                    COALESCE(SUM(requests),0),COALESCE(SUM(missing),0)
                FROM run_model_usage u JOIN selected r ON r.id=u.run_id WHERE u.model_key=$model
                """);
            usage.Parameters.AddWithValue("$model", model.Key);
            long input, output, total, requests, missing;
            using (var row = usage.ExecuteReader()) { row.Read(); input = row.GetInt64(0); output = row.GetInt64(1); total = row.GetInt64(2); requests = row.GetInt64(3); missing = row.GetInt64(4); }
            using var tools = Query("""
                SELECT tool,SUM(calls),SUM(errors),SUM(timeouts),SUM(retries),SUM(t.duration_ms),SUM(output_characters)
                FROM run_tool_stats t JOIN selected r ON r.id=t.run_id WHERE t.model_key=$model GROUP BY tool ORDER BY tool
                """);
            tools.Parameters.AddWithValue("$model", model.Key);
            var toolStats = new List<ToolPerformance>();
            using (var rows = tools.ExecuteReader()) while (rows.Read()) toolStats.Add(new(rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4), rows.GetDouble(5), rows.GetInt64(6)));
            result.Add(new(model.Model, model.Provider, model.Key, model.Parameters, count, completed, failed, canceled, skipped,
                median, Percentile(.95), input, output, total, requests, missing, findings, toolStats));
        }
        tx.Commit(); return result;
    }
}
