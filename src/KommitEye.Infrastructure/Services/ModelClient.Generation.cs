using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using KommitEye.Models;

namespace KommitEye.Services;

internal sealed record GenerationAttempt(GenerationStage Stage, string Effort, int Reductions = 0, string? Reason = null);

public sealed class ThinkingLimitException(string reason, string message) : Exception(message)
{
    internal string Reason { get; } = reason;
}

public sealed partial class ModelClient
{
    private static bool ThinkingConflict(string body) =>
        body.Contains("conflict", StringComparison.OrdinalIgnoreCase) &&
        body.Contains("enable_thinking", StringComparison.OrdinalIgnoreCase) &&
        body.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase);

    // Remember one confirmed alias per client without changing a saved profile.
    private sealed record EffortTarget(string Endpoint, string Model);
    private volatile EffortTarget? _effortTarget;

    private GenerationAttempt ResolveGeneration(ModelProfile profile, GenerationStage stage, bool tokenRecovery)
    {
        var parameters = profile.Parameters;
        var options = parameters.Generation;
        var effort = options?.OverrideFor(stage) ?? options?.Effort;
        var useEffort = effort != null || options?.PreserveThinking != null ||
            profile.Model.Contains("qwen4", StringComparison.OrdinalIgnoreCase) ||
            (_effortTarget is { } known && known.Endpoint == profile.Endpoint && known.Model == profile.Model);
        if (tokenRecovery || (effort == null && parameters.DisableThinking))
            effort = useEffort ? "off" : "legacy-off";
        return new(stage, effort ?? "auto", tokenRecovery ? 1 : 0, tokenRecovery ? "token_limit" : null);
    }

    private static JsonContent ChatContent(ModelParameters parameters, Dictionary<string, object> payload,
        GenerationAttempt attempt)
    {
        var options = parameters.Generation;
        var template = new Dictionary<string, object>();
        if (attempt.Effort == "legacy-off") template["enable_thinking"] = false;
        else if (attempt.Effort != "auto") template["reasoning_effort"] = attempt.Effort;
        if (options?.PreserveThinking is bool preserve) template["preserve_thinking"] = preserve;
        if (template.Count > 0) payload["chat_template_kwargs"] = template;
        if (options != null)
        {
            payload["temperature"] = parameters.Temperature;
            payload["top_p"] = parameters.TopP;
        }
        if (options?.TopK is int topK) payload["top_k"] = topK;
        if (options?.MinP is double minP) payload["min_p"] = minP;
        if (options?.PresencePenalty is double presence) payload["presence_penalty"] = presence;
        if (options?.FrequencyPenalty is double frequency) payload["frequency_penalty"] = frequency;
        if (options?.RepetitionPenalty is double repetition) payload["repetition_penalty"] = repetition;
        if (attempt.Stage == GenerationStage.Connection && options?.ThinkingSeconds > 0)
            payload["stream"] = true;
        if (parameters.MaxTokens > 0) payload.TryAdd("max_tokens", parameters.MaxTokens);
        return JsonContent.Create(payload);
    }

    private async Task<JsonDocument> GenerateAsync(ModelProfile profile, Dictionary<string, object> payload,
        GenerationStage stage, CancellationToken token, Action<string>? log = null, Action<TokenUsage?>? usage = null,
        Action? beforeRequest = null, Func<bool>? reserveRound = null, bool tokenRecovery = false)
    {
        var attempt = ResolveGeneration(profile, stage, tokenRecovery);
        var key = ResolveApiKey(profile);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post, ResolveEndpoint(profile.Endpoint))
            {
                Content = ChatContent(profile.Parameters, payload, attempt)
            };
            if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (stage is GenerationStage.Review or GenerationStage.Packet or GenerationStage.CrossFile)
                log?.Invoke("API request body: " + await request.Content.ReadAsStringAsync(token));
            try
            {
                if (stage is GenerationStage.Skip or GenerationStage.Connection)
                    return await ReadModelAttemptAsync(request, profile, token, log, usage, attempt);
                return await SendReviewRequestAsync(request, profile, token, log, usage, beforeRequest, attempt);
            }
            catch (ReviewApiException error) when (error.StatusCode == HttpStatusCode.BadRequest &&
                attempt.Effort == "legacy-off" && ThinkingConflict(error.ResponseExcerpt))
            {
                // An alias can hide Qwen4 until the server rejects the old boolean switch.
                token.ThrowIfCancellationRequested();
                if (reserveRound?.Invoke() == false) throw;
                log?.Invoke("Conflicting thinking settings. Retrying with reasoning_effort=off only.");
                attempt = attempt with { Effort = "off", Reason = "thinking_conflict" };
            }
            catch (ThinkingLimitException error)
            {
                token.ThrowIfCancellationRequested();
                if (attempt.Reductions != 0 || attempt.Effort is "off" or "legacy-off" ||
                    profile.Parameters.Generation?.RetryLower != true || reserveRound?.Invoke() == false)
                    throw;
                var lower = attempt.Effort == "low" ? "off" : "low";
                log?.Invoke($"{error.Message} Retrying once with reasoning_effort={lower} in the same context.");
                attempt = new(stage, lower, 1, error.Reason);
            }
        }
    }
}
