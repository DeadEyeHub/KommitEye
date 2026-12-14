using System.Text;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

static class ModelResponseLogChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    static string Event(object delta, string? finish = null) => "data: " + JsonSerializer.Serialize(new {
        id = "provider-request", model = "fixture-model", choices = new[] { new { index = 0, delta, finish_reason = finish } }
    }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n\n";
    static HttpContent Content(string value, bool sse = true, int chunk = 7, int failAfter = int.MaxValue)
    {
        var content = new StreamContent(new FragmentStream(Encoding.UTF8.GetBytes(value), chunk, failAfter));
        content.Headers.ContentType = new(sse ? "text/event-stream" : "application/json");
        return content;
    }
    public static async Task Run(string root)
    {
        var logs = new List<string>();
        var stream = Event(new { reasoning = "Hello" }) + Event(new { reasoning = " мир\n" }) +
            Event(new { content = "NO_" }) + Event(new { content = "BUGS" }, "stop") +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":9,\"total_tokens\":21,\"completion_tokens_details\":{\"reasoning_tokens\":5}}}\n\n" +
            "data: [DONE]\n\n";
        using (var content = Content(stream, chunk: 1))
        using (var result = await ModelResponseReader.ReadAsync(content, logs.Add, default))
        {
            Check(result.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() == "NO_BUGS", "response assembly remains unchanged");
            Check(logs.Count == 1 && logs[0].Contains("Hello мир\n") && logs[0].Contains("NO_BUGS") &&
                logs[0].Contains("request_id=provider-request") && logs[0].Contains("model=fixture-model") && logs[0].Contains("status=completed") &&
                !logs[0].Contains("HTTP response data") && !logs[0].Contains("MODEL reasoning:"), "fragmented UTF-8 SSE produces one readable response block without raw duplicates");
        }
        var completeBlock = logs.Single();
        logs.Clear();
        var json = JsonSerializer.Serialize(new { id = "json-request", choices = new[] { new {
            finish_reason = "stop", message = new { role = "assistant", reasoning = "JSON reasoning", content = "NO_BUGS" }
        } } });
        using (var content = Content(json, sse: false))
        using (await ModelResponseReader.ReadAsync(content, logs.Add, default, model: "configured-model")) { }
        Check(logs.Count == 1 && logs[0].Contains("model=configured-model") && logs[0].Contains("JSON reasoning") &&
            !logs[0].Contains("\"choices\""), "non-streaming response uses the same block format without JSON duplication");
        logs.Clear();
        var partial = Event(new { reasoning = "received before disconnect" });
        using (var content = Content(partial, failAfter: Encoding.UTF8.GetByteCount(partial)))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, default); throw new Exception("Disconnect ignored"); }
            catch (IOException) { }
        }
        Check(logs.Count == 1 && logs[0].Contains("received before disconnect") && logs[0].Contains("status=incomplete") &&
            logs[0].Contains("IOException"), "transport failure preserves accumulated text once with an incomplete marker");
        logs.Clear();
        using (var cancel = new CancellationTokenSource())
        using (var content = Content(partial + stream))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, cancel.Token, responseActivity: cancel.Cancel); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { }
        }
        Check(logs.Count == 1 && logs[0].Contains("received before disconnect") && logs[0].Contains("status=incomplete"), "cancellation flushes partial model text");
        logs.Clear();
        using (var content = Content(partial + "data: {broken-json}\n\n"))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, default); throw new Exception("Malformed event accepted"); }
            catch (JsonException) { }
        }
        Check(logs.Count == 1 && logs[0].Contains("received before disconnect") && logs[0].Contains("{broken-json}") &&
            logs[0].Contains("Unparsed response data"), "malformed SSE retains decoded prefix and offending event for diagnosis");
        logs.Clear();
        using (var content = Content(partial))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, default); throw new Exception("Incomplete SSE accepted"); }
            catch (InvalidDataException) { }
        }
        Check(logs.Single().Contains("status=incomplete") && logs[0].Contains("received before disconnect"), "missing completion marker retains the partial response");
        logs.Clear();
        using (var content = Content("{unfinished JSON", sse: false))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, default); throw new Exception("Invalid JSON accepted"); }
            catch (JsonException) { }
        }
        Check(logs.Single().Contains("{unfinished JSON"), "non-streaming parse failure retains its raw body only as an error diagnostic");
        logs.Clear();
        var toolStream = Event(new { tool_calls = new[] { new { index = 0, id = "call-1", type = "function", function = new { name = "git_file", arguments = "{\"path\":" } } } }) +
            Event(new { tool_calls = new[] { new { index = 0, function = new { arguments = "\"file.cs\"}" } } } }, "tool_calls") + "data: [DONE]\n\n";
        using (var content = Content(toolStream))
        using (await ModelResponseReader.ReadAsync(content, logs.Add, default)) { }
        Check(logs.Count == 1 && logs[0].Contains("tool_calls:") && logs[0].Contains("git_file") && logs[0].Contains("file.cs"), "tool-call deltas are assembled into the same response block");
        logs.Clear();
        using (var content = Content(Event(new { content = "truncated answer" }, "length") + "data: [DONE]\n\n"))
        using (await ModelResponseReader.ReadAsync(content, logs.Add, default)) { }
        Check(logs.Single().Contains("status=incomplete") && logs[0].Contains("finish_reason: length"), "token-limited response is marked incomplete");
        logs.Clear();
        using (var content = Content(Event(new { content = new string('z', 1200) })))
        {
            try { using var result = await ModelResponseReader.ReadAsync(content, logs.Add, default, parameters: new ModelParameters { ContentLimit = 1000 }); throw new Exception("Response budget ignored"); }
            catch (InvalidDataException) { }
        }
        Check(logs.Count == 1 && logs[0].Contains(new string('z', 1200)) && logs[0].Contains("budget exceeded") && logs[0].Contains("status=incomplete"),
            "response size limit still rejects the response and preserves received text");

        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "model.log");
        var persistent = new PersistentLog(path);
        var longLine = new string('x', 2047) + "😀" + new string('y', 3000);
        persistent.Append(completeBlock + longLine);
        var stored = File.ReadAllText(path);
        Check(stored.Contains(longLine) && !stored.Contains("[continued]") &&
            System.Text.RegularExpressions.Regex.Matches(stored, @"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \| ").Count == 1,
            "legacy file log preserves response blocks with one timestamp and no mid-word chunk separators");
        persistent.Append("Ordinary event\nSecond line");
        Check(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path), @"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \| ").Count == 3,
            "ordinary journal entries retain their timestamps");
        var store = new ReportStore(Path.Combine(root, "db"));
        var run = store.StartRun("project", root, "main", "sha", store.RegisterModel(new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" }));
        store.AppendRunLog(run, "model", completeBlock);
        var summary = store.DiagnosticResponses(run, 0).Single();
        var timed = store.ReadResponse(run, summary.Id)!;
        Check(timed.Generation is { ReasoningTokens: 5, FirstAnswerMs: >= 0, Effort: "auto" }, "response log retains reasoning usage and time to answer");
        Check(summary.Finish == "stop" && timed.FirstDataMs is >= 0 && timed.DurationMs >= timed.FirstDataMs &&
            summary.DurationMs == timed.DurationMs && store.HumanJournal("project", null)!.Single().DurationMs == timed.DurationMs,
            "response timing survives storage, diagnostics and the human journal");
        using var output = new MemoryStream(); await store.WriteRetainedLogAsync(output);
        Check(store.RunLogs(run).Count == 1 && Encoding.UTF8.GetString(output.ToArray()).Contains(completeBlock), "SQLite and full-log export preserve one complete response record");
    }

    sealed class FragmentStream(byte[] bytes, int chunk, int failAfter) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (Position >= failAfter) throw new IOException("Fixture disconnected");
            return base.ReadAsync(buffer[..Math.Min(chunk, buffer.Length)], token);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
    }
}
