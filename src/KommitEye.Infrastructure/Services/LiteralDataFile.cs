using System.Text;
using System.Text.RegularExpressions;

namespace KommitEye.Services;

// Keep real source line numbers even when thousands of literal rows collapse to one.
internal sealed class LiteralDataFile
{
    internal sealed record Block(int First, int Last, int Count);
    internal List<Block> Blocks { get; } = [];
    private readonly string[] _lines;
    internal int Length { get; }
    internal string Text { get; }
    internal string? Replacement(int line)
    {
        int lo = 0, hi = Blocks.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (line < Blocks[mid].First) hi = mid - 1;
            else if (line > Blocks[mid].Last) lo = mid + 1;
            else return _lines[line - 1];
        }
        return null;
    }

    private LiteralDataFile(string[] lines, List<Block> blocks)
    {
        _lines = lines;
        Blocks = blocks;
        Text = string.Join('\n', lines.Where(l => l != Omitted));
        Length = Text.Length + lines.Length * IntPtr.Size;
    }

    internal const string Omitted = "\0";
    internal string Range(int first, int last)
    {
        if (first > _lines.Length) throw new ArgumentException("start_line is beyond the end of the file.");
        var result = new StringBuilder();
        for (int n = first; n <= Math.Min(last, _lines.Length); n++)
        {
            if (_lines[n - 1] != Omitted) result.AppendLine($"{n}: {_lines[n - 1].TrimEnd('\r')}");
            else if (n == first) result.AppendLine($"{n}: [literal values omitted]");
        }
        return result.ToString();
    }

    // Restrict recognition to complete containers with a literal-only grammar.
    // No calls, operators, interpolated strings, preprocessor branches or comments.
    private static readonly Regex Opening = new(
        """(?m)^[ \t]*(?:(?:[\w:.<>\[\], \t]+=[ \t]*(?:\r?\n[ \t]*)?|"[^"\\\r\n]+"\s*:\s*))?(?<open>[\[{])""");
    private static readonly Regex Token = new(
        """\G\s*(?:(?<number>-?(?:0[xX][\da-fA-F]+|0[bB][01]+|\d+(?:\.\d+)?(?:[eE][+-]?\d+)?))|(?<str>"(?:\\[^\r\n]|[^"\\\r\n$])*")|(?<bool>true|false)|(?<null>null)|(?<punct>[\[\]{},:]))""");

    private static readonly Regex JsonOpening = new("""(?:"(?:\\.|[^"\\])*"\s*:\s*|^\s*)(?<open>\[)""");

    internal static LiteralDataFile? Analyze(string source, string path)
    {
        if (source.Length < GitToolSession.PageSize || source.Contains('\0') ||
            source.AsSpan().Count('\n') > 500_000) return null;
        var lines = source.Split('\n');
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".csv" or ".tsv") return AnalyzeRows(lines, extension == ".csv" ? ',' : '\t');
        // Multiline strings can embed arbitrary example source. Leave ambiguous files intact.
        if (source.Contains("\"\"\"") || source.Contains("'''") || source.Contains("R\"") ||
            source.Contains("@\"") || source.Contains('\x60')) return null;
        var opening = extension == ".json" ? JsonOpening : Opening;
        var starts = new int[lines.Length];
        for (int i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + lines[i - 1].Length + 1;
        int Line(int offset)
        {
            int index = Array.BinarySearch(starts, offset);
            return index < 0 ? ~index : index + 1;
        }
        var spans = new List<(int Start, int End, int Count)>();
        int cursor = 0;
        while (opening.Match(source, cursor) is { Success: true } m)
        {
            var start = m.Groups["open"].Index;
            cursor = start + 1;
            int position = cursor, count = 0;
            string? shape = null;
            var close = source[start] == '[' ? ']' : '}';
            while (true)
            {
                var kind = Element(source, ref position);
                if (kind == null || shape != null && kind != shape) break;
                shape = kind;
                count++;
                while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
                if (position < source.Length && source[position] == ',')
                {
                    position++;
                    while (position < source.Length && char.IsWhiteSpace(source[position])) position++;
                    if (position < source.Length && source[position] != close) continue;
                }
                if (position >= source.Length || source[position] != close ||
                    count < 128 || position - start < GitToolSession.PageSize) break;
                spans.Add((start, position, count));
                cursor = position + 1;
                break;
            }
        }
        if (spans.Count == 0) return null;
        var blocks = new List<Block>();
        // Right to left so multiple arrays on one original line retain their offsets.
        for (int i = spans.Count - 1; i >= 0; i--)
        {
            var (start, end, count) = spans[i];
            var first = Line(start);
            var last = Line(end);
            var prefix = lines[first - 1][..(start + 1 - starts[first - 1])];
            var suffix = lines[last - 1][(end - starts[last - 1])..];
            lines[first - 1] = prefix + $"/* {count} literal values omitted from review */" + (first == last ? suffix : "");
            for (int n = first + 1; n < last; n++) lines[n - 1] = Omitted;
            if (last != first) lines[last - 1] = suffix;
            blocks.Add(new(first, last, count));
        }
        blocks.Reverse();
        return new(lines, blocks);
    }

    // Keep the header/first row; ambiguous quoting, multiline fields and formulas stay visible.
    private static LiteralDataFile? AnalyzeRows(string[] lines, char separator)
    {
        int end = lines.Length - (lines[^1].Length == 0 ? 1 : 0);
        if (end < 129) return null;
        int columns = lines[0].Count(c => c == separator);
        if (columns == 0) return null;
        for (int i = 0; i < end; i++)
        {
            if (lines[i].Contains('"') || lines[i].Count(c => c == separator) != columns ||
                lines[i].Split(separator).Any(field => field.TrimStart().StartsWith('='))) return null;
        }
        lines[1] = $"[{end - 1} records omitted from review]";
        Array.Fill(lines, Omitted, 2, end - 2);
        return new(lines, [new(2, end, end - 1)]);
    }

    private static string? Element(string source, ref int position)
    {
        var token = Token.Match(source, position);
        if (!token.Success) return null;
        position = token.Index + token.Length;
        if (Scalar(token) is { } scalar) return scalar;
        if (token.Groups["punct"].Value != "{") return null;
        var shape = new StringBuilder("{");
        while (shape.Length <= 2048)
        {
            var key = Token.Match(source, position);
            if (!key.Success || !key.Groups["str"].Success) return null;
            var colon = key.NextMatch();
            if (!colon.Success || colon.Groups["punct"].Value != ":") return null;
            var value = colon.NextMatch();
            if (!value.Success || Scalar(value) is not { } kind) return null;
            shape.Append(key.Groups["str"].Value).Append(':').Append(kind).Append(',');
            var end = value.NextMatch();
            if (!end.Success) return null;
            position = end.Index + end.Length;
            if (end.Groups["punct"].Value == "}") return shape.ToString();
            if (end.Groups["punct"].Value != ",") return null;
        }
        return null;
    }

    private static string? Scalar(Match token) => token.Groups["number"].Success ? "number" :
        token.Groups["str"].Success ? "string" : token.Groups["bool"].Success ? "bool" :
        token.Groups["null"].Success ? "null" : null;
}
