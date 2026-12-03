using System.Net;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

internal sealed class CoverageAuditChecks(string scenario) : HttpMessageHandler
{
    private int packets, audits;
    private readonly List<string> evidencePatches = [];

    private static async Task MixedDataAsync()
    {
        var repo = Directory.CreateTempSubdirectory("KommitEye-mixed-").FullName;
        string Git(params string[] args)
        {
            var info = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var git = System.Diagnostics.Process.Start(info)!;
            var output = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            return git.ExitCode == 0 ? output.Trim() : throw new Exception("Fixture Git failed.");
        }
        Git("init", "-q");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("commit", "--allow-empty", "-qm", "base");
        var values = Enumerable.Range(0, 1100).Select(i => $"literal-payload-{i}").ToArray();
        File.WriteAllLines(Path.Combine(repo, "Records.csv"), values.Select((v,i) => $"{i},{v}").Prepend("id,value"));
        File.WriteAllText(Path.Combine(repo, "Records.json"), JsonSerializer.Serialize(new { rows = values.Select((v,i) => new { id=i, value=v }) }));
        File.WriteAllText(Path.Combine(repo, "Strings.cs"), "class Example {\nstatic string[] Values = [\n" +
            string.Join(",\n", values.Select(v => JsonSerializer.Serialize(v))) + "\n];\nint AFTER_DATA = 5;\n}");
        File.WriteAllLines(Path.Combine(repo, "Logic.cpp"), Enumerable.Range(0, 1000).Select(i => $"void lambda{i}() {{ sideEffect(); }}"));
        Git("add", ".");
        Git("commit", "-qm", "Mixed data");
        var sha = Git("rev-parse", "HEAD");
        var handler = new CoverageAuditChecks("mixed");
        using var http = new HttpClient(handler);
        using var tools = await GitToolSession.CreateAsync(repo, sha, default);
        await new ModelClient(http).ReviewAsync(new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" },
            tools, "test", "Review", default);
        var evidence = string.Join('\n', handler.evidencePatches);
        foreach (var marker in new[] { "lambda900", "sideEffect()", "AFTER_DATA", "Records.csv", "Strings.cs", "Records.json" })
            if (!evidence.Contains(marker)) throw new Exception("Missing ordinary evidence: " + marker);
        if (tools.SkippedData.Count() != 3 || evidence.Contains("literal-payload-500") || !tools.ReadyForFinal)
            throw new Exception("Incorrect mixed data coverage: " + string.Join('\n', tools.SkippedData));
        Console.WriteLine("PASS mixed data: literal strings, JSON records and CSV skipped; repeated executable code and adjacent change retained.");
    }
    internal static async Task RunAsync(string repository, string table, string dispute)
    {
        Environment.SetEnvironmentVariable("KOMMITEYE_DATA_DIR", Path.Combine(Path.GetTempPath(), "KommitEye-coverage-" + Guid.NewGuid()));
        foreach (var scenario in new[] { "table", "uncertain", "unsupported" })
        {
            var handler = new CoverageAuditChecks(scenario);
            using var http = new HttpClient(handler);
            var writer = new ReportWriter();
            var runner = new ReviewRunner(new GitService(), new ModelClient(http), new ConfigurationStore(), new StateStore(), writer);
            var sha = scenario == "table" ? table : dispute;
            var result = await runner.ReviewSingleCommitAsync(new AppSettings { RepositoryPath = Path.GetFullPath(repository) },
                new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" }, sha, default);
            if (scenario == "table")
            {
                if (handler.packets != 1 || result.SkippedData.Count != 2 || !result.ReportMarkdown.Contains("36864"))
                    throw new Exception("Missing OLD/NEW coverage in the saved table report.");
            }
            else if (handler.packets != 4 || result.Findings.Count != 0 || result.NeedsVerification.Count != 1 ||
                !result.ReportMarkdown.Contains("DeliveryReceiptRetryDelay") || writer.Browse(sha, outcome: "possible").Total == 0)
                throw new Exception("Disputed findings lost or duplicated.");
            Console.WriteLine($"PASS {scenario}: {handler.packets} packets, {result.NeedsVerification.Count} possible findings.");
        }
        await MixedDataAsync();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var messages = body.RootElement.GetProperty("messages");
        using var evidence = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
        var data = evidence.RootElement;
        var answer = "NO_BUGS";
        if (data.TryGetProperty("packet", out var packet))
        {
            if (packet.ValueKind != JsonValueKind.Null)
            {
                var patch = packet.GetProperty("Patch").GetString()!;
                evidencePatches.Add(patch);
                if (scenario == "table")
                {
                    if (!patch.Contains("36864") || patch.Contains("0x11,0x36") || !patch.Contains("seed: 29") || !patch.Contains("index < sizeof(table)"))
                        throw new Exception("Skipped data or surrounding code incorrect.");
                    if (messages.GetArrayLength() <= 2)
                    {
                        var calls = new[] { "text", "hex" }.Select(format => new { id = format, type = "function",
                            function = new { name = "git_file", arguments = JsonSerializer.Serialize(new { path = "src/generated/LookupTable.cpp", format }) } });
                        return Reply(new { finish_reason = "tool_calls", message = new { tool_calls = calls } });
                    }
                    var reads = messages.EnumerateArray().Where(m => m.GetProperty("role").GetString() == "tool")
                        .Select(m => m.GetProperty("content").GetString()!).ToArray();
                    if (reads.Length != 2 || reads.Any(r => r.Contains("0x1d,0x42")) || !reads.Any(r => r.Contains("omitted_data")))
                        throw new Exception("Literal payload leaked through Git tools.");
                }
                packets++;
                if (scenario is "uncertain" or "unsupported")
                    answer = $"BUG\nFILE: src/dispatch/policies/Delivery.cpp\nLINE: 106\nSIDE: NEW\nDESCRIPTION: DeliveryReceiptRetryDelay returns milliseconds for a delay in seconds (observation {packets}).\nEND";
            }
        }
        else
        {
            audits++;
            var decisions = data.GetProperty("requested_ids").EnumerateArray().Select(id =>
            {
                int n = id.GetInt32();
                if (n != 1) return (object)new { id = n, action = "duplicate", duplicateOf = 1, evidence = "Same caller, missing conversion and shortened delay." };
                return scenario == "unsupported" ? (object)new { id = n, action = "unsupported", contradicted = true,
                    file = "src/dispatch/policies/Delivery.cpp", line = 106, side = "NEW", quote = "return ToClockDelay",
                    evidence = "Model disputes the unit change." } :
                    new { id = n, action = audits == 1 ? "uncertain" : "read", evidence = "Need the clock definition.", file = "src/dispatch/RetryClock.cpp", line = 4, side = "NEW" };
            });
            answer = JsonSerializer.Serialize(decisions);
        }
        return Reply(new { finish_reason = "stop", message = new { content = answer } });
    }

    private static HttpResponseMessage Reply(object choice) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { choice } })) };
}
