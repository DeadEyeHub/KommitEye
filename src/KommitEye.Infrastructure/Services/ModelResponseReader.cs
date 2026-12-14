using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KommitEye.Models;

namespace KommitEye.Services;

public sealed class ModelRequestTiming(TimeProvider clock)
{
    private readonly long _start = clock.GetTimestamp();
    private readonly DateTimeOffset _startedAt = clock.GetUtcNow();
    internal GenerationAttempt? Generation { get; init; }
    internal TimeProvider Clock => clock;
    internal long? ReasoningTokens { get; set; }
    internal string? ResponseModel { get; set; }
    internal string? StopReason { get; set; }
    private long? _firstDataMs, _durationMs, _firstAnswerMs;
    internal void ReceivedAnswer() => _firstAnswerMs ??= _durationMs ?? ElapsedMs;
    private long ElapsedMs => (long)clock.GetElapsedTime(_start).TotalMilliseconds;
    internal void ReceivedData() => _firstDataMs ??= ElapsedMs;
    internal void Finished() => _durationMs ??= ElapsedMs;

    internal string Header(string? finish)
    {
        Finished();
        var reason = StopReason ?? (finish == "length" ? "token_limit" : Generation?.Reason);
        return FormattableString.Invariant($"started: {_startedAt:O}; duration_ms: {_durationMs}; first_data_ms: {_firstDataMs}; finish_reason: {finish ?? "unavailable"}; stage: {Generation?.Stage}; reasoning_effort: {Generation?.Effort ?? "auto"}; first_answer_ms: {_firstAnswerMs}; reasoning_tokens: {ReasoningTokens}; effort_retries: {Generation?.Reductions ?? 0}; thinking_reason: {reason}");
    }
}

public static class ModelResponseReader
{
    private sealed class UsageCapture(Action<TokenUsage?>? notify) : IDisposable
    {
        public TokenUsage? Latest { get; private set; }
        public void Read(JsonElement root) { if (TokenUsage.Parse(root) is { } usage) Latest = usage; }
        public void Dispose() { try { notify?.Invoke(Latest); } catch { } }
    }
    public const int ReasoningLimit = 2_000_000;
    public const int ContentLimit = 1_000_000;
    public const int ToolLimit = 256_000;
    public const int TransportLimit = 128_000_000;

    private sealed class ResponseBudget(ModelParameters parameters)
    {
        private long _reasoning, _content, _tools;
        public void Add(string field, int length)
        {
            ref long used = ref _tools;
            var limit = parameters.ToolArgumentLimit;
            var category = "tool_calls";
            if (field is "reasoning" or "reasoning_content")
            { used = ref _reasoning; limit = parameters.ReasoningLimit; category = "reasoning + reasoning_content"; }
            else if (field == "content")
            { used = ref _content; limit = parameters.ContentLimit; category = "content"; }
            used += length;
            if (used > limit)
                throw new InvalidDataException($"Model response {category} budget exceeded: {used} characters received, limit {limit}; review incomplete.");
        }
    }

