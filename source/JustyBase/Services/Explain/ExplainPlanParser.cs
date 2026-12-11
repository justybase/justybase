using System.Text.RegularExpressions;

namespace JustyBase.Services.Explain;

/// <summary>One node of a parsed EXPLAIN plan tree.</summary>
public sealed record ExplainPlanNode(
    string Name,
    string Detail,
    IReadOnlyList<ExplainPlanNode> Children)
{
    /// <summary>Single-line display text for tree rows.</summary>
    public string DisplayText => string.IsNullOrWhiteSpace(Detail) ? Name : $"{Name} ({Detail})";
}

/// <summary>
/// Parses textual EXPLAIN output into a node tree. PostgreSQL style plans
/// (nested <c>-&gt;</c> arrows, continuation lines such as <c>Filter:</c>) are
/// recognized by their arrows; other engines' indented plans (Netezza) fall
/// back to indentation ranks. Planning/execution time footer lines become
/// summary lines instead of nodes.
/// </summary>
public static class ExplainPlanParser
{
    private static readonly string[] ContinuationPrefixes =
    [
        "Filter:", "Rows Removed by Filter:", "Heap Blocks:", "Sort Key:", "Group Key:",
        "Index Cond:", "Recheck Cond:", "Join Filter:", "Hash Cond:", "Merge Cond:",
        "Storage:", "Buffers:", "Memory:", "I/O Timings", "Worker", "Subquery Scan",
        "InitPlan", "CTE", "Planning Time", "Execution Time", "JIT:"
    ];

    private sealed class NodeBuilder
    {
        public required string Name { get; init; }

        public List<string> DetailParts { get; } = [];

        public List<NodeBuilder> Children { get; } = [];
    }

    public static (IReadOnlyList<ExplainPlanNode> Roots, bool HasStructure, IReadOnlyList<string> SummaryLines) Parse(
        IEnumerable<string>? lines)
    {
        if (lines is null)
        {
            return ([], false, []);
        }

        var materialized = lines
            .Select(static line => (line ?? string.Empty).Replace("\t", "  ", StringComparison.Ordinal))
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .ToArray();

        if (materialized.Length == 0)
        {
            return ([], false, []);
        }

        if (IsOraclePipePlan(materialized))
        {
            return ParseOraclePipePlan(materialized);
        }

        bool anyArrow = materialized.Any(static line => line.TrimStart().StartsWith("->", StringComparison.Ordinal));
        var summary = new List<string>();
        var roots = new List<NodeBuilder>();
        var stack = new List<NodeBuilder>();

        if (anyArrow)
        {
            // PostgreSQL encodes nesting primarily by indentation (2, 8, 14, …
            // spaces before "->"); cumulative "-> ->" prefixes appear on some
            // outputs for deeper levels. Rank distinct arrow indents so both
            // shapes map to the same depths.
            var arrowIndentRank = materialized
                .Select(static line => (Indent: CountLeadingSpaces(line), Trimmed: line.TrimStart()))
                .Where(static x => x.Trimmed.StartsWith("->", StringComparison.Ordinal))
                .Select(static x => x.Indent)
                .Distinct()
                .OrderBy(static i => i)
                .Select((indent, rank) => (indent, rank))
                .ToDictionary(static x => x.indent, static x => x.rank + 1);

            foreach (string line in materialized)
            {
                int indent = CountLeadingSpaces(line);
                string content = line[indent..];
                int arrows = 0;
                while (content.StartsWith("->", StringComparison.Ordinal))
                {
                    arrows++;
                    content = content[2..].TrimStart();
                }

                if (IsSummaryLine(content, summary))
                {
                    continue;
                }

                if (arrows == 0 && indent > 0)
                {
                    AppendContinuation(stack, content);
                    continue;
                }

                int depth = arrows > 1
                    ? arrows
                    : arrows == 1 && arrowIndentRank.TryGetValue(indent, out int ranked)
                        ? ranked
                        : arrows;
                AddNode(roots, stack, content, depth);
            }
        }
        else
        {
            var indents = materialized
                .Where(line => !IsContinuationLine(line.TrimStart()))
                .Select(CountLeadingSpaces)
                .Distinct()
                .OrderBy(static i => i)
                .ToArray();
            var rankByIndent = indents
                .Select((indent, rank) => (indent, rank))
                .ToDictionary(static x => x.indent, static x => x.rank);

            foreach (string line in materialized)
            {
                string content = line.TrimStart();
                if (IsSummaryLine(content, summary))
                {
                    continue;
                }

                if (IsContinuationLine(content) && stack.Count > 0)
                {
                    AppendContinuation(stack, content);
                    continue;
                }

                int depth = rankByIndent.TryGetValue(CountLeadingSpaces(line), out int rank) ? rank : 0;
                AddNode(roots, stack, content, depth);
            }
        }

        IReadOnlyList<ExplainPlanNode> builtRoots = roots.Select(Build).ToArray();
        return (builtRoots, anyArrow || builtRoots.Any(static r => r.Children.Count > 0), summary);
    }

