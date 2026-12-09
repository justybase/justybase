namespace JustyBase.Common.Models;
public record class SchemaSearchItem
{
    public int Id { get; init; }
    public required string Type { get; init; }
    public required string Name { get; init; }
    public required string Db { get; init; }
    public string Desc { get; init; } = string.Empty;
    public string Schema { get; init; } = string.Empty;
    public string Owner { get; init; } = string.Empty;
    public DateTime? CreationDateTime { get; init; }
    public string MoreInfo { get; init; } = string.Empty;
    public string ParentType { get; init; } = string.Empty;
    public string ParentName { get; init; } = string.Empty;
    public bool FilterNotOk { get; set; }

    /// <summary>Query emphasized inside the row when the row matched the current search.</summary>
    public string MatchQuery { get; init; } = string.Empty;

    public bool HasParent => !string.IsNullOrWhiteSpace(ParentName);

    public bool HasComment => !string.IsNullOrWhiteSpace(Desc);

    public string Location => string.IsNullOrWhiteSpace(Schema) ? Db : $"{Db}.{Schema}";

    public string RowTip => HasComment ? Desc : $"{Type} · {Location}";

    /// <summary>Owner and creation date on one line in the details pane.</summary>
    public string MetaLine
    {
        get
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Owner))
            {
                parts.Add($"Owner {Owner}");
            }

            if (CreationDateTime is { } created)
            {
                parts.Add($"Created {created:yyyy-MM-dd}");
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasMeta => MetaLine.Length > 0;

    /// <summary>Best matching definition line when source search is active.</summary>
    public int? SourceLine { get; init; }

    /// <summary>Trimmed definition line around the best source match.</summary>
    public string? SourceSnippet { get; init; }

    /// <summary>Number of matches inside the definition.</summary>
    public int SourceMatches { get; init; }

    public string? SourceMatch => SourceLine is int line
        ? $"line {line}: {SourceSnippet}"
        : null;


    public string[] GetPath(string connectionName)
    {
        string properItemName = Type + "s";
        string parentTypeName = ParentType + "s";
        string[] toExpandPath;

        if (Type == "Fluid")
        {
            properItemName = "Fluid Query Data Sources";
        }
        else if (Type == "Index")
        {
            properItemName = "Indexes";
        }
        else if (Type == "Partition")
        {
            properItemName = "Partitions";
        }
        else if (Type == "Trigger")
        {
            properItemName = "Triggers";
        }

        if (Type == "Column" && parentTypeName == "Views")
        {
            toExpandPath = [connectionName, Db, Schema, parentTypeName, ParentName, Name];
        }
        else if (Type == "Column")
        {
            toExpandPath = [connectionName, Db, Schema, parentTypeName, ParentName, properItemName, Name];
        }
        //else if (Type == "Procedure")
        //{
        //    int ind = Name.IndexOf("(");
        //    string name = Name;
        //    if (ind > 0)
        //    {
        //        name = Name[0..ind];
        //    }
        //    toExpandPath = new string[] { connectionName, Db, Schema, properItemName, name };
        //}
        else
        {
            toExpandPath = [connectionName, Db, Schema, properItemName, Name];
        }
        return toExpandPath;
    }
}
