using System.Diagnostics;
using System.Text;
using KommitEye.Services;
using KommitEye.Models;

var repo = Path.Combine(Path.GetTempPath(), "KommitEye-paging-" + Guid.NewGuid());
Directory.CreateDirectory(repo);
await Git(null, "init", "-b", "main");
var input = new StringBuilder();
for (var i = 1; i <= 205; i++)
{
    var subject = $"Commit {i}";
    var message = subject + "\n\nDescription with a tab\tand another line\n" + new string('x', 400);
    var content = $"Value {i}\n";
    input.Append($"commit refs/heads/main\ncommitter Fixture <fixture@example.invalid> 1000000000 +0000\ndata {message.Length}\n{message}\nM 100644 inline file.txt\ndata {content.Length}\n{content}\n");
}
await Git(input.ToString(), "fast-import", "--quiet");
var git = new GitService();
var head = await git.GetBranchHeadAsync(repo, "refs/heads/main", default);
var first = await git.GetCommitPageAsync(repo, head, 0, 101, default);
Check(first.Count == 101 && first[0].Subject == "Commit 205", "first page and lookahead");
Check(first.All(c => c.Author == "Fixture" && c.Date == DateTimeOffset.FromUnixTimeSeconds(1000000000)), "author and commit timestamp preserved");
Check(first[0].Message == "Commit 205\n\nDescription with a tab\tand another line\n" + new string('x', 400), "full multiline description preserved without truncation");
// Move the branch while paging the pinned history.
await Git(null, "update-ref", "refs/heads/main", first[10].Sha);
var second = await git.GetCommitPageAsync(repo, head, 100, 101, default);
var last = await git.GetCommitPageAsync(repo, head, 200, 101, default);
var all = first.Take(100).Concat(second.Take(100)).Concat(last).ToArray();
Check(second.Count == 101 && last.Count == 5, "page sizes");
Check(all.Select(c => c.Sha).Distinct().Count() == 205, "no duplicates");
Check(all.Select(c => c.Subject).SequenceEqual(Enumerable.Range(1, 205).Reverse().Select(i => $"Commit {i}")), "no missing or reordered commits after branch moves");
Check((await git.GetCommitPageAsync(repo, head, 205, 101, default)).Count == 0, "end of history");
Check((await git.GetRecentCommitsAsync(repo, "refs/heads/main", default)).Count == 100, "existing API remains compatible");
using var cancellation = new CancellationTokenSource();
cancellation.Cancel();
try { await git.GetCommitPageAsync(repo, head, 0, 101, cancellation.Token); throw new Exception("Cancellation ignored"); }
catch (OperationCanceledException) { }
Console.WriteLine("PASS: 205 commits across three pages; no duplicates or gaps after branch moves; end of history and cancellation.");
var info = await git.GetCommitInfoAsync(repo, head, default);
Check(info.Subject == first[0].Subject && info.Message == first[0].Message, "review metadata preserves full title and description");
Check(info.Size == new CommitSize(1, 1, 1, 0), "changed line counts against parent");
var rootInfo = await git.GetCommitInfoAsync(repo, last[^1].Sha, default);
Check(rootInfo.Size == new CommitSize(1, 1, 0, 0), "root commit compared with empty tree");
var longTitle = "Full title " + new string('t', 20000);
var longMessage = longTitle + "\n\nFull body with\ta tab\n```\n<script>text</script>\n";
await Git($"commit refs/heads/stats\ncommitter Fixture <fixture@example.invalid> 1000000000 +0000\ndata {longMessage.Length}\n{longMessage}\nfrom {head}\n", "fast-import", "--quiet");
var empty = await git.GetBranchHeadAsync(repo, "refs/heads/stats", default);
info = await git.GetCommitInfoAsync(repo, empty, default);
Check(info.Subject == longTitle && info.Message == longMessage.TrimEnd('\n'), "long title beyond old metadata limit and multiline body preserved");
Check(info.Size == new CommitSize(0, 0, 0, 0), "empty commit size is zero");
await Git($"commit refs/heads/stats\ncommitter Fixture <fixture@example.invalid> 1000000000 +0000\ndata 6\nbinary\nfrom {empty}\nM 100644 inline image.bin\ndata 4\na\0b\n\nM 100644 inline spaced name.txt\ndata 4\na\nb\n\nD file.txt\n", "fast-import", "--quiet");
var binary = await git.GetBranchHeadAsync(repo, "refs/heads/stats", default);
Check((await git.GetCommitInfoAsync(repo, binary, default)).Size == new CommitSize(3, 2, 1, 1), "binary, added and deleted files counted without binary line estimates");
await Git($"commit refs/heads/stats\ncommitter Fixture <fixture@example.invalid> 1000000000 +0000\ndata 5\nmerge\nfrom {binary}\nmerge {empty}\nM 100644 inline merged.txt\ndata 2\nm\n\n", "fast-import", "--quiet");
var merge = await git.GetBranchHeadAsync(repo, "refs/heads/stats", default);
Check((await git.GetCommitInfoAsync(repo, merge, default)).Size == new CommitSize(1, 1, 0, 0), "merge size compared with first parent");
Console.WriteLine("PASS: complete commit metadata and size for root, regular, empty, binary and merge commits.");
async Task<string> ExportDiff(string sha)
{
    using var output = new MemoryStream(); await git.WriteCommitDiffAsync(repo, sha, output, default);
    return Encoding.UTF8.GetString(output.ToArray());
}
Check((await ExportDiff(rootInfo.Sha)).Contains("+Value 1"), "root diff exports additions against empty tree");
Check((await ExportDiff(head)).Contains("-Value 204") && (await ExportDiff(head)).Contains("+Value 205"), "regular diff exports selected commit only");
Check(await ExportDiff(empty) == "", "empty commit exports an empty patch");
var binaryDiff = await ExportDiff(binary);
Check(binaryDiff.Contains("GIT binary patch") && binaryDiff.Contains("deleted file mode"), "diff includes binary payload and deleted files");
var patchFile = Path.Combine(repo, "fixture.diff");
await File.WriteAllTextAsync(patchFile, binaryDiff, new UTF8Encoding(false));
await Git(null, "read-tree", empty);
await Git(null, "apply", "--cached", "--binary", patchFile);
await Git(null, "diff", "--cached", "--exit-code", binary, "--");
var mergeDiff = await ExportDiff(merge);
Check(mergeDiff.Contains("merged.txt") && !mergeDiff.Contains("image.bin"), "merge diff compares first parent");
var largeText = string.Concat(Enumerable.Range(0, 10000).Select(i => $"line-{i:D5} " + new string('x', 100) + "\n"));
await Git($"commit refs/heads/stats\ncommitter Fixture <fixture@example.invalid> 1000000000 +0000\ndata 5\nlarge\nfrom {merge}\nM 100644 inline large.txt\ndata {largeText.Length}\n{largeText}\n", "fast-import", "--quiet");
var largeSha = await git.GetBranchHeadAsync(repo, "refs/heads/stats", default);
var largeDiff = await ExportDiff(largeSha);
Check(largeDiff.Length > 1_000_000 && largeDiff.Contains("+line-00000") && largeDiff.Contains("+line-09999"), "diff export is not limited by visible log or model context size");
using (var output = new MemoryStream())
{
    try { await git.WriteCommitDiffAsync(repo, largeSha, output, cancellation.Token); throw new Exception("Diff cancellation ignored"); }
    catch (OperationCanceledException) { }
}
Console.WriteLine("PASS: full diff export for root, empty, text, binary and merge commits; binary patch applies cleanly; large output and cancellation.");
await SubmoduleFetchChecks.RunAsync();

async Task Git(string? inputText, params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (inputText is not null) await process.StandardInput.WriteAsync(inputText);
    process.StandardInput.Close();
    await process.WaitForExitAsync();
    await output;
    if (process.ExitCode != 0) throw new Exception(await error);
}
static void Check(bool value, string name) { if (!value) throw new Exception(name); }
