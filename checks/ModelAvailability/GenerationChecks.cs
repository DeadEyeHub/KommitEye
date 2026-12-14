using System.Net;
using System.Text;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

static class GenerationChecks
{
    private const string Conflict = """{"error":{"message":"conflict thinking settings: enable_thinking=False reasoning_effort='xhigh'","code":400}}""";
    private const string Diff = """{"choices":[{"finish_reason":"tool_calls","message":{"reasoning":"private history","tool_calls":[{"id":"diff","type":"function","function":{"name":"git_diff","arguments":"{}"}}]}}]}""";
    private const string Verdict = """{"choices":[{"finish_reason":"stop","message":{"content":"NO_BUGS"}}]}""";
    private const string Limited = """{"choices":[{"finish_reason":"length","message":{"reasoning":"discarded"}}]}""";
    private const string Thinking = "data: {\"choices\":[{\"index\":0,\"delta\":{\"reasoning\":\"12345678901234567890\"}}]}\n\n";

    private sealed class Handler(Func<JsonElement, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return respond(json.RootElement, ++Count);
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private static HttpResponseMessage Json(string content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private static void Effort(JsonElement root, string value)
    {
        var template = root.GetProperty("chat_template_kwargs");
        Check(!template.TryGetProperty("enable_thinking", out _) &&
            template.GetProperty("reasoning_effort").GetString() == value, "Incorrect or conflicting reasoning controls");
    }

    public static async Task RunAsync(string repo, string sha, ConfigurationStore config)
    {
        var profile = new ModelProfile { Name = "alias", Model = "local_model", Endpoint = "https://fixture.invalid/v1" };
        profile.Parameters.DisableThinking = true;
        var legacy = new Handler((body, index) =>
        {
            if (index == 1)
            {
                Check(!body.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean(), "Legacy flag");
                return Json(Conflict, HttpStatusCode.BadRequest);
            }
            Effort(body, "off");
            return Json(Verdict);
        });
        using (var http = new HttpClient(legacy))
        {
            var client = new ModelClient(http);
            await client.TestConnectionAsync(profile, default);
            Check(legacy.Count == 2, "One compatibility retry for legacy alias");
            await client.TestConnectionAsync(profile.Clone(), default);
            Check(legacy.Count == 3, "Reuse confirmed effort support for the same alias");
        }
        profile.Parameters.DisableThinking = false;
        profile.Parameters.Generation = new GenerationOptions
        {
            Effort = "high", Review = "xhigh", Connection = "off", PreserveThinking = false,
            TopK = 20, MinP = 0, FrequencyPenalty = -0.5, PresencePenalty = 1.5, RepetitionPenalty = 1,
            ThinkingCharacters = 18, ThinkingSeconds = 2
        };
        var models = new ModelsConfiguration { ActiveProfile = profile.Name };
        models.Profiles.Add(profile);
        config.SaveModels(models);
        Check(config.LoadModels().Profiles.Single().Parameters.Generation == profile.Parameters.Generation, "Generation settings round trip");
        var copy = profile.Clone();
        copy.Parameters.Generation!.Effort = "medium";
        try { copy.Parameters.Validate(); throw new Exception("Invalid effort accepted"); }
        catch (System.ComponentModel.DataAnnotations.ValidationException) { }
        Check(profile.Parameters.Generation.Effort == "high", "Independent profile clone");
        var conflict = new Handler((body, _) =>
        {
            Effort(body, "off");
            return Json(Conflict, HttpStatusCode.BadRequest);
        });
        using (var http = new HttpClient(conflict))
        {
            try { await new ModelClient(http).TestConnectionAsync(profile, default); throw new Exception("Conflict ignored"); }
            catch (ReviewApiException error) when (error.Kind == ReviewApiErrorKind.Configuration &&
                error.Message.Contains("reasoning_effort") && conflict.Count == 1) { }
        }
        Console.WriteLine("PASS: profile persistence, alias conflict recovery and explicit off without a retry loop.");

        foreach (var mode in new[] { "characters", "seconds", "length" })
        {
            var clock = new ReviewClock();
            var log = new List<string>();
            var handler = new Handler((body, index) =>
            {
                Effort(body, index == 3 ? (mode == "length" ? "off" : "low") : "xhigh");
                Check(body.GetProperty("top_k").GetInt32() == 20 && body.GetProperty("min_p").GetDouble() == 0 &&
                    body.GetProperty("presence_penalty").GetDouble() == 1.5 && body.GetProperty("frequency_penalty").GetDouble() == -0.5 &&
                    body.GetProperty("repetition_penalty").GetDouble() == 1 &&
                    !body.GetProperty("chat_template_kwargs").GetProperty("preserve_thinking").GetBoolean(), "Sampling and history flags");
                if (index == 1) return Json(Diff);
                var messages = body.GetProperty("messages");
                Check(messages.EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool" &&
                    m.GetProperty("tool_call_id").GetString() == "diff") && !messages.ToString().Contains("private history"),
                    "Git evidence retained without reasoning history");
                if (index == 3) return Json(Verdict);
                if (mode == "length") return Json(Limited);
                var content = new StreamContent(new PausedStream(clock));
                content.Headers.ContentType = new("text/event-stream");
                return new(HttpStatusCode.OK) { Content = content };
            });
            profile.Parameters.Generation.ThinkingCharacters = mode == "characters" ? 18 : 0;
            using var http = new HttpClient(handler);
            using var session = await GitToolSession.CreateAsync(repo, sha, default);
            var verdict = await new ModelClient(http, clock).ReviewAsync(profile, session, "main", "Review", default, log: log.Add);
            var reason = mode == "length" ? "token_limit" : "thinking_" + mode;
            Check(verdict == "NO_BUGS" && handler.Count == 3 && log.Any(x => x.Contains("effort_retries: 1") &&
                x.Contains("thinking_reason: " + reason)), "Expected a single, logged recovery for " + mode);
            Console.WriteLine($"PASS: {mode} recovery retains Git context and records the lower effort.");
        }

        profile.Parameters.Generation.ThinkingCharacters = 1;
        foreach (var retry in new[] { true, false })
        {
            profile.Parameters.Generation.RetryLower = retry;
            var loop = new Handler((_, _) => Json(Limited));
            using var http = new HttpClient(loop);
            using var session = await GitToolSession.CreateAsync(repo, sha, default);
            try
            {
                await new ModelClient(http).ReviewAsync(profile, session, "main", "Review", default);
                throw new Exception("Reasoning-only result accepted");
            }
            catch (Exception error) when (error.Message.Contains("exceeded 1 characters") && loop.Count == (retry ? 2 : 1)) { }
        }
        Console.WriteLine("PASS: repeated reasoning overflow is terminal and lower-effort retry can be disabled.");
    }

    private sealed class PausedStream(ReviewClock clock) : MemoryStream(Encoding.UTF8.GetBytes(Thinking))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position == Length) clock.Advance(TimeSpan.FromSeconds(3));
            token.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer, token);
        }
    }
}
