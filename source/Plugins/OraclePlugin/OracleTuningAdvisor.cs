using System.Globalization;
using System.Text.RegularExpressions;

namespace OraclePlugin;

/// <summary>
/// Heuristic tuning hints over an Oracle explain plan text (DBMS_XPLAN pipe
/// format, with or without A-Rows/A-Time actuals). Port of the ORTA-001..007
/// rules from the VS Code Oracle tuning advisor
/// (extensions/oracle/src/oracleTuningAdvisor.ts), adapted from structured
/// plan rows to the rendered pipe format.
/// </summary>
public static class OracleTuningAdvisor
{
    public sealed record Hint(string Id, string Title, string Summary, string Severity);

    private sealed record PlanRow(string Operation, string ObjectName, long Cardinality, long Cost, long? ActualRows);

    private const long FullScanRowThreshold = 50_000;
    private const long FullScanCriticalThreshold = 250_000;
    private const long NestedLoopWarningRows = 25_000;
    private const long NestedLoopCriticalRows = 100_000;
    private const long HighCostWarning = 10_000;
    private const long HighCostCritical = 100_000;
    private const double RowMisestimateFactor = 10;

    public static IReadOnlyList<Hint> AnalyzePlanText(string? planText, string? sql)
    {
        var hints = new List<Hint>();
        if (!string.IsNullOrWhiteSpace(sql) && Regex.IsMatch(sql, @"\bSELECT\s+\*", RegexOptions.IgnoreCase))
        {
            hints.Add(new Hint(
                "ORTA-001",
                "Avoid SELECT * in Oracle production queries",
                "Selecting all columns increases I/O, network transfer, and can prevent index-only access paths.",
                "warning"));
        }

        if (string.IsNullOrWhiteSpace(planText))
        {
            return hints;
        }

        IReadOnlyList<PlanRow> rows = ParseRows(planText);
        long rootCost = rows.Count > 0 ? rows[0].Cost : 0;

        PlanRow? fullScan = rows.FirstOrDefault(r =>
            r.Operation.Contains("TABLE ACCESS", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(r.Operation, @"\bFULL\b", RegexOptions.IgnoreCase)
            && r.Cardinality >= FullScanRowThreshold);
        if (fullScan is not null)
        {
            bool critical = fullScan.Cardinality >= FullScanCriticalThreshold;
            hints.Add(new Hint(
                "ORTA-002",
                "Full table scan on large object",
                $"TABLE ACCESS FULL on {(string.IsNullOrWhiteSpace(fullScan.ObjectName) ? "unknown" : fullScan.ObjectName)} estimates {Format(fullScan.Cardinality)} rows.",
                critical ? "critical" : "warning"));
        }

        PlanRow? nestedLoops = rows.FirstOrDefault(r =>
            r.Operation.Contains("NESTED LOOPS", StringComparison.OrdinalIgnoreCase)
            && r.Cardinality >= NestedLoopWarningRows);
        if (nestedLoops is not null)
        {
            bool critical = nestedLoops.Cardinality >= NestedLoopCriticalRows;
            hints.Add(new Hint(
                "ORTA-003",
                "Nested loops join on high cardinality",
                $"NESTED LOOPS estimates {Format(nestedLoops.Cardinality)} rows.",
                critical ? "critical" : "warning"));
        }

        if (rootCost >= HighCostWarning)
        {
            hints.Add(new Hint(
                "ORTA-004",
                "High optimizer cost",
                $"Root plan cost is {Format(rootCost)}.",
                rootCost >= HighCostCritical ? "critical" : "warning"));
        }

        PlanRow? cartesian = rows.FirstOrDefault(r =>
            r.Operation.Contains("MERGE JOIN", StringComparison.OrdinalIgnoreCase)
            && r.Operation.Contains("CARTESIAN", StringComparison.OrdinalIgnoreCase));
        if (cartesian is not null)
        {
            hints.Add(new Hint(
                "ORTA-005",
                "Cartesian join detected",
                $"MERGE JOIN CARTESIAN estimates {Format(cartesian.Cardinality)} rows.",
                "critical"));
        }

        PlanRow? misestimated = rows.FirstOrDefault(r =>
            r.ActualRows is { } actual
            && r.Cardinality > 0
            && Math.Max(actual, r.Cardinality) / (double)Math.Max(1, Math.Min(actual, r.Cardinality)) >= RowMisestimateFactor);
        if (misestimated is not null)
        {
            hints.Add(new Hint(
                "ORTA-006",
                "Row estimate diverges from actual rows",
                $"{misestimated.Operation} estimated {Format(misestimated.Cardinality)} rows but observed {Format(misestimated.ActualRows!.Value)}.",
                "warning"));
        }

        PlanRow? sortHash = rows.FirstOrDefault(r =>
            r.Operation.Contains("SORT", StringComparison.OrdinalIgnoreCase)
            || r.Operation.Contains("HASH", StringComparison.OrdinalIgnoreCase));
        if (sortHash is not null)
        {
            hints.Add(new Hint(
                "ORTA-007",
                "Sort or hash operation may consume significant memory",
                $"{sortHash.Operation} estimates {Format(sortHash.Cardinality)} rows.",
                "info"));
        }

        return hints;
    }

    private static string Format(long value)
        => value.ToString("#,##0", CultureInfo.InvariantCulture);

    private static IReadOnlyList<PlanRow> ParseRows(string planText)
    {
        var rows = new List<PlanRow>();
        Dictionary<string, int>? headerMap = null;
        foreach (string rawLine in planText.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (!line.Contains('|', StringComparison.Ordinal))
            {
                continue;
            }

            string[] cells = line.Split('|');
            if (cells.Length < 4)
            {
                continue;
            }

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

            string Cell(string header, int fallback)
            {
                int index = headerMap is not null && headerMap.TryGetValue(header, out int mapped) ? mapped : fallback;
                return index >= 0 && index < cells.Length ? cells[index].Trim() : string.Empty;
            }

            string idCell = Cell("Id", 1);
            if (!long.TryParse(idCell, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                continue; // separator or non-row line
            }

            string operation = Cell("Operation", 2);
            if (operation.Length == 0)
            {
                continue;
            }

            long cardinality = ParseLong(Cell("Rows", 4));
            long cost = ParseLong(Cell("Cost (%CPU)", headerMap?.ContainsKey("Cost (%CPU)") == true ? -1 : 6));
            string actualCell = Cell("A-Rows", -1);
            long? actualRows = long.TryParse(actualCell.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out long actual)
                ? actual
                : null;
            rows.Add(new PlanRow(operation, Cell("Name", 3), cardinality, cost, actualRows));
        }

        return rows;
    }

    private static long ParseLong(string text)
    {
        // DBMS_XPLAN abbreviates large numbers (100K, 3900K, 200M, 10G).
        string cleaned = text.Replace(",", string.Empty, StringComparison.Ordinal).Split(' ')[0].Trim();
        if (cleaned.Length == 0)
        {
            return 0;
        }

        long multiplier = cleaned[^1] switch
        {
            'K' or 'k' => 1_000L,
            'M' or 'm' => 1_000_000L,
            'G' or 'g' => 1_000_000_000L,
            'T' or 't' => 1_000_000_000_000L,
            _ => 1L,
        };
        string number = multiplier == 1L ? cleaned : cleaned[..^1];
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? (long)(value * multiplier)
            : 0;
    }
}
