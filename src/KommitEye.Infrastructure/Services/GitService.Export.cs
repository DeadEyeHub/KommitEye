using System.Diagnostics;
using System.Text;

namespace KommitEye.Services;

public sealed partial class GitService
{
    public async Task WriteCommitDiffAsync(string repository, string sha, Stream destination, CancellationToken cancellationToken)
    {
        if (sha.Length != 40 || !sha.All(Uri.IsHexDigit)) throw new ArgumentException("A full commit SHA is required.");
        var raw = await ReadPageAsync(repository, 0, 2_000_000, cancellationToken, "cat-file", "commit", sha);
        var headerEnd = raw.Output.IndexOf("\n\n", StringComparison.Ordinal);
        if (raw.ExitCode != 0 || headerEnd < 0) throw new GitException("Cannot read commit parents for diff export.");
        var parent = raw.Output[..headerEnd].Split('\n').FirstOrDefault(line => line.StartsWith("parent ", StringComparison.Ordinal))?[7..];
        string[] options = ["--patch", "--binary", "--full-index", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames",
            "--ignore-submodules=none", "--submodule=short", "--src-prefix=a/", "--dst-prefix=b/", "--no-relative"];
        string[] arguments = parent is null
            ? ["diff-tree", "--root", "--no-commit-id", "-r", .. options, sha, "--"]
            : ["diff", .. options, parent, sha, "--"];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = CreateStartInfo(repository, null, arguments, localRead: true) };
        if (!process.Start()) throw new GitException("Could not start Git for diff export.");
        using var registration = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var error = new StringBuilder();
        async Task DrainError()
        {
            var buffer = new char[4096]; int count;
            while ((count = await process.StandardError.ReadAsync(buffer.AsMemory(), token)) > 0)
            {
                error.Append(buffer, 0, count);
                if (error.Length > 16384) error.Remove(0, error.Length - 16384);
            }
        }
        try
        {
            // Copy raw bytes: no text decoding, model-context limit or UI-tail limit.
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(destination, token), DrainError(), process.WaitForExitAsync(token));
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new GitException("Diff export failed: " + SanitizeDiagnostic(error.ToString()));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new GitException("Diff export timed out after 120 seconds."); }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
    }
}
