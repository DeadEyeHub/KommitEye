using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace KommitEye.Services;

public sealed partial class GitToolSession
{
    private readonly Dictionary<(string Commit, string Path), LiteralDataFile> _literalFiles = [];
    private string MaskReferenceRows(string text, string commit) => MaskMatches(text, commit, ':');
    private string MaskSearchRows(string text, string commit) => MaskMatches(text, commit, '\0');

    private string MaskMatches(string text, string commit, char delimiter)
    {
        if (_literalFiles.Count == 0) return text;
        var rows = text.Split('\n');
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (!row.StartsWith(commit + ":", StringComparison.Ordinal)) continue;
            int pathEnd = row.IndexOf(':', commit.Length + 1);
            int value = pathEnd < 0 ? -1 : row.IndexOf(delimiter, pathEnd + 1);
            if (value < 0 || !int.TryParse(row.AsSpan(pathEnd + 1, value - pathEnd - 1), out var line)) continue;
            if (_literalFiles.TryGetValue((commit, row[(commit.Length + 1)..pathEnd]), out var file) &&
                file.Replacement(line) is { } replacement)
                rows[i] = row[..(value + 1)] + (replacement == LiteralDataFile.Omitted ? "[literal values omitted]" : replacement);
        }
        return string.Join('\n', rows);
    }
    private readonly HashSet<string> _foldedNotes = [];
    public IEnumerable<string> SkippedData =>
        _literalFiles.SelectMany(entry => entry.Value.Blocks.Select(block =>
            Localization.Format("{0} ({1}), lines {2}–{3}: {4} elements",
                "{0} ({1}), строки {2}–{3}: элементов {4}", entry.Key.Path,
                entry.Key.Commit == Sha ? "NEW" : "OLD", block.First, block.Last, block.Count))).Concat(_foldedNotes);

    private async Task PrepareLiteralFilesAsync(string[] fields, CancellationToken token)
    {
        var paths = fields.Where((_, i) => i % 2 == 1).ToArray();
        int retained = 0;
        foreach (var commit in new[] { _parent, Sha }.OfType<string>().Distinct())
        {
            // The complete name list above is bounded to 4000 characters.
            var listing = await GitService.ReadPageAsync(_repository, 0, 512_000, token, null,
                _parameters.GitTreeTimeoutSeconds, ["ls-tree", "-lz", "--full-tree", commit, "--", .. paths]);
            if (listing.ExitCode != 0 || listing.HasMore) continue;
            foreach (var row in listing.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = row.IndexOf('\t');
                if (tab < 0 || !row.StartsWith("100", StringComparison.Ordinal)) continue;
                var metadata = row[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (metadata.Length != 4 || !int.TryParse(metadata[3], out int size) ||
                    size is < PageSize or > 32_000_000) continue;
                var path = row[(tab + 1)..];
                var blob = await GitService.ReadPageAsync(_repository, 0, size, token, null,
                    _parameters.GitFileTimeoutSeconds, "cat-file", "blob", metadata[2]);
                if (blob.ExitCode != 0 || blob.HasMore || LiteralDataFile.Analyze(blob.Output, path) is not { } file) continue;
                if (retained + file.Length > 16_000_000) continue;
                _literalFiles[(commit, path)] = file;
                retained += file.Length;
            }
        }
    }

    private static string ReadLiteralFile(LiteralDataFile file, string sha, string commit, string path,
        string format, int offset, int? first, int? last)
    {
        if (format == "hex") return JsonSerializer.Serialize(new { status = "omitted_data", path,
            message = "Literal data was deliberately skipped. Use text or a line range to inspect surrounding code." });
        var source = first.HasValue ? file.Range(first.Value, last!.Value) : file.Text;
        if (offset > source.Length) throw new ArgumentException("Offset exceeds the condensed source.");
        var length = Math.Min(PageSize, source.Length - offset);
        if (length > 0 && char.IsHighSurrogate(source[offset + length - 1])) length--;
        return JsonSerializer.Serialize(new { status = "ok", condensed = true, reviewed_sha = sha, commit,
            side = commit == sha ? "NEW" : "OLD", offset, next_offset = offset + length < source.Length ? (int?)(offset + length) : null,
            content = source.Substring(offset, length) });
    }

    // Apply the same source coordinates to the real Git patch and to subsequent tool reads.
    // The raw reader can deliver a single source line in multiple pieces.
    private async IAsyncEnumerable<(string Patch, bool Last)> ReadPatchAsync(string path,
        [EnumeratorCancellation] CancellationToken token)
    {
        var raw = ReadRawPatchAsync(path, token);
        var old = _parent == null ? null : _literalFiles.GetValueOrDefault((_parent, path));
        var current = _literalFiles.GetValueOrDefault((Sha, path));
        if (old == null && current == null)
        {
            await foreach (var piece in raw) yield return piece;
            yield break;
        }
        var output = new StringBuilder();
        string? pending = null;
        int oldLine = 0, newLine = 0;
        bool beginning = true, masked = false, gap = false;
        char marker = '\0';
        await foreach (var (patch, last) in raw)
        {
            for (int i = 0; i < patch.Length;)
            {
                int lf = patch.IndexOf('\n', i);
                int end = lf >= 0 ? lf + 1 : patch.Length;
                if (beginning)
                {
                    marker = patch[i];
                    if (marker == '@' && HunkHeader.Match(patch[i..end]) is { Success: true } h)
                    {
                        oldLine = int.Parse(h.Groups[1].Value);
                        newLine = int.Parse(h.Groups[2].Value);
                        gap = false;
                    }
                    var replacement = marker switch {
                        '-' => old?.Replacement(oldLine), '+' => current?.Replacement(newLine),
                        ' ' => current?.Replacement(newLine) ?? old?.Replacement(oldLine), _ => null
                    };
                    masked = replacement != null;
                    if (replacement == LiteralDataFile.Omitted)
                    {
                        if (!gap) output.Append(marker).Append("[literal values omitted]\n");
                        gap = true;
                    }
                    else
                    {
                        if (gap) output.Append($"@@ -{oldLine} +{newLine} @@\n");
                        gap = false;
                        if (masked) output.Append(marker).Append(replacement).Append('\n');
                    }
                }
                if (!masked) output.Append(patch, i, end - i);
                beginning = lf >= 0;
                if (beginning && oldLine + newLine > 0)
                {
                    if (marker is '-' or ' ') oldLine++;
                    if (marker is '+' or ' ') newLine++;
                }
                i = end;
            }
            if (!last && output.Length >= PacketSize)
            {
                if (pending != null) yield return (pending, false);
                pending = output.ToString();
                output.Clear();
            }
            if (last)
            {
                if (pending != null) yield return (pending, output.Length == 0);
                if (output.Length > 0) yield return (output.ToString(), true);
            }
        }
    }
}
