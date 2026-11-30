using System.Text;
using KommitEye.Models;

namespace KommitEye.Services;

public sealed partial class GitToolSession
{
    private ReviewPathRules _pathRules = new("");
    private string[]? _includedChanges;
    private readonly HashSet<string> _excludedPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _searchPaths = new(StringComparer.Ordinal);
    public string ExclusionRules => _pathRules.Text;
    public IReadOnlyList<string> ExcludedPaths => _excludedPaths.Concat(_submodules.Values.SelectMany(s => s.ExcludedPaths))
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private bool IncludesFile(string path) => _pathRules.Includes(_modulePath + path);

    private async Task<string[]> IncludedChangesAsync(CancellationToken token)
    {
        if (_includedChanges != null) return _includedChanges;
        var args = DiffArguments(true).Select(a => a == "--name-status" ? "--raw" : a).ToList();
        args.Insert(1, "-z");
        args.Insert(1, "--no-abbrev");
        var result = await GitService.ReadPageAsync(_repository, 0, 16_000_000, token, null,
            _parameters.GitChangedFilesTimeoutSeconds, args.ToArray());
        if (result.ExitCode != 0 || result.HasMore) throw new GitException("Cannot enumerate complete paths for review exclusions. " + result.Error);
        var fields = result.Output.Split('\0');
        if (fields.Length % 2 != 1 || fields[^1] != "") throw new GitException("Incomplete changed path list.");
        var included = new List<string>();
        for (var i = 0; i < fields.Length - 1; i += 2)
        {
            var modes = fields[i].Split(' ');
            if (modes.Length != 5) throw new GitException("Invalid changed path record.");
            var path = fields[i + 1];
            var module = modes[0] == ":160000" || modes[1] == "160000";
            if (module ? IncludesFile(path) && _pathRules.MayIncludeDirectory(_modulePath + path) : IncludesFile(path))
                included.Add(path);
            else _excludedPaths.Add(_modulePath + path);
        }
        return _includedChanges = included.ToArray();
    }

    private async Task<List<string[]>> FilteredCommandsAsync(string[] command, CancellationToken token)
    {
        if (!_pathRules.HasRules || command[0] is not ("diff" or "diff-tree" or "grep")) return [command];
        var separator = Array.IndexOf(command, "--");
        if (separator < 0) throw new InvalidOperationException("Filtered Git command requires a path separator.");
        var scopes = command[(separator + 1)..];
        string[] paths;
        if (command[0] == "grep")
        {
            var commit = command[separator - 1];
            if (!_searchPaths.TryGetValue(commit, out paths!))
            {
                var listing = await GitService.ReadPageAsync(_repository, 0, 16_000_000, token, null,
                    _parameters.GitTreeTimeoutSeconds, "ls-tree", "-r", "-z", "--name-only", "--full-tree", commit, "--");
                if (listing.ExitCode != 0 || listing.HasMore || listing.Output.Length > 0 && !listing.Output.EndsWith('\0'))
                    throw new GitException("Cannot enumerate search paths for review exclusions. " + listing.Error);
                paths = listing.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(IncludesFile).ToArray();
                _searchPaths.Add(commit, paths);
            }
        }
        else paths = await IncludedChangesAsync(token);
        var selected = paths.Where(p => scopes.Length == 0 || scopes.Any(s => p == s || p.StartsWith(s.TrimEnd('/') + "/", StringComparison.Ordinal)));
        // Literal paths are batched below Windows' command-line limit. Never turn
        // an empty selection into an unscoped Git command (which would read everything).
        var commands = new List<string[]>();
        var batch = new List<string>();
        var size = 0;
        foreach (var path in selected)
        {
            if (size + path.Length > 12000 && batch.Count > 0)
            {
                commands.Add([.. command[..(separator + 1)], .. batch]);
                batch.Clear(); size = 0;
            }
            if (path.Length > 12000) throw new GitException("Review path exceeds the supported command length.");
            batch.Add(path); size += path.Length + 3;
        }
        if (batch.Count > 0) commands.Add([.. command[..(separator + 1)], .. batch]);
        return commands;
    }

    private async Task<GitResult> ReadFilteredPageAsync(int offset, int limit, CancellationToken token,
        Action<GitCommandTrace>? trace, int timeoutSeconds, params string[] command)
    {
        var commands = await FilteredCommandsAsync(command, token);
        if (commands.Count == 1) return await GitService.ReadPageAsync(_repository, offset, limit, token, trace, timeoutSeconds, commands[0]);
        var output = new StringBuilder();
        var pageLimit = limit;
        foreach (var part in commands)
        {
            // Read only enough prefix to establish the requested global page.
            var result = await GitService.ReadPageAsync(_repository, 0, checked(offset + limit + 1), token, trace, timeoutSeconds, part);
            if (result.ExitCode != 0 && !(command[0] == "grep" && result.ExitCode == 1)) return result;
            if (result.Output.Length <= offset) { offset -= result.Output.Length; continue; }
            output.Append(result.Output.AsSpan(offset)); offset = 0;
            if (output.Length > pageLimit || result.HasMore) return new(0, output.ToString(0, Math.Min(pageLimit, output.Length)), "", true);
            limit = pageLimit - output.Length;
        }
        return new(0, output.ToString(), "");
    }

    private async Task<GitResult> CaptureFilteredSnapshotAsync(Stream snapshot, int limit, string? query,
        CancellationToken token, Action<GitCommandTrace>? trace, int timeoutSeconds, string[] command)
    {
        foreach (var part in await FilteredCommandsAsync(command, token))
        {
            var start = snapshot.Length;
            var result = await GitService.CaptureSnapshotAsync(_repository, snapshot, limit, query, token, trace, timeoutSeconds, part);
            if (result.HasMore || result.ExitCode != 0 && !(command[0] == "grep" && result.ExitCode == 1)) return result;
            limit -= (int)((snapshot.Length - start) / 2);
        }
        return new(0, "", "");
    }
}
