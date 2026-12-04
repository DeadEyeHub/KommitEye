using System.Text.Json;

namespace KommitEye.Services;

public sealed record RunStatistics(ReviewRun Run, long Input, long Output, long Tokens, long Requests,
    long MissingUsage, IReadOnlyList<ToolPerformance> Tools);
public sealed record CallRow(long Number, string CallId, string Tool, string StartedAt, string Status, double DurationMs, string? RetryOf);
public sealed record ResponseRow(long Id, string Time, string Finish, long? DurationMs);
public sealed record LoggedResponse(long Id, string Time, string Body, TokenUsage? Usage, int ToolCount, long? DurationMs, long? FirstDataMs);
public sealed record CallInspection(ToolCallDetail Call, LoggedResponse? Response);

public sealed partial class ReportStore
{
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

    public List<CallRow> DiagnosticCalls(long run, long after, string? tool)
    {
        using var db = Open();
        using var q = Command(db, null, """
            SELECT number,call_id,tool,started_at,status,duration_ms,retry_of FROM tool_calls
            WHERE run_id=$run AND number>$after AND ($tool IS NULL OR tool=$tool) ORDER BY number LIMIT 51
            """, ("$run", run), ("$after", after), ("$tool", tool));
        using var r = q.ExecuteReader();
        var list = new List<CallRow>();
        while (r.Read()) list.Add(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetDouble(5), r.IsDBNull(6) ? null : r.GetString(6)));
        return list;
    }

    public List<ResponseRow> DiagnosticResponses(long run, long after)
    {
        using var db = Open();
        using var q = Command(db, null, """
            SELECT id,time,substr(message,1,1024) FROM run_logs
            WHERE run_id=$run AND id>$after AND kind='model' AND message GLOB 'MODEL response |*'
            ORDER BY id LIMIT 51
            """, ("$run", run), ("$after", after));
        using var r = q.ExecuteReader();
        var list = new List<ResponseRow>();
        while (r.Read())
        {
            var header = ParseResponseHeader(r.GetString(2));
            list.Add(new(r.GetInt64(0), r.GetString(1), header.Finish, header.DurationMs));
        }
        return list;
    }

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
        var header = ParseResponseHeader(body);
        return new(id, time, body, usage, calls, header.DurationMs, header.FirstDataMs);
    }

    private static (string Finish, long? DurationMs, long? FirstDataMs) ParseResponseHeader(string body)
    {
        using var reader = new StringReader(body);
        reader.ReadLine();
        var line = reader.ReadLine();
        string finish = "";
        long? total = null, first = null;
        if (line?.StartsWith("started: ", StringComparison.Ordinal) == true)
            foreach (var field in line.Split("; "))
            {
                if (field.Split(": ", 2) is not [var key, var value]) continue;
                if (key == "finish_reason") finish = value;
                else if (long.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms >= 0)
                {
                    if (key == "duration_ms") total = ms;
                    if (key == "first_data_ms") first = ms;
                }
            }
        return (finish, total, first);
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
