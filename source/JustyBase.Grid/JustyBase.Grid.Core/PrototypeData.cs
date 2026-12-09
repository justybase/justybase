using System.Globalization;

namespace JustyBase.GridEngine;

public enum RowKind
{
    Group,
    Leaf,
}

public enum GroupMode
{
    City,
    Department,
    Status,
    None,
}

public enum SortKey
{
    Name,
    City,
    Department,
    Status,
    Age,
    Salary,
    HireDate,
    IsActive,
}

public enum ColumnAggregate
{
    None,
    Sum,
    Count,
    Average,
    Min,
    Max,
    Distinct,
}

public sealed class Person
{
    public required string Name { get; init; }

    public required string City { get; init; }

    public required string Department { get; init; }

    public required string Status { get; init; }

    public int Age { get; init; }

    public decimal Salary { get; init; }

    public DateTime HireDate { get; init; }

    public bool IsActive { get; init; }

    public string? Notes { get; init; }
}

public sealed class GridRow
{
    public RowKind Kind { get; init; }

    public string GroupKey { get; init; } = "";

    public string Glyph { get; init; } = "";

    public string Label { get; init; } = "";

    public string Name { get; init; } = "";

    public string City { get; init; } = "";

    public string Department { get; init; } = "";

    public string Status { get; init; } = "";

    public int Age { get; init; }

    public decimal Salary { get; init; }

    public string AgeText { get; init; } = "";

    public string SalaryText { get; init; } = "";

    public DateTime HireDate { get; init; }

    public bool IsActive { get; init; }

    public string? Notes { get; init; }

    public int Count { get; init; }

    public bool IsExpanded { get; init; }

    public bool IsGroup => Kind == RowKind.Group;
}

public sealed record GridBuildResult(List<GridRow> Rows, int FilteredCount, IReadOnlyList<Person> FilteredPeople);

public static class DemoData
{
    private static readonly string[] Cities =
    [
        "Warsaw", "Krakow", "Gdansk", "Wroclaw", "Poznan", "Lodz", "Szczecin", "Katowice",
    ];

    private static readonly string[] Statuses =
    [
        "Active", "Pending", "Closed", "Blocked", "Review",
    ];

    public static List<Person> Create(int count, int departmentCount)
    {
        var departments = Math.Max(1, departmentCount);
        var people = new List<Person>(count);

        for (var i = 0; i < count; i++)
        {
            people.Add(new Person
            {
                Name = $"Person {i:D6}",
                City = Cities[i % Cities.Length],
                Department = $"Dept {i % departments:D4}",
                Status = Statuses[i % Statuses.Length],
                Age = 20 + (i % 50),
                Salary = 3000m + (i % 97) * 137.5m,
                HireDate = new DateTime(2015, 1, 1).AddDays(i % 3_600),
                IsActive = i % 5 != 0,
                Notes = i % 10 == 0 ? null : $"note {i % 97:D2}",
            });
        }

        return people;
    }
}

public static class RowBuilder
{
    public static GridBuildResult Build(
        IReadOnlyList<Person> people,
        GroupMode groupMode,
        SortKey sortKey,
        bool descending,
        string search,
        IReadOnlyDictionary<string, bool> expansion,
        IReadOnlyDictionary<string, HashSet<string>>? columnFilters = null)
    {
        var filtered = FilterByColumns(FilterBySearch(people, search), columnFilters);

        if (groupMode == GroupMode.None)
        {
            var leaves = Sort(filtered.Select(ToLeaf), sortKey, descending).ToList();
            return new GridBuildResult(leaves, filtered.Count, filtered);
        }

        var groups = new List<(string Key, List<Person> Items)>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var person in filtered)
        {
            var key = GetGroupKey(person, groupMode);
            if (!index.TryGetValue(key, out var groupIndex))
            {
                groupIndex = groups.Count;
                index.Add(key, groupIndex);
                groups.Add((key, []));
            }

            groups[groupIndex].Items.Add(person);
        }

        var groupedSortKey = groupMode switch
        {
            GroupMode.City => SortKey.City,
            GroupMode.Department => SortKey.Department,
            GroupMode.Status => SortKey.Status,
            _ => SortKey.Name,
        };

        var orderedGroups = sortKey == groupedSortKey && descending
            ? groups.OrderByDescending(static group => group.Key, StringComparer.Ordinal)
            : groups.OrderBy(static group => group.Key, StringComparer.Ordinal);

        var rows = new List<GridRow>(filtered.Count + groups.Count);
        var defaultExpanded = groups.Count <= 60;

