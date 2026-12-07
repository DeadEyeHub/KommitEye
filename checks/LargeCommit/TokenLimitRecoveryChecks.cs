using System.Net;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

internal sealed class TokenLimitRecoveryChecks : HttpMessageHandler
{
    private const string Limited = """{"choices":[{"finish_reason":"length","message":{"content":"","reasoning":"discarded loop"}}]}""";
    private const string Lookup = """{"choices":[{"finish_reason":"tool_calls","message":{"tool_calls":[{"id":"lookup","type":"function","function":{"name":"git_metadata","arguments":"{}"}}]}}]}""";
    private const string Verdict = """{"choices":[{"finish_reason":"stop","message":{"content":"NO_BUGS"}}]}""";
    private int requests;
    private string? packetEvidence;

    internal static async Task RunAsync(string repository, string sha)
    {
        var profile = new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" };
        var handler = new TokenLimitRecoveryChecks();
        using var http = new HttpClient(handler);
        using var session = await GitToolSession.CreateAsync(repository, sha, default);
        using var checkpoint = new PacketCheckpoint(Guid.NewGuid().ToString(), repository, "test", sha);
        try
        {
            await new ModelClient(http).ReviewAsync(profile, session, "test", "Review", default, checkpoint: checkpoint);
            throw new Exception("Repeated token limit produced a completed review.");
        }
        catch (InvalidDataException error) when (error.Message.Contains("token limit") &&
            handler.requests == 5 && checkpoint.CompletedPackets == 1 && !session.ReadyForFinal) { }
        Console.WriteLine("PASS token limit: one retry per packet, tool history and validated checkpoint retained");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var messages = body.RootElement.GetProperty("messages");
        var evidence = messages[1].GetProperty("content").GetString();
        var hasOverride = body.RootElement.TryGetProperty("chat_template_kwargs", out var template);
        requests++;
        if (hasOverride != (requests is 3 or 5) || (hasOverride && template.GetProperty("enable_thinking").GetBoolean()))
            throw new Exception("Thinking should be disabled only for the recovery request.");
        if (messages.ToString().Contains("discarded loop"))
            throw new Exception("Failed reasoning was replayed.");
        if (requests is 1 or 4)
        {
            if (evidence == packetEvidence) throw new Exception("Expected a new packet after the validated verdict.");
            packetEvidence = evidence;
        }
        else if (evidence != packetEvidence) throw new Exception("Recovery lost the assigned packet.");
        if (requests == 3 && !messages.EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool" &&
            m.GetProperty("tool_call_id").GetString() == "lookup" && m.GetProperty("content").GetString()!.Contains("reviewed_sha")))
            throw new Exception("Recovery lost the Git result.");
        var response = requests switch
        {
            1 => Lookup,
            2 or 4 or 5 => Limited,
            3 => Verdict,
            _ => throw new Exception("Unexpected retry after the second token limit.")
        };
        return new(HttpStatusCode.OK) { Content = new StringContent(response) };
    }
}