    public static async Task<JsonDocument> ReadAsync(HttpContent content, Action<string>? log, CancellationToken token, Action<TokenUsage?>? usage = null, ModelParameters? parameters = null, Action? responseActivity = null, string? model = null, ModelRequestTiming? timing = null)
    {
        parameters = parameters?.Clone() ?? new();
        parameters.Validate();
        using var capturedUsage = new UsageCapture(usage);
        timing ??= new ModelRequestTiming(TimeProvider.System);
        var streaming = content.Headers.ContentType?.MediaType == "text/event-stream";
        var seconds = parameters.Generation?.ThinkingSeconds ?? 0;
        var characters = parameters.Generation?.ThinkingCharacters ?? 0;
        using var timeout = seconds > 0 && streaming
            ? new CancellationTokenSource(Timeout.InfiniteTimeSpan, timing.Clock) : null;
        using var linked = timeout == null ? null : CancellationTokenSource.CreateLinkedTokenSource(token, timeout.Token);
        var readToken = linked?.Token ?? token;
        var thinking = false;
        var answered = false;
        long thinkingLength = 0;

        void Observe(JsonElement delta)
        {
            if (answered) return;
            readToken.ThrowIfCancellationRequested();
            if (characters > 0 || (timeout != null && !thinking))
            {
                if (delta.TryGetProperty("reasoning", out var reasoningPart) && reasoningPart.ValueKind == JsonValueKind.String)
                    thinkingLength += reasoningPart.GetString()!.Length;
                if (delta.TryGetProperty("reasoning_content", out var alternate) && alternate.ValueKind == JsonValueKind.String)
                    thinkingLength += alternate.GetString()!.Length;
            }
            if (characters > 0 && thinkingLength > characters)
                throw new ThinkingLimitException("thinking_characters",
                    $"Reasoning before the first answer exceeded {characters} characters.");
            if ((delta.TryGetProperty("content", out var part) && part.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(part.GetString())) ||
                (delta.TryGetProperty("tool_calls", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0))
            {
                answered = true;
                timeout?.CancelAfter(Timeout.InfiniteTimeSpan);
                timing.ReceivedAnswer();
            }
            else if (!thinking && thinkingLength > 0)
            {
                thinking = true;
                timeout?.CancelAfter(TimeSpan.FromSeconds(seconds));
            }
        }

        void ReadUsage(JsonElement root)
        {
            capturedUsage.Read(root);
            if (root.TryGetProperty("usage", out var usageValue) && usageValue.ValueKind == JsonValueKind.Object &&
                usageValue.TryGetProperty("completion_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object &&
                details.TryGetProperty("reasoning_tokens", out var count) && count.ValueKind == JsonValueKind.Number &&
                count.TryGetInt64(out var tokens) && tokens >= 0)
                timing.ReasoningTokens = tokens;
        }
        var body = new StringBuilder();
        var line = new StringBuilder();
        var data = new StringBuilder();
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        var reasoningContent = new StringBuilder();
        var calls = new SortedDictionary<int, JsonObject>();
        var presentFields = new HashSet<string>();
        string? responseId = null;
        var localId = Guid.NewGuid().ToString("N");
        string? pendingEvent = null, failure = null, unreadTransport = null;
        var completed = false;
        var jsonDecoded = false;
        JsonNode? responseUsage = null;
        string? finish = null;
        var done = false;
        var total = 0;
        var budget = new ResponseBudget(parameters);
        void Event()
        {
            if (data.Length == 0) return;
            var value = data.ToString().TrimEnd('\n');
            data.Clear();
            pendingEvent = value;
            if (done) throw new InvalidDataException("Data after SSE completion.");
            if (value == "[DONE]") { done = true; pendingEvent = null; return; }
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                responseId = id.GetString();
            if (document.RootElement.TryGetProperty("model", out var modelValue) && modelValue.ValueKind == JsonValueKind.String)
                model = modelValue.GetString();
            if (document.RootElement.TryGetProperty("usage", out var usageValue) && usageValue.ValueKind == JsonValueKind.Object)
                responseUsage = JsonNode.Parse(usageValue.GetRawText());
            ReadUsage(document.RootElement);
            if (document.RootElement.TryGetProperty("error", out _)) throw new InvalidDataException("Model stream returned an error; inspect Log.");
            foreach (var choice in document.RootElement.GetProperty("choices").EnumerateArray())
            {
                if (choice.GetProperty("index").GetInt32() != 0) throw new InvalidDataException("Unexpected model choice index.");
                if (finish is not null)
                {
                    // Some compatible servers repeat an empty choice in their usage trailer.
                    // Never append generated data or change the already accepted finish reason.
                    if (choice.TryGetProperty("finish_reason", out var trailingReason) &&
                        trailingReason.ValueKind != JsonValueKind.Null &&
                        (trailingReason.ValueKind != JsonValueKind.String || trailingReason.GetString() != finish))
                        throw new InvalidDataException("Conflicting model finish_reason in trailing packet.");
                    if (choice.TryGetProperty("delta", out var trailingDelta) && !IsEmptyTrailerDelta(trailingDelta))
                        throw new InvalidDataException("Model data after finish_reason.");
                    if (choice.TryGetProperty("message", out _))
                        throw new InvalidDataException("Model message after finish_reason.");
                    continue;
                }
                var delta = choice.GetProperty("delta");
                Observe(delta);
                // SSE comments, empty keepalives and usage trailers do not indicate model progress.
                if (new[] { "content", "reasoning", "reasoning_content" }.Any(field =>
                        delta.TryGetProperty(field, out var part) && part.ValueKind == JsonValueKind.String && part.GetString()!.Length > 0) ||
                    (delta.TryGetProperty("tool_calls", out var activeCalls) && activeCalls.ValueKind == JsonValueKind.Array && activeCalls.GetArrayLength() > 0))
                    responseActivity?.Invoke();
                foreach (var field in new[] { "content", "reasoning", "reasoning_content" })
                {
                    if (delta.TryGetProperty(field, out _)) presentFields.Add(field);
                    if (delta.TryGetProperty(field, out var part) && part.ValueKind != JsonValueKind.Null)
                    {
                        var fragment = part.GetString()!;
                        if (field == "content") text.Append(fragment);
                        else if (field == "reasoning") reasoning.Append(fragment);
                        else reasoningContent.Append(fragment);
                        budget.Add(field, fragment.Length);
                    }
                }
                if (delta.TryGetProperty("tool_calls", out var toolCalls))
                    foreach (var call in toolCalls.EnumerateArray())
                    {
                        var index = call.GetProperty("index").GetInt32();
                        if (index < 0 || index >= parameters.MaxToolCalls) throw new InvalidDataException("Invalid tool-call index.");
                        if (!calls.TryGetValue(index, out var target))
                            calls[index] = target = new JsonObject { ["id"] = "", ["type"] = "", ["function"] = new JsonObject { ["name"] = "", ["arguments"] = "" } };
                        foreach (var field in new[] { "id", "type" })
                            if (call.TryGetProperty(field, out var part))
                            {
                                var fragment = part.GetString()!;
                                target[field] = target[field]!.GetValue<string>() + fragment;
                                budget.Add("tool_calls", fragment.Length);
                            }
                        if (call.TryGetProperty("function", out var function))
                            foreach (var field in new[] { "name", "arguments" })
                                if (function.TryGetProperty(field, out var part))
                                {
                                    var fragment = part.GetString()!;
                                    target["function"]![field] = target["function"]![field]!.GetValue<string>() + fragment;
                                    budget.Add("tool_calls", fragment.Length);
                                }
                    }
                if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind != JsonValueKind.Null) finish = reason.GetString();
            }
            pendingEvent = null;
        }
        try
        {
            using var stream = await content.ReadAsStreamAsync(token);
            using var reader = new StreamReader(stream);
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), readToken)) > 0)
            {
                timing.ReceivedData();
                // Successful responses are logged once after assembly. Partial text and
                // malformed trailing data are emitted by finally on any failure.
                if (!streaming) body.Append(buffer, 0, count);
                total += count;
                if (total > parameters.TransportLimit)
                {
                    if (streaming) unreadTransport = new string(buffer, 0, count);
                    throw new InvalidDataException($"Model HTTP response budget exceeded: {total} characters received, limit {parameters.TransportLimit}; review incomplete.");
                }
                if (!streaming) continue;
                for (var i = 0; i < count; i++)
                {
                    var c = buffer[i];
                    if (c != '\n') { line.Append(c); continue; }
                    var current = line.ToString().TrimEnd('\r');
                    line.Clear();
                    if (current.Length == 0)
                    {
                        try { Event(); }
                        catch { unreadTransport = new string(buffer, i + 1, count - i - 1); throw; }
                    }
                    else if (current.StartsWith("data:", StringComparison.Ordinal))
                    {
                        var start = current.Length > 5 && current[5] == ' ' ? 6 : 5;
                        data.Append(current.AsSpan(start)).Append('\n');
                    }
                }
            }
            timing.Finished();
            readToken.ThrowIfCancellationRequested();
            if (!streaming)
            {
                var document = JsonDocument.Parse(body.ToString());
                ReadUsage(document.RootElement);
                try
                {
                    if (document.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) responseId = id.GetString();
                    if (document.RootElement.TryGetProperty("model", out var modelValue) && modelValue.ValueKind == JsonValueKind.String) model = modelValue.GetString();
                    var first = document.RootElement.GetProperty("choices")[0];
                    var returned = first.GetProperty("message");
                    foreach (var (field, target) in new[] { ("reasoning", reasoning), ("reasoning_content", reasoningContent), ("content", text) })
                        if (returned.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String) target.Append(value.GetString());
                    if (returned.TryGetProperty("tool_calls", out var returnedCalls) && returnedCalls.ValueKind == JsonValueKind.Array)
                        foreach (var call in returnedCalls.EnumerateArray()) calls.Add(calls.Count, JsonNode.Parse(call.GetRawText())!.AsObject());
                    if (first.TryGetProperty("finish_reason", out var finishValue) && finishValue.ValueKind == JsonValueKind.String) finish = finishValue.GetString();
                    jsonDecoded = true;
                    Observe(returned);
                    foreach (var choice in document.RootElement.GetProperty("choices").EnumerateArray())
                    {
                        var returnedMessage = choice.GetProperty("message");
                        foreach (var field in new[] { "content", "reasoning", "reasoning_content" })
                            if (returnedMessage.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null)
                                budget.Add(field, value.GetString()!.Length);
                        if (returnedMessage.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind != JsonValueKind.Null)
                            foreach (var call in toolCalls.EnumerateArray())
                            {
                                foreach (var field in new[] { "id", "type" })
                                    if (call.TryGetProperty(field, out var value)) budget.Add("tool_calls", value.GetString()!.Length);
                                if (call.TryGetProperty("function", out var function))
                                    foreach (var field in new[] { "name", "arguments" })
                                        if (function.TryGetProperty(field, out var value)) budget.Add("tool_calls", value.GetString()!.Length);
                            }
                    }
                }
                catch { document.Dispose(); throw; }
                completed = true;
                return document;
            }
            // SSE dispatches the final event at EOF even when the producer omits the last blank line.
            if (line.Length > 0)
            {
                var current = line.ToString().TrimEnd('\r');
                line.Clear();
                if (current.StartsWith("data:", StringComparison.Ordinal))
                {
                    var start = current.Length > 5 && current[5] == ' ' ? 6 : 5;
                    data.Append(current.AsSpan(start)).Append('\n');
                }
            }
            if (data.Length > 0) Event();
            if (!done || finish is null || line.Length != 0 || data.Length != 0)
                throw new InvalidDataException("Incomplete SSE response; review not saved.");
            if (!calls.Keys.SequenceEqual(Enumerable.Range(0, calls.Count))) throw new InvalidDataException("Missing tool-call index.");
            var message = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = text.ToString(),
                ["tool_calls"] = new JsonArray(calls.Values.Select(x => (JsonNode)x).ToArray())
            };
            if (!presentFields.Contains("content")) message.Remove("content");
            if (presentFields.Contains("reasoning")) message["reasoning"] = reasoning.ToString();
            if (presentFields.Contains("reasoning_content")) message["reasoning_content"] = reasoningContent.ToString();
            var assembled = JsonDocument.Parse(new JsonObject
            {
                ["id"] = responseId,
                ["usage"] = responseUsage,
                ["choices"] = new JsonArray(new JsonObject
                {
                    ["finish_reason"] = finish,
                    ["message"] = message
                })
            }.ToJsonString());
            completed = true;
            return assembled;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout?.IsCancellationRequested == true)
        {
            timing.StopReason = "thinking_seconds";
            failure = $"Reasoning before the first answer exceeded {seconds} seconds.";
            throw new ThinkingLimitException(timing.StopReason, failure);
        }
        catch (Exception error)
        {
            if (error is ThinkingLimitException limit) timing.StopReason = limit.Reason;
            failure = error.GetType().Name + ": " + error.Message;
            throw;
        }
        finally
        {
            timing.ResponseModel = model;
            if (log is not null)
            {
                var status = completed && finish is not ("length" or "content_filter") ? "completed" : "incomplete";
                var block = new StringBuilder($"MODEL response | response_id={localId} | request_id={responseId ?? "unavailable"} | model={model ?? "unavailable"} | status={status}\n");
                block.AppendLine(timing.Header(finish));
                var measured = capturedUsage.Latest;
                block.AppendLine("usage: " + JsonSerializer.Serialize(new { usage = measured == null ? null : new {
                    prompt_tokens = measured.HasInput ? (long?)measured.Input : null,
                    completion_tokens = measured.HasOutput ? (long?)measured.Output : null, total_tokens = measured.Total
                } }));
                if (failure is not null) block.AppendLine("error: " + failure);
                foreach (var (field, value) in new[] { ("reasoning", reasoning), ("reasoning_content", reasoningContent), ("content", text) })
                    if (value.Length > 0) block.AppendLine().AppendLine(field + ":").Append(value).AppendLine();
                if (calls.Count > 0)
                {
                    block.AppendLine().AppendLine("tool_calls:");
                    foreach (var call in calls.Values) block.AppendLine(call.ToJsonString());
                }
                if (!completed)
                {
                    var unparsed = streaming ? (pendingEvent ?? "") + data + line + unreadTransport : jsonDecoded ? "" : body.ToString();
                    if (unparsed.Length > 0) block.AppendLine().AppendLine("Unparsed response data (incomplete or invalid):").Append(unparsed);
                }
                log(block.ToString());
            }
        }
    }

    public static string DescribeResponse(JsonElement root)
    {
        var choice = root.GetProperty("choices")[0];
        var message = choice.GetProperty("message");
        var fields = new[] { "content", "reasoning", "reasoning_content" }.ToDictionary(
            field => field, field => new
            {
                present = message.TryGetProperty(field, out _),
                length = message.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()!.Length : 0
            });
        return JsonSerializer.Serialize(new
        {
            finish_reason = choice.GetProperty("finish_reason"),
            request_id = root.TryGetProperty("id", out var id) ? id : (JsonElement?)null,
            usage = root.TryGetProperty("usage", out var usage) ? usage : (JsonElement?)null,
            fields,
            tool_calls = message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array ? calls.GetArrayLength() : 0
        });
    }

    private static bool IsEmptyTrailerDelta(JsonElement delta)
    {
        if (delta.ValueKind == JsonValueKind.Null) return true;
        if (delta.ValueKind != JsonValueKind.Object) return false;
        foreach (var field in delta.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.Null) continue;
            if (field.Name == "role" && field.Value.ValueKind == JsonValueKind.String &&
                field.Value.GetString() == "assistant") continue;
            if (field.Name is "content" or "reasoning" or "reasoning_content" &&
                field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() == "") continue;
            if (field.Name == "tool_calls" && field.Value.ValueKind == JsonValueKind.Array &&
                field.Value.GetArrayLength() == 0) continue;
            return false;
        }
        return true;
    }

}