        foreach (var (key, items) in orderedGroups)
        {
            var expanded = expansion.TryGetValue(key, out var value) ? value : defaultExpanded;
            var glyph = expanded ? "\u25BC" : "\u25B6";
            var totalSalary = items.Sum(static person => person.Salary);
            var averageAge = items.Average(static person => person.Age);

            rows.Add(new GridRow
            {
                Kind = RowKind.Group,
                GroupKey = key,
                Glyph = glyph,
                Label = $"{GetGroupColumnName(groupMode)} = {key} ({items.Count:N0})",
                AgeText = $"avg {averageAge:N1}",
                SalaryText = $"sum {totalSalary:N2}",
                Count = items.Count,
                IsExpanded = expanded,
            });

            if (!expanded)
            {
                continue;
            }

            foreach (var row in Sort(items.Select(ToLeaf), sortKey, descending))
            {
                rows.Add(row);
            }
        }

        return new GridBuildResult(rows, filtered.Count, filtered);
    }

    private static IReadOnlyList<Person> FilterBySearch(
        IReadOnlyList<Person> people,
        string search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return people;
        }

        return people
            .Where(person =>
                person.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                person.City.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                person.Department.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                person.Status.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static IReadOnlyList<Person> FilterByColumns(
        IReadOnlyList<Person> people,
        IReadOnlyDictionary<string, HashSet<string>>? columnFilters)
    {
        if (columnFilters is not { Count: > 0 })
        {
            return people;
        }

        return people
            .Where(person => MatchesColumnFilters(person, columnFilters))
            .ToList();
    }

    private static string GetGroupKey(Person person, GroupMode groupMode) => groupMode switch
    {
        GroupMode.City => person.City,
        GroupMode.Department => person.Department,
        GroupMode.Status => person.Status,
        _ => "",
    };

    private static string GetGroupColumnName(GroupMode groupMode) => groupMode switch
    {
        GroupMode.City => "CITY",
        GroupMode.Department => "DEPT",
        GroupMode.Status => "STATUS",
        _ => "ROW",
    };

    public static Dictionary<string, int> CountDistinctValues(
        IEnumerable<Person> people,
        string key)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var person in people)
        {
            var text = GetColumnText(person, key);
            counts[text] = counts.GetValueOrDefault(text) + 1;
        }

        return counts;
    }

    public static string GetColumnText(Person person, string key) => key switch
    {
        "City" => person.City,
        "Status" => person.Status,
        "Department" => person.Department,
        "Age" => person.Age.ToString("N0", CultureInfo.CurrentCulture),
        "Salary" => person.Salary.ToString("N2", CultureInfo.CurrentCulture),
        "HireDate" => person.HireDate.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
        "IsActive" => person.IsActive ? "✓ true" : "✗ false",
        "Notes" => person.Notes ?? "NULL",
        _ => string.Empty,
    };

    private static bool MatchesColumnFilters(
        Person person,
        IReadOnlyDictionary<string, HashSet<string>> filters)
    {
        foreach (var (key, values) in filters)
        {
            if (values.Count > 0 && !values.Contains(GetColumnText(person, key)))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<GridRow> Sort(
        IEnumerable<GridRow> rows,
        SortKey sortKey,
        bool descending) =>
        sortKey switch
        {
            SortKey.Name => OrderByText(rows, static row => row.Name, descending),
            SortKey.City => OrderByText(rows, static row => row.City, descending),
            SortKey.Department => OrderByText(rows, static row => row.Department, descending),
            SortKey.Status => OrderByText(rows, static row => row.Status, descending),
            SortKey.Age => descending
                ? rows.OrderByDescending(static row => row.Age)
                : rows.OrderBy(static row => row.Age),
            SortKey.Salary => descending
                ? rows.OrderByDescending(static row => row.Salary)
                : rows.OrderBy(static row => row.Salary),
            SortKey.HireDate => descending
                ? rows.OrderByDescending(static row => row.HireDate)
                : rows.OrderBy(static row => row.HireDate),
            SortKey.IsActive => descending
                ? rows.OrderByDescending(static row => row.IsActive)
                : rows.OrderBy(static row => row.IsActive),
            _ => rows,
        };

    private static IEnumerable<GridRow> OrderByText(
        IEnumerable<GridRow> rows,
        Func<GridRow, string> selector,
        bool descending) =>
        descending
            ? rows.OrderByDescending(selector, StringComparer.OrdinalIgnoreCase)
            : rows.OrderBy(selector, StringComparer.OrdinalIgnoreCase);

    private static GridRow ToLeaf(Person person) => new()
    {
        Kind = RowKind.Leaf,
        GroupKey = "",
        Label = person.Name,
        Name = person.Name,
        City = person.City,
        Department = person.Department,
        Status = person.Status,
        Age = person.Age,
        Salary = person.Salary,
        HireDate = person.HireDate,
        IsActive = person.IsActive,
        Notes = person.Notes,
        AgeText = person.Age.ToString("N0", CultureInfo.InvariantCulture),
        SalaryText = person.Salary.ToString("N2", CultureInfo.InvariantCulture),
        Count = 1,
        IsExpanded = false,
    };
}
