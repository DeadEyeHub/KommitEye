using System.Diagnostics;
using System.Net;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

internal sealed class GroupedPacketChecks : HttpMessageHandler
{
    private readonly List<string> patches = [];
    private int requests;
    private bool synthesis;

    internal static async Task RunAsync(string repo, string[] shas)
    {
        if (shas.Length == 0) throw new ArgumentException("Supply the SHAs of packet fixtures 21–23.");
        foreach (var sha in shas)
        {
            var handler = new GroupedPacketChecks();
            using var http = new HttpClient(handler);
            using var tools = await GitToolSession.CreateAsync(repo, sha, default);
            var profile = new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" };
            var review = await new ModelClient(http).ReviewAsync(profile, tools, "test", "Review", default);
            var git = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var arg in new[] { "-C", repo, "diff", "-U5", sha + "^", sha, "--" }) git.ArgumentList.Add(arg);
            using var diff = Process.Start(git)!;
            var expected = await diff.StandardOutput.ReadToEndAsync();
            await diff.WaitForExitAsync();
            static string[] Evidence(string patch) => patch.Replace("\r\n", "\n").Split('\n')
                .Where(l => l.StartsWith("@@ ") || l.StartsWith(' ') ||
                    (l.StartsWith('+') && !l.StartsWith("+++ ")) || (l.StartsWith('-') && !l.StartsWith("--- "))).ToArray();
            if (diff.ExitCode != 0 || !Evidence(expected).SequenceEqual(handler.patches.SelectMany(Evidence)) ||
                handler.patches.Count >= 33 || !handler.synthesis || !tools.ReadyForFinal || review != "NO_BUGS")
                throw new Exception("Incomplete coverage or ineffective grouping for " + sha);
            Console.WriteLine($"PASS {sha[..8]}: 33 hunks in {handler.patches.Count} packets; complete ordered evidence, shared clock definition and atomic tool-call recovery.");
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var messages = body.RootElement.GetProperty("messages");
        if (messages.GetRawText().Contains("rejected-batch")) throw new Exception("Rejected calls leaked into history.");
        requests++;
        if (requests <= 2)
        {
            if (requests == 2 && !messages.ToString().Contains("Resend the tool calls"))
                throw new Exception("Missing in-context argument recovery.");
            var id = requests == 1 ? "rejected-batch" : "valid";
            var calls = new[] {
                new { id = id + "-metadata", type = "function", function = new { name = "git_metadata", arguments = "{}" } },
                new { id = id + "-file", type = "function", function = new { name = "git_file",
                    arguments = requests == 1 ? "{\"path\":\"src/dispatch" : "{\"path\":\"src/dispatch/RetryClock.cpp\"}" } }
            };
            return Reply(new { finish_reason = "tool_calls", message = new { tool_calls = calls } });
        }
        using var evidence = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
        var packet = evidence.RootElement.GetProperty("packet");
        if (packet.ValueKind == JsonValueKind.Null) synthesis = true;
        else
        {
            var patch = packet.GetProperty("Patch").GetString()!;
            var related = packet.TryGetProperty("RelatedPatch", out var context) ? context.GetString() : "";
            if (!(patch + related).Contains("+    return std::chrono::milliseconds{interval};"))
                throw new Exception("Missing clock implementation in caller evidence.");
            patches.Add(patch);
        }
        return Reply(new { finish_reason = "stop", message = new { content = "NO_BUGS" } });
    }

    private static HttpResponseMessage Reply(object choice) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { choice } })) };
}
