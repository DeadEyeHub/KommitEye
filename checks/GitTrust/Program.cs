using System.Diagnostics;
using KommitEye.Services;

var root = Path.Combine(Path.GetTempPath(), "ke-trust-" + Guid.NewGuid().ToString("N"));
var repositories = Path.Combine(root, "repos");
var repository = Path.Combine(repositories, "review repository");
var other = Path.Combine(root, "untrusted repository");
Directory.CreateDirectory(repository);
Directory.CreateDirectory(other);
async Task<string> Git(string path, params string[] arguments)
{
    var info = new ProcessStartInfo("git") { WorkingDirectory = path, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new Exception(await stderr);
    return (await stdout).Trim();
}
void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
await Git(repository, "init", "-b", "main");
await Git(other, "init", "-b", "main");
var moduleDir = Path.Combine(repository, "third_party", "dependency");
Directory.CreateDirectory(moduleDir);
await Git(moduleDir, "init", "-b", "main");
await Git(moduleDir, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Pinned dependency");
var pinned = await Git(moduleDir, "rev-parse", "HEAD");
await Git(repository, "update-index", "--add", "--cacheinfo", "160000," + pinned + ",third_party/dependency");
await Git(repository, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-m", "Reference dependency");
var reviewedSha = await Git(repository, "rev-parse", "HEAD");
var expectedRoot = Path.GetFullPath(await Git(repository, "rev-parse", "--show-toplevel"));
var expectedModuleRoot = Path.GetFullPath(await Git(moduleDir, "rev-parse", "--show-toplevel"));
var selectedRepository = repository;
if (!OperatingSystem.IsWindows())
{
    // The target of the selected link can itself contain a symlinked ancestor (macOS /var).
    var linkedParent = Path.Combine(root, "linked repos");
    Directory.CreateSymbolicLink(linkedParent, repositories);
    var alias = Path.Combine(root, "linked worktree");
    Directory.CreateSymbolicLink(alias, Path.Combine(linkedParent, Path.GetFileName(repository)));
    selectedRepository = alias;
}
var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
var missingProfile = Path.Combine(root, "missing-service-profile", ".gitconfig");
Environment.SetEnvironmentVariable("KOMMITEYE_DATA_DIR", Path.Combine(root, "service-data"));
Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", missingProfile);
Environment.SetEnvironmentVariable("GIT_TEST_ASSUME_DIFFERENT_OWNER", "1");
var git = new GitService();
async Task ExpectOwnershipError(string path)
{
    try { await git.GetRepositoryRootAsync(path, default); throw new Exception("Untrusted repository was accepted."); }
    catch (GitException error) when (GitService.IsDubiousOwnership(error.Message)) { }
}
await ExpectOwnershipError(repository);
// The old profile-based write cannot create the missing profile directory.
try { await Git(repository, "config", "--global", "--add", "safe.directory", repository.Replace('\\', '/')); throw new InvalidOperationException("Profile unexpectedly writable."); }
catch (Exception error) when (error is not InvalidOperationException) { }
Check(!File.Exists(missingProfile), "service profile cannot receive global Git configuration");
await GitService.TrustRepositoryAsync(selectedRepository, default);
Check(string.Equals(await git.GetRepositoryRootAsync(selectedRepository, default), expectedRoot, pathComparison),
    "trust button fixes ownership without a writable service profile");
await git.GetBranchesAsync(repository, default);
Check(!File.Exists(missingProfile) && File.Exists(AppPaths.GitTrustConfig), "trust is persisted only in application data");
await GitService.TrustRepositoryAsync(repository, default);
var entries = await Git(repository, "config", "--file", AppPaths.GitTrustConfig, "--get-all", "safe.directory");
Check(entries == expectedRoot.Replace('\\', '/'), "repeated trust is idempotent and grants only the physical repository root");
await ExpectOwnershipError(other);
Check(true, "other repositories remain untrusted");
var child = Path.Combine(selectedRepository, "child"); Directory.CreateDirectory(child);
try { await GitService.TrustRepositoryAsync(child, default); throw new InvalidOperationException("Nested folder accepted."); }
catch (ArgumentException) { }
try { await GitService.TrustRepositoryAsync("*", default); throw new InvalidOperationException("Wildcard accepted."); }
catch (ArgumentException) { }
Check(await Git(repository, "config", "--file", AppPaths.GitTrustConfig, "--get-all", "safe.directory") == entries,
    "nested directories and wildcard trust are rejected without changing the saved list");
Check(string.Equals(Path.GetFullPath(await Git(repository, "-c", "include.path=" + AppPaths.GitTrustConfig.Replace('\\', '/'), "rev-parse", "--show-toplevel")),
    expectedRoot, pathComparison),
    "a fresh Git process can use the persisted trust file");
using var tools = await GitToolSession.CreateAsync(repository, reviewedSha, default);
const string moduleQuery = """{"submodule":"third_party/dependency"}""";
// Connection probes preserve Git's ownership-test switch; the review sandbox strips GIT_*.
await ExpectOwnershipError(moduleDir);
await GitService.TrustRepositoryAsync(moduleDir, default);
Check(string.Equals(await git.GetRepositoryRootAsync(moduleDir, default), expectedModuleRoot, pathComparison),
    "explicit trust resolves ownership for the nested repository");
Check((await tools.ExecuteAsync("git_metadata", moduleQuery, default)).Contains(pinned), "trusted submodule exposes the pinned commit");
await ExpectOwnershipError(other);
Console.WriteLine("PASS: service-account repository trust checks.");
