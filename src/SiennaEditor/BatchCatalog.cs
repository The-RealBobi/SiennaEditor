using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CFGBINManager;

namespace SiennaEditor;

internal static class BatchCatalog
{
    // StructureCatalog.ToText emits one declaration per line and uses JSON-compatible quoting.
    private static readonly Regex Token = new(
        """ "(?:[^"\\]|\\.)*"|[^\s,;{}"]+ """.Trim(), RegexOptions.NonBacktracking);

    internal static string Compact(StructureCatalog catalog, IReadOnlyList<(CfgDocument Document, string Text)> files,
        CancellationToken token)
    {
        string full = catalog.ToText();
        try
        {
            string text = SelectDeclarations(catalog.ProfileName, full, files);
            if (text.Length >= full.Length) return full;
            var root = StructureCatalog.Parse(text);
            var reduced = catalog.ProfileName is { } profile ? root.ForProfile(profile) : root;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var original = CfgTextCodec.Read(file.Text, catalog);
                var compact = CfgTextCodec.Read(file.Text, reduced);
                if (CfgTextCodec.WriteReadable(original) != CfgTextCodec.WriteReadable(compact) ||
                    !Hierarchy(original).SequenceEqual(Hierarchy(compact)) ||
                    !BinCodec.Write(original).AsSpan().SequenceEqual(BinCodec.Write(compact)))
                    return full;
            }
            return text;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException
            or KeyNotFoundException or JsonException or OverflowException)
        {
            Trace.WriteLine(error);
            return full;
        }
    }

    private static string SelectDeclarations(string? profile, string full, IReadOnlyList<(CfgDocument Document, string Text)> files)
    {
        var t2b = new HashSet<string>(StringComparer.Ordinal);
        var rdbnp = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (document, _) in files)
        {
            if (document.Format == BinaryFormat.T2b)
                t2b.UnionWith(document.Rows.Select(row => row.Name));
            else
            {
                rdbnp.UnionWith(document.Types.Select(type => type.Name));
                foreach (var list in document.Lists)
                {
                    rdbnp.Add(list.Name);
                    rdbnp.UnionWith(list.Rows.Select(row => row.Name));
                }
            }
        }

        bool inProfile = profile is null;
        bool? keepEntry = null;
        var output = new StringBuilder();
        using var reader = new StringReader(full);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            if (line == "}")
            {
                if (inProfile) output.AppendLine(line);
                inProfile = false;
                continue;
            }
            if (line.StartsWith("GAME ", StringComparison.Ordinal))
            {
                inProfile = Words(line) is ["GAME", var name] && name == profile;
                if (inProfile) output.AppendLine(line);
                continue;
            }
            if (!inProfile) continue;
            if (keepEntry is bool keep)
            {
                if (keep) output.AppendLine(line);
                if (line.Trim() == "}") keepEntry = null;
                continue;
            }

            string[] words = Words(line);
            if (words is ["T2B" or "RDBNP", var entry, ..] && line.EndsWith('{'))
            {
                keepEntry = IsUsed(words[0], entry);
                if (keepEntry == true) output.AppendLine(line);
                continue;
            }

            bool include = words switch
            {
                ["STRUCTURE_VERSION", ..] => true,
                ["T2B" or "RDBNP", ..] => throw new InvalidDataException("A catalog entry is missing its declaration block."),
                ["ENTRY", var format, var name, var alias] => IsUsed(format, name) || IsUsed(format, alias),
                ["FIELD" or "LABEL" or "RANGE" or "ROW_INDEX", var format, var owner, ..] => IsUsed(format, owner),
                ["COUNT", var format, var parent, _, _, var end] => IsUsed(format, parent) || IsUsed(format, end),
                ["CHILD", var format, var parent, var child] => IsUsed(format, parent) || IsUsed(format, child),
                ["REFERENCE" or "INDEX_KEY" or "LAYOUT_FIELD", var owner, ..] => rdbnp.Contains(owner),
                _ => throw new InvalidDataException("An unexpected declaration prevents catalog reduction.")
            };
            if (include) output.AppendLine(line);
        }
        return output.ToString();

        bool IsUsed(string format, string name) => (format == "T2B" ? t2b : rdbnp).Contains(name);
    }

    private static string[] Words(string line) => Token.Matches(line)
        .Select(match => match.Value[0] == '"' ? JsonSerializer.Deserialize<string>(match.Value)! : match.Value).ToArray();

    private static IEnumerable<(int Depth, string? List, int Row)> Hierarchy(CfgDocument document)
    {
        var pending = new Stack<(CfgRecordNode Node, int Depth)>(document.GetRecordTree().Reverse().Select(node => (node, 0)));
        while (pending.TryPop(out var item))
        {
            yield return (item.Depth, item.Node.ListName, item.Node.RowIndex);
            foreach (var node in item.Node.Children.Reverse()) pending.Push((node, item.Depth + 1));
        }
    }
}