    // ====== Oracle DBMS_XPLAN pipe format ======
    // Rows look like: |   1 |  TABLE ACCESS FULL          | EMPLOYEES |  123 |  456 |    7 (54) | 00:00:01 |
    // Nesting is encoded as leading spaces inside the Operation cell; the
    // header row maps the remaining cells (Name/Rows/Bytes/Cost/Time and the
    // optional A-Rows/A-Time actuals from EXPLAIN ANALYZE renderings).

    private static readonly Regex OraclePipeRow = new(@"^\|\s*\d+\s*\|", RegexOptions.Compiled);

    private static bool IsOraclePipePlan(string[] lines)
        => lines.Any(line =>
            OraclePipeRow.IsMatch(line.TrimStart())
            || line.Contains("| Operation", StringComparison.OrdinalIgnoreCase));

    private static (IReadOnlyList<ExplainPlanNode> Roots, bool HasStructure, IReadOnlyList<string> SummaryLines) ParseOraclePipePlan(
        string[] materialized)
    {
        var summary = new List<string>();
        var roots = new List<NodeBuilder>();
        var stack = new List<NodeBuilder>();
        Dictionary<string, int>? headerMap = null;
        var rows = new List<(string OperationCell, string[] Cells, Dictionary<string, int>? Header)>();

        string Cell(string[] cells, Dictionary<string, int>? map, string header, int fallback)
        {
            int index = map is not null && map.TryGetValue(header, out int mapped) ? mapped : fallback;
            return index >= 0 && index < cells.Length ? cells[index].Trim() : string.Empty;
        }

        foreach (string line in materialized)
        {
            string trimmed = line.Trim();
            bool isSeparator = trimmed.Length > 0 && trimmed.All(c => c is '-' or '|' or ' ');
            if (isSeparator)
            {
                continue;
            }

            if (!trimmed.StartsWith('|', StringComparison.Ordinal))
            {
                if (trimmed.StartsWith("Plan hash value", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Note", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Predicate Information", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("Tuning hint", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(trimmed, @"^\d+\s+-\s"))
                {
                    summary.Add(trimmed);
                }
                else if (stack.Count > 0)
                {
                    AppendContinuation(stack, trimmed);
                }
                else
                {
                    summary.Add(trimmed);
                }

                continue;
            }

            string[] cells = line.Split('|');
            if (headerMap is null && cells.Any(c => c.Trim().Equals("Operation", StringComparison.OrdinalIgnoreCase)))
            {
                headerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < cells.Length; i++)
                {
                    string header = cells[i].Trim();
                    if (header.Length > 0)
                    {
                        headerMap[header] = i;
                    }
                }

                continue;
            }

            string idCell = Cell(cells, headerMap, "Id", 1);
            if (!int.TryParse(idCell, out _))
            {
                continue;
            }

            int operationIndex = headerMap is not null && headerMap.TryGetValue("Operation", out int mappedOperation)
                ? mappedOperation
                : 2;
            string operationCell = operationIndex >= 0 && operationIndex < cells.Length ? cells[operationIndex] : string.Empty;
            if (operationCell.Trim().Length == 0)
            {
                continue;
            }

            rows.Add((operationCell, cells, headerMap));
        }

        var indentRank = rows
            .Select(r => CountLeadingSpaces(r.OperationCell))
            .Distinct()
            .OrderBy(static i => i)
            .Select((indent, rank) => (indent, rank))
            .ToDictionary(static x => x.indent, static x => x.rank);

        foreach ((string operationCell, string[] cells, Dictionary<string, int>? map) in rows)
        {
            int depth = indentRank.TryGetValue(CountLeadingSpaces(operationCell), out int rank) ? rank : 0;
            AddNode(roots, stack, operationCell.Trim(), depth);
            if (stack.Count == 0)
            {
                continue;
            }

            NodeBuilder node = stack[^1];
            void AddDetail(string label, string value)
            {
                if (value.Length > 0)
                {
                    node.DetailParts.Add($"{label}={value}");
                }
            }

            AddDetail("Object", Cell(cells, map, "Name", 3));
            AddDetail("Rows", Cell(cells, map, "Rows", 4));
            AddDetail("Bytes", Cell(cells, map, "Bytes", 5));
            AddDetail("Cost", Cell(cells, map, "Cost (%CPU)", 6));
            AddDetail("Time", Cell(cells, map, "Time", 7));
            AddDetail("A-Rows", Cell(cells, map, "A-Rows", 8));
            AddDetail("A-Time", Cell(cells, map, "A-Time (ms)", 9));
        }

        IReadOnlyList<ExplainPlanNode> builtRoots = roots.Select(Build).ToArray();
        return (builtRoots, builtRoots.Count > 0, summary);
    }

    private static bool IsSummaryLine(string content, List<string> summary)
    {
        if (content.StartsWith("Planning Time", StringComparison.OrdinalIgnoreCase)
            || content.StartsWith("Execution Time", StringComparison.OrdinalIgnoreCase)
            || content.StartsWith("JIT:", StringComparison.OrdinalIgnoreCase))
        {
            summary.Add(content);
            return true;
        }

        return false;
    }

    private static bool IsContinuationLine(string trimmedContent)
        => ContinuationPrefixes.Any(prefix => trimmedContent.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static void AppendContinuation(List<NodeBuilder> stack, string content)
    {
        if (stack.Count == 0)
        {
            return;
        }

        stack[^1].DetailParts.Add(content);
    }

    private static void AddNode(List<NodeBuilder> roots, List<NodeBuilder> stack, string content, int depth)
    {
        (string name, string detail) = SplitNameDetail(content);
        var node = new NodeBuilder { Name = name };
        if (!string.IsNullOrWhiteSpace(detail))
        {
            node.DetailParts.Add(detail);
        }

        depth = Math.Max(0, depth);
        if (depth == 0)
        {
            roots.Add(node);
            stack.Clear();
            stack.Add(node);
            return;
        }

        while (stack.Count > depth)
        {
            stack.RemoveAt(stack.Count - 1);
        }

        if (stack.Count == 0)
        {
            roots.Add(node);
        }
        else
        {
            stack[^1].Children.Add(node);
        }

        stack.Add(node);
    }

    private static (string Name, string Detail) SplitNameDetail(string content)
    {
        int open = content.IndexOf(" (", StringComparison.Ordinal);
        if (open > 0 && content.EndsWith(')'))
        {
            return (content[..open].Trim(), content[(open + 2)..^1].Trim());
        }

        return (content.Trim(), string.Empty);
    }

    private static ExplainPlanNode Build(NodeBuilder builder)
        => new(
            builder.Name,
            string.Join("; ", builder.DetailParts),
            builder.Children.Select(Build).ToArray());

    private static int CountLeadingSpaces(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }
}
