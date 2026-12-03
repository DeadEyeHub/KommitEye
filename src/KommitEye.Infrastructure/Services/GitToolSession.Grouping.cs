using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KommitEye.Services;

public sealed partial class GitToolSession
{
    private static readonly Regex CallName = new(@"\b([A-Za-z_]\w*)\s*\(");
    private static readonly Regex DefinitionName = new(@"\b([A-Za-z_]\w*)\s*\([^()\n]*\)\s*(?:const\s*)?\{");

    private sealed record SmallChange(ReviewPacket Packet, HashSet<string> Symbols, string[] Definitions);

    private static SmallChange? DescribeSmallChange(ReviewPacket packet)
    {
        var patch = packet.Patch;
        if (patch.Length > PacketSize / 2 || !patch.Contains("@@ ") ||
            patch.Contains("[continued") || patch.Contains("[structural check:")) return null;

        static IEnumerable<string> Names(Regex pattern, string text) => pattern.Matches(text)
            .Select(m => m.Groups[1].Value)
            .Where(s => s is not ("if" or "while" or "switch" or "for" or "return" or "sizeof" or "catch"));

        var symbols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in patch.Split('\n'))
            if (row.StartsWith('+') || row.StartsWith('-')) symbols.UnionWith(Names(CallName, row));
        var definitions = Names(DefinitionName, patch).Distinct(StringComparer.Ordinal).ToArray();
        symbols.UnionWith(definitions);
        return new(packet, symbols, definitions);
    }

    private static List<ReviewPacket> GroupSmallChanges(List<ReviewPacket> packets)
    {
        var changes = packets.Select(DescribeSmallChange).ToArray();
        // Only attach a definition when it identifies a single changed fragment in this plan.
        var definitions = changes.OfType<SmallChange>()
            .SelectMany(c => c.Definitions.Select(name => (name, c.Packet)))
            .ToLookup(pair => pair.name, pair => pair.Packet, StringComparer.Ordinal);
        var result = new List<ReviewPacket>();
        var group = new List<SmallChange>();
        ReviewPacket? pending = null;
        void Flush()
        {
            if (pending != null) result.Add(pending);
            group.Clear();
            pending = null;
        }

        for (var i = 0; i < packets.Count; i++)
        {
            if (changes[i] is not { } change)
            {
                Flush();
                result.Add(packets[i]);
                continue;
            }
            if (group.Count > 0 && !group.Any(c => c.Symbols.Overlaps(change.Symbols) ||
                    System.IO.Path.GetDirectoryName(c.Packet.Path) == System.IO.Path.GetDirectoryName(change.Packet.Path)))
                Flush();
            group.Add(change);
            var combined = Combine(group, definitions);
            if (group.Count > 1 && combined.Patch.Length + combined.References.Length +
                (combined.RelatedPatch?.Length ?? 0) > PacketSize)
            {
                group.RemoveAt(group.Count - 1);
                Flush();
                group.Add(change);
                combined = Combine(group, definitions);
            }
            pending = combined;
        }
        Flush();
        return result;
    }

    private static ReviewPacket Combine(List<SmallChange> group, ILookup<string, ReviewPacket> definitions)
    {
        static string Labeled(ReviewPacket packet) => $"File {JsonSerializer.Serialize(packet.Path)}\n{packet.Patch}";
        var first = group[0].Packet;
        var combined = first;
        if (group.Count > 1)
        {
            var paths = group.Select(c => c.Packet.Path).Distinct(StringComparer.Ordinal).ToArray();
            var patch = string.Join("\n", group.Select(c => Labeled(c.Packet)));
            var references = string.Join('\n', group.SelectMany(c => c.Packet.References.Split('\n',
                StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal));
            combined = new(first.Path, patch, references) { Paths = paths };
        }
        var related = new StringBuilder();
        foreach (var name in group.SelectMany(c => c.Symbols).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var matches = definitions[name];
            if (matches.Count() != 1) continue;
            var owner = matches.First();
            if (group.Any(c => ReferenceEquals(c.Packet, owner))) continue;
            var excerpt = Labeled(owner);
            // Reserve room for short definitions while packing callers into a batch.
            if (related.Length + excerpt.Length + 2 <= PacketSize / 4 &&
                (group.Count > 1 || combined.Patch.Length + combined.References.Length + related.Length + excerpt.Length + 2 <= PacketSize))
                related.AppendLine(excerpt);
        }
        return related.Length == 0 ? combined : combined with { RelatedPatch = related.ToString() };
    }
}
