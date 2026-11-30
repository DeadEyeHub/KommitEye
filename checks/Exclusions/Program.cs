using System.Diagnostics;
using System.Net;
using System.Text.Json;
using KommitEye.Models;
using KommitEye.Services;

var root = Directory.CreateTempSubdirectory("kommiteye-exclusions-").FullName;
Environment.SetEnvironmentVariable("KOMMITEYE_DATA_DIR", Path.Combine(root, "data"));
var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
async Task<string> Git(params string[] args)
{
    var info = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new Exception(await error);
    return (await output).TrimEnd();
}
void Write(string path, string text)
{
    var file = Path.Combine(repo, path);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, text);
}
async Task<string> Commit(string name)
{
    await Git("add", "."); await Git("commit", "-qm", name); return await Git("rev-parse", "HEAD");
}
async Task<string> Content(GitToolSession tools, string name, object? args = null)
{
    using var result = JsonDocument.Parse(await tools.ExecuteAsync(name, JsonSerializer.Serialize(args ?? new { }), default));
    return result.RootElement.GetProperty("content").GetString()!;
}

try
{
    const string rules = "generated/\nassets/*.png\n*.html\n!web/index.html";
    var filter = new ReviewPathRules(rules);
    foreach (var (path, included) in new[] { ("generated/code.cs", false), ("generated/sub/a.txt", false),
        ("assets/a.png", false), ("assets/sub/a.png", false), ("elsewhere/a.png", true),
        ("assets/a.svg", true), ("web/index.html", true), ("web/sub/index.html", false),
        ("index.html", false), ("web/INDEX.HTML", true), ("src/main.cs", true) })
        Check(filter.Includes(path) == included, "rule " + path);
    Check(!new ReviewPathRules("!web/index.html\n*.html").Includes("web/index.html"), "last matching rule wins");
    Check(new ReviewPathRules("generated/\n!generated/index.html").Includes("generated/index.html"), "include inside an excluded directory");
    Check(new ReviewPathRules("vendor/\n!vendor/src/keep.cs").MayIncludeDirectory("vendor") &&
        !new ReviewPathRules("!vendor/src/keep.cs\nvendor/").MayIncludeDirectory("vendor"), "submodule traversal respects ordered includes");
    Check(new ReviewPathRules("# comment\n\n").Includes("anything"), "empty and comment lines");
    foreach (var bad in new[] { "!", "../private", "a/../b", "C:/absolute" })
    {
        try { _ = new ReviewPathRules(bad); throw new Exception("Invalid rule accepted: " + bad); }
        catch (ArgumentException) { }
    }
    var store = new ConfigurationStore();
    store.SaveSettings(new AppSettings { ReviewExclusions = rules });
    Check(store.LoadSettings().ReviewExclusions == rules, "legacy settings round trip");
    store.InitializeProjects();
    store.SaveSettings(new AppSettings { ReviewExclusions = rules + "\n*.png" });
    Check(store.LoadSettings().ReviewExclusions == rules + "\n*.png", "project settings round trip");

    await Git("init", "-b", "main"); await Git("config", "user.email", "fixture@example.invalid");
    await Git("config", "user.name", "Fixture"); await Git("config", "core.autocrlf", "false");
    Write("generated/bundle.html", "EXCLUDED_SENTINEL " + new string('x', 2_000_000));
    Write("assets/sub/logo.png", "EXCLUDED_SENTINEL");
    Write("web/index.html", "INCLUDED_SENTINEL root\n");
    Write("src/main.cs", "INCLUDED_SENTINEL code\n");
    var first = await Commit("root");
    var parameters = new ModelParameters { SnapshotMb = 1 };
    using (var tools = await GitToolSession.CreateAsync(repo, first, default, parameters, rules))
    {
        Check(!await tools.IsEmptyAsync(default), "root commit includes selected files");
        var diff = await Content(tools, "git_diff");
        Check(diff.Contains("web/index.html") && diff.Contains("src/main.cs") && !diff.Contains("EXCLUDED_SENTINEL") && tools.ReadyForFinal,
            "huge excluded HTML never enters the 1 MiB diff snapshot");
        Check(tools.ExcludedPaths.SequenceEqual(new[] { "assets/sub/logo.png", "generated/bundle.html" }), "excluded path inventory");
        Check(await Content(tools, "git_search", new { query = "EXCLUDED_SENTINEL" }) == "", "search cannot bring excluded content back");
        Check((await Content(tools, "git_search", new { query = "INCLUDED_SENTINEL", path = "web" })).Contains("web/index.html"), "search includes explicit exception");
        using var denied = JsonDocument.Parse(await tools.ExecuteAsync("git_file", """{"path":"generated/bundle.html","format":"hex"}""", default));
        Check(denied.RootElement.GetProperty("status").GetString() == "excluded", "direct and byte reads are excluded");
    }

    Write("generated/bundle.html", "EXCLUDED_SENTINEL " + new string('y', 2_000_000));
    var excludedCommit = await Commit("only generated content");
    var noModel = new Handler(_ => throw new Exception("All-excluded review called the model"));
    using (var http = new HttpClient(noModel))
    {
        var runner = new ReviewRunner(new GitService(), new ModelClient(http), store, new StateStore(), new ReportWriter());
        var result = await runner.ReviewSingleCommitAsync(new AppSettings { RepositoryPath = repo, BranchRef = "refs/heads/main", ReviewExclusions = rules },
            new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1" }, excludedCommit, default);
        Check(result.AllFilesExcluded && !result.EmptyDiff && result.Failure == null && noModel.Requests == 0, "all excluded is distinct from clean and empty, with zero model requests");
        Check(result.ReportMarkdown.Contains("generated/bundle.html") && !result.ReportMarkdown.Contains("no bugs found"), "report identifies excluded files");
        var reports = new ReportStore(AppPaths.DataDirectory);
        Check(reports.Browse(outcome: "excluded").Total == 1 && reports.Browse(outcome: "clean").Total == 0, "persisted result and report filters");
        Check(reports.AuthorReviews("fixture@example.invalid").Single().Outcome == "excluded" &&
            reports.AuthorReviews("fixture@example.invalid", filter: "clean").Count == 0, "author portal does not call excluded reviews clean");
    }

    await Git("mv", "web/index.html", "web/renamed.html");
    var renamed = await Commit("rename included to excluded");
    using (var tools = await GitToolSession.CreateAsync(repo, renamed, default, parameters, rules))
    {
        var diff = await Content(tools, "git_diff");
        Check(diff.Contains("deleted file") && !diff.Contains("renamed.html"), "rename preserves included deletion and excludes destination");
        Check((await Content(tools, "git_search", new { query = "INCLUDED_SENTINEL", commit = excludedCommit })).Contains("web/index.html"), "parent revision uses the same rules");
    }

    // A gitlink to an unavailable local checkout must not be opened when its folder is excluded.
    await Git("update-index", "--add", "--cacheinfo", "160000," + first + ",vendor");
    await Git("commit", "-qm", "excluded uninitialized module");
    using (var tools = await GitToolSession.CreateAsync(repo, await Git("rev-parse", "HEAD"), default, parameters, "vendor/\n!web/index.html"))
        Check(await tools.IsEmptyAsync(default), "excluded submodule does not require initialization");
    await Git("rm", "--cached", "vendor"); await Git("commit", "-qm", "remove fixture gitlink");

    // Force multiple literal-path batches and multiple diff pages without shell pathspec interpretation.
    for (var i = 0; i < 260; i++) Write($"many/{i:000}-" + new string('a', 65) + ".txt", $"UNIQUE_{i:000}\n");
    var many = await Commit("many paths");
    using (var tools = await GitToolSession.CreateAsync(repo, many, default, new ModelParameters(), "*.html"))
    {
        var text = new System.Text.StringBuilder(); int? offset = 0;
        do
        {
            using var page = JsonDocument.Parse(await tools.ExecuteAsync("git_diff", JsonSerializer.Serialize(new { offset }), default));
            text.Append(page.RootElement.GetProperty("content").GetString());
            offset = page.RootElement.GetProperty("next_offset").ValueKind == JsonValueKind.Null ? null : page.RootElement.GetProperty("next_offset").GetInt32();
        } while (offset != null);
        Check(Enumerable.Range(0, 260).All(i => text.ToString().Split($"+UNIQUE_{i:000}\n").Length == 2) && tools.ReadyForFinal,
            "batched literal paths preserve every diff page exactly once");
        text.Clear(); offset = 0;
        do
        {
            using var page = JsonDocument.Parse(await tools.ExecuteAsync("git_search", JsonSerializer.Serialize(new { query = "UNIQUE_", offset }), default));
            text.Append(page.RootElement.GetProperty("content").GetString());
            offset = page.RootElement.GetProperty("next_offset").ValueKind == JsonValueKind.Null ? null : page.RootElement.GetProperty("next_offset").GetInt32();
        } while (offset != null);
        Check(text.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 260,
            "batched search preserves matching lines across pages");
    }

    Write("review-a.txt", string.Concat(Enumerable.Range(0, 1200).Select(i => $"new source line {i:0000}\n")));
    Write("review-b.txt", string.Concat(Enumerable.Range(0, 1200).Select(i => $"other source line {i:0000}\n")));
    var packetCommit = await Commit("packet scope");
    var profile = new ModelProfile { Model = "fixture", Endpoint = "https://fixture.invalid/v1", Parameters = new() { CrossFileMaxRounds = 1, MaxRounds = 1 } };
    foreach (var changed in new[] { false, true })
    {
        int packets = 0;
        var handler = new Handler(messages =>
        {
            using var evidence = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            if (evidence.RootElement.GetProperty("packet").ValueKind == JsonValueKind.Null && !changed)
                return """{"choices":[{"finish_reason":"tool_calls","message":{"tool_calls":[{"id":"m","type":"function","function":{"name":"git_metadata","arguments":"{}"}}]}}]}""";
            packets++;
            return """{"choices":[{"finish_reason":"stop","message":{"content":"NO_BUGS"}}]}""";
        });
        using var http = new HttpClient(handler);
        using var checkpoint = new PacketCheckpoint("scope", repo, "main", packetCommit);
        using var tools = await GitToolSession.CreateAsync(repo, packetCommit, default, profile.Parameters, changed ? "*.html\nreview-b.txt" : "*.html");
        try
        {
            await new ModelClient(http).ReviewAsync(profile, tools, "main", "Review", default, checkpoint: checkpoint);
            Check(changed && packets > 1 && tools.ReadyForFinal, "changed exclusions invalidate completed packet checkpoints");
            checkpoint.Complete();
        }
        catch (ReviewBudgetException) when (!changed && checkpoint.CompletedPackets > 0) { }
    }
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    // Only the fixture directory created by this process is removed.
    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(root, true);
}

sealed class Handler(Func<JsonElement, string> respond) : HttpMessageHandler
{
    public int Requests { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        return new(HttpStatusCode.OK) { Content = new StringContent(respond(body.RootElement.GetProperty("messages"))) };
    }
}
