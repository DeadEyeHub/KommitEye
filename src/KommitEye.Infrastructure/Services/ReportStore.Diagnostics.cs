using System.Text.Json;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace KommitEye.Services;

public sealed record RunStatistics(ReviewRun Run, long Input, long Output, long Tokens, long Requests,
    long MissingUsage, IReadOnlyList<ToolPerformance> Tools);
public sealed record CallRow(long Number, string CallId, string Tool, string StartedAt, string Status, double DurationMs, string? RetryOf);
public sealed record DiagnosticPage<T>(List<T> Items, int Page, int TotalPages);
public sealed record ResponseRow(long Id, string Time, string Finish, long? DurationMs, long? EstimatedReadMs);
public sealed record LoggedResponse(long Id, string Time, string Body, TokenUsage? Usage, int ToolCount, long? DurationMs, long? FirstDataMs, long? EstimatedReadMs,
    GenerationMetrics? Generation = null);
public sealed record GenerationMetrics(string? Stage, string Effort, long? FirstAnswerMs, long? ReasoningTokens,
    long EffortRetries, string? Reason);
public sealed record CallInspection(ToolCallDetail Call, LoggedResponse? Response);

public sealed partial class ReportStore
{
    // The count and rows use the same filters and snapshot, including during retention cleanup.
    private DiagnosticPage<T> ReadDiagnosticPage<T>(string select, string order, int? page, int size,
        Func<SqliteDataReader, T> read, params (string Name, object? Value)[] parameters)
    {
        using var db = Open();
        using var tx = page.HasValue ? db.BeginTransaction(deferred: true) : null;
        int pages = 1, current = 1;
        if (page.HasValue)
        {
            using var count = Command(db, tx, $"SELECT COUNT(*) FROM ({select})", parameters);
            pages = (int)(((long)count.ExecuteScalar()! + size - 1) / size);
            current = Math.Clamp(page.Value, 1, Math.Max(1, pages));
        }
        using var query = Command(db, tx, $"{select} ORDER BY {order} LIMIT $limit OFFSET $offset",
            [.. parameters, ("$limit", size), ("$offset", (current - 1L) * size)]);
        using var rows = query.ExecuteReader();
        var items = new List<T>();
        while (rows.Read()) items.Add(read(rows));
        return new(items, current, pages);
    }

    public RunStatistics? StatisticsForRun(long id)
    {
        var run = Runs(null, id: id).FirstOrDefault();
        if (run == null) return null;
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        var tools = new List<ToolPerformance>();
        using (var stats = Command(db, tx, """
            SELECT tool,sum(calls),sum(errors),sum(timeouts),sum(retries),sum(duration_ms),sum(output_characters)
            FROM run_tool_stats WHERE run_id=$id GROUP BY tool ORDER BY sum(calls) DESC,tool
            """, ("$id", id)))
        using (var r = stats.ExecuteReader())
            while (r.Read()) tools.Add(new(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetDouble(5), r.GetInt64(6)));
        using var usage = Command(db, tx, """
            SELECT coalesce(sum(input),0),coalesce(sum(output),0),coalesce(sum(total),0),coalesce(sum(requests),0),coalesce(sum(missing),0) FROM run_model_usage WHERE run_id=$id
            """, ("$id", id));
        using var row = usage.ExecuteReader();
        row.Read();
        return new(run, row.GetInt64(0), row.GetInt64(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4), tools);
    }

    public List<CallRow> DiagnosticCalls(long run, long after, string? tool) => DiagnosticCallPage(run, tool, null, after).Items;

