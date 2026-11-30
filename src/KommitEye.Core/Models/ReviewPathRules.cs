using System.Text;
using System.Text.RegularExpressions;

namespace KommitEye.Models;

// Ordered, repository-relative rules. These are deliberately not Git pathspecs.
public sealed class ReviewPathRules
{
    private sealed record Rule(bool Include, Regex Pattern, string Prefix, bool Anywhere, bool Directory);
    private readonly List<Rule> _rules = [];
    public string Text { get; }
    public bool HasRules => _rules.Count > 0;

    public ReviewPathRules(string? text)
    {
        Text = (text ?? "").Replace("\r\n", "\n").Trim();
        if (Text.Length > 65536) throw new ArgumentException("Review exclusions are limited to 65536 characters.");
        var number = 0;
        foreach (var raw in Text.Split('\n'))
        {
            number++;
            var pattern = raw.Trim().Replace('\\', '/');
            if (pattern.Length == 0 || pattern.StartsWith('#')) continue;
            var include = pattern.StartsWith('!');
            if (include) pattern = pattern[1..];
            var rooted = pattern.StartsWith('/');
            pattern = pattern.TrimStart('/');
            var directory = pattern.EndsWith('/');
            pattern = pattern.TrimEnd('/');
            if (_rules.Count >= 256 || pattern.Length is 0 or > 2048 || pattern.Any(char.IsControl) ||
                pattern.Contains(':') || pattern.Split('/').Any(p => p is "" or "." or ".."))
                throw new ArgumentException($"Invalid review exclusion on line {number}. Use a relative path, folder/, *.extension or !path (up to 256 rules).");

            var slash = pattern.LastIndexOf('/');
            var expression = new StringBuilder(rooted || slash >= 0 || directory ? "^" : "(?:^|/)");
            for (var i = 0; i < pattern.Length; i++)
            {
                var ch = pattern[i];
                // A folder plus filename mask applies throughout that folder's subtree.
                if (i == slash + 1 && slash >= 0 && pattern[(slash + 1)..].IndexOfAny(['*', '?']) >= 0)
                    expression.Append("(?:.*/)?");
                if (ch == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/') { expression.Append("(?:.*/)?"); i++; }
                    else expression.Append(".*");
                }
                else expression.Append(ch switch { '*' => "[^/]*", '?' => "[^/]", _ => Regex.Escape(ch.ToString()) });
            }
            expression.Append(directory ? "/.*$" : "$");
            var wildcard = pattern.IndexOfAny(['*', '?']);
            _rules.Add(new(include, new Regex(expression.ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking),
                wildcard < 0 ? pattern : pattern[..wildcard], !rooted && slash < 0 && !directory, directory));
        }
    }

    public bool Includes(string path)
    {
        var included = true;
        foreach (var rule in _rules)
            if (rule.Pattern.IsMatch(path)) included = rule.Include;
        return included;
    }

    // A later include can name a descendant. Keep traversing in that case, even if
    // the directory itself is excluded; individual child paths still use Includes.
    public bool MayIncludeDirectory(string path)
    {
        var prefix = path + "/";
        var included = Includes(prefix);
        foreach (var rule in _rules)
        {
            if (rule.Directory && rule.Pattern.IsMatch(prefix)) included = rule.Include;
            else if (rule.Include && (rule.Anywhere || rule.Prefix.StartsWith(prefix, StringComparison.Ordinal) ||
                prefix.StartsWith(rule.Prefix, StringComparison.Ordinal))) included = true;
        }
        return included;
    }
}
