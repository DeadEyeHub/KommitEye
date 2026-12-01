using System.Diagnostics;
using System.Text.RegularExpressions;
using KommitEye.Models;

namespace KommitEye.Services;

/// <summary>Async-flow scoped correlation; no process-global mutable active run.</summary>
public sealed class ReviewTrace : IDisposable
{
    private static readonly AsyncLocal<ReviewTrace?> Active = new();
    public static ReviewTrace? Current => Active.Value;
    private readonly ReviewTrace? _previous;
    private readonly ReportStore _store;
    private readonly Action<string> _journal;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly string _secret;
    private bool _finished;
    public long RunId { get; }
    public string ModelKey { get; }

    public ReviewTrace(ReportStore store, string project, string repository, string branch, string sha,
        ModelProfile profile, Action<string> journal)
    {
        _store = store; _journal = journal;
        _secret = string.IsNullOrEmpty(profile.ApiKeyEnvironment) ? profile.ApiKey
            : Environment.GetEnvironmentVariable(profile.ApiKeyEnvironment) ?? profile.ApiKey;
        ModelKey = store.RegisterModel(profile);
        RunId = store.StartRun(project, repository, branch, sha, ModelKey);
        _previous = Active.Value; Active.Value = this;
        Journal($"Review started / Ревью начато | run={RunId} | commit={sha} | model={profile.Model}");
    }

    public static string Redact(string text)
    {
        if (Current?._secret is { Length: > 0 } secret) text = text.Replace(secret, "[redacted]", StringComparison.Ordinal);
        text = GitService.SanitizeDiagnostic(text);
        text = Regex.Replace(text, "(?i)(Bearer\\s+)[^\\s\"']+", "$1[redacted]");
        return Regex.Replace(text, "(?i)((?:api[_-]?key|access[_-]?token|password|authorization|client_secret)[\"']?\\s*[:=]\\s*[\"']?)[^\\s\"',}]+", "$1[redacted]");
    }

    public void Log(string kind, string message, string? callId = null) => _store.AppendRunLog(RunId, kind, message, callId);
    public void Usage(TokenUsage? usage) => _store.RecordRunUsage(RunId, ModelKey, usage);
    private void Journal(string text) => _journal(Redact(text));
    public void Finish(string status, ReviewResult? result = null, string? error = null)
    {
        if (_finished) return;
        Journal($"Review {status} | run={RunId} | {_clock.Elapsed.TotalSeconds:F1}s" + (error is null ? "" : " | " + error));
        _store.FinishRun(RunId, status, _clock.Elapsed.TotalMilliseconds, result?.Findings.Count ?? 0, error);
        _finished = true;
    }
    public void Dispose()
    {
        try { if (!_finished) Finish("interrupted", error: "Review exited without a terminal result."); }
        finally { Active.Value = _previous; }
    }

    public static async Task<string> InvokeToolAsync(string name, string arguments, string? providerId, Func<string?, Task<string>> action)
    {
        var current = Current;
        if (current is null) return await action(null);
        var (id, retry) = current._store.StartTool(current.RunId, current.ModelKey, name, arguments, providerId);
        current.Log("tool", $"{name} started" + (retry is null ? "" : " retry_of=" + retry) + $"\narguments: {arguments}", id);
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await action(id);
            current._store.FinishTool(id, "completed", clock.Elapsed.TotalMilliseconds, result, null);
            current.Log("tool", $"{name} completed ({clock.Elapsed.TotalMilliseconds:F0} ms)\n{result}", id);
            return result;
        }
        catch (Exception error)
        {
            var status = error is TimeoutException || error.Message.Contains("timed out", StringComparison.OrdinalIgnoreCase) || error.Message.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                ? "timeout" : error is OperationCanceledException ? "canceled" : "failed";
            current._store.FinishTool(id, status, clock.Elapsed.TotalMilliseconds, null, error.Message);
            current.Log("tool", $"{name} {status}: {error}", id);
            current.Journal($"Tool error / Ошибка инструмента {name} | call_id={id} | {status}: {error.Message}");
            throw;
        }
    }
}