    public DiagnosticPage<CallRow> DiagnosticCallPage(long run, string? tool, int? page, long after = 0) =>
        ReadDiagnosticPage<CallRow>("""
            SELECT number,call_id,tool,started_at,status,duration_ms,retry_of FROM tool_calls
            WHERE run_id=$run AND number>$after AND ($tool IS NULL OR tool=$tool)
            """, "number", page, page.HasValue ? 50 : 51,
            r => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetDouble(5), r.IsDBNull(6) ? null : r.GetString(6)),
            ("$run", run), ("$after", after), ("$tool", tool));

    public List<ResponseRow> DiagnosticResponses(long run, long after) => DiagnosticResponsePage(run, null, after).Items;

    public DiagnosticPage<ResponseRow> DiagnosticResponsePage(long run, int? page, long after = 0) =>
        ReadDiagnosticPage<ResponseRow>("""
            SELECT id,time,substr(message,1,1024) FROM run_logs
            WHERE run_id=$run AND id>$after AND kind='model' AND message GLOB 'MODEL response |*'
            """, "id", page, page.HasValue ? 50 : 51, r =>
            {
                var time = r.GetString(1);
                var header = ParseResponseHeader(r.GetString(2), time);
                return new(r.GetInt64(0), time, header.Finish, header.DurationMs, header.EstimatedReadMs);
            }, ("$run", run), ("$after", after));

    public CallInspection? InspectCall(string callId)
    {
        var call = ToolCall(callId);
        if (call == null) return null;
        // Host-initiated evidence reads also have tool IDs, but no requesting model message.
        if (string.IsNullOrEmpty(call.ProviderCallId)) return new(call, null);
        using var db = Open();
        using var q = Command(db, null, """
            SELECT id FROM run_logs WHERE run_id=$run AND kind='model' AND message GLOB 'MODEL response |*'
              AND id < (SELECT min(id) FROM run_logs WHERE run_id=$run AND call_id=$call AND kind='tool')
            ORDER BY id DESC LIMIT 1
            """, ("$run", call.RunId), ("$call", callId));
        var response = q.ExecuteScalar() is long id ? ReadResponse(call.RunId, id, call) : null;
        return new(call, response);
    }

    public LoggedResponse? ReadResponse(long run, long id, ToolCallDetail? expected = null)
    {
        using var db = Open();
        using var q = Command(db, null, """
            SELECT time,message FROM run_logs WHERE id=$id AND run_id=$run AND kind='model' AND message GLOB 'MODEL response |*'
            """, ("$run", run), ("$id", id));
        string time, body;
        using (var row = q.ExecuteReader())
        {
            if (!row.Read()) return null;
            time = row.GetString(0);
            body = row.GetString(1).Replace("\r\n", "\n");
        }
        int calls = 0;
        bool matches = false;
        const string marker = "\ntool_calls:\n";
        int at = body.LastIndexOf(marker, StringComparison.Ordinal);
        if (at >= 0)
        {
            foreach (var line in body[(at + marker.Length)..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("function", out var fn) ||
                        fn.ValueKind != JsonValueKind.Object || !fn.TryGetProperty("name", out var name) ||
                        !root.TryGetProperty("id", out var provider)) break;
                    calls++;
                    if (expected != null && provider.ToString() == expected.ProviderCallId && name.ToString() == expected.Tool) matches = true;
                }
                catch (JsonException) { break; }
            }
        }
        if (expected != null && !matches) return null;
        TokenUsage? usage = null;
        var headerUsage = body.Split('\n', 4).ElementAtOrDefault(2);
        if (headerUsage?.StartsWith("usage: ", StringComparison.Ordinal) == true)
            usage = ParseUsage(headerUsage[7..]);
        else
        {
            // Older versions logged provider usage in the round summary following the response.
            // Stop at the next response; never borrow its usage for an audit or a failed request.
            using var next = Command(db, null, """
                SELECT substr(message,1,12000) FROM run_logs WHERE run_id=$run AND id>$id AND kind='model'
                AND (message GLOB 'Review round *' OR message GLOB 'MODEL response |*') ORDER BY id LIMIT 1
                """, ("$run", run), ("$id", id));
            if (next.ExecuteScalar() is string line && line.StartsWith("Review round ", StringComparison.Ordinal) &&
                line.IndexOf('{') is var start && start >= 0)
                usage = ParseUsage(line[start..]);
        }
        var header = ParseResponseHeader(body, time);
        return new(id, time, body, usage, calls, header.DurationMs, header.FirstDataMs, header.EstimatedReadMs, header.Generation);
    }

    private static (string Finish, long? DurationMs, long? FirstDataMs, long? EstimatedReadMs, GenerationMetrics? Generation) ParseResponseHeader(string body, string? loggedAt = null)
    {
        using var reader = new StringReader(body);
        reader.ReadLine();
        var line = reader.ReadLine();
        string finish = "";
        long? total = null, first = null, estimated = null;
        string? started = null, stage = null, effort = null, reason = null;
        long? answer = null, reasoningTokens = null;
        long retries = 0;
        if (line?.StartsWith("started: ", StringComparison.Ordinal) == true)
            foreach (var field in line.Split("; "))
            {
                if (field.Split(": ", 2) is not [var key, var value]) continue;
                if (key == "finish_reason") finish = value;
                else if (key == "started") started = value;
                else if (key == "stage") stage = value;
                else if (key == "reasoning_effort") effort = value;
                else if (key == "thinking_reason") reason = value;
                else if (long.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms >= 0)
                {
                    if (key == "duration_ms") total = ms;
                    if (key == "first_data_ms") first = ms;
                    if (key == "first_answer_ms") answer = ms;
                    if (key == "reasoning_tokens") reasoningTokens = ms;
                    if (key == "effort_retries") retries = ms;
                }
            }
        // Historical readers recorded their start after receiving HTTP headers and wrote the block on completion.
        if (total == null && DateTimeOffset.TryParseExact(started, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            && DateTimeOffset.TryParseExact(loggedAt, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) && end >= start)
            estimated = (long)(end - start).TotalMilliseconds;
        return (finish, total, first, estimated, effort == null ? null :
            new GenerationMetrics(stage, effort, answer, reasoningTokens, retries, reason));
    }

    private static TokenUsage? ParseUsage(string value)
    {
        try
        {
            using var root = JsonDocument.Parse(value);
            return root.RootElement.ValueKind == JsonValueKind.Object ? TokenUsage.Parse(root.RootElement) : null;
        }
        catch (JsonException) { return null; }
    }
}
