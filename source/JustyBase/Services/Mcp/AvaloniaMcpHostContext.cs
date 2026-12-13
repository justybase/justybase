using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using JustyBase.Common.Contracts;
using JustyBase.Core.Database;
using JustyBase.Mcp;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.Services.Documents;

namespace JustyBase.Services.Mcp;

/// <summary>
/// Avalonia host backing for the MCP server: saved connections from
/// <see cref="IGeneralApplicationData.LoginDataDic"/>, connections and generic
/// schema enumeration through the plugin <see cref="IDatabaseService"/> surface,
/// with the settings allowlist applied per call. Passwords are never exposed —
/// only names, engine kinds and database names leave the process.
/// </summary>
public sealed class AvaloniaMcpHostContext(
    IGeneralApplicationData appData,
    IDatabaseServiceResolver resolver) : IMcpHostContext
{
    private static readonly TimeSpan SnapshotTtl = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset LoadedAt, EngineSnapshot Snapshot)> _snapshots =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<McpConnectionInfo> Connections =>
        appData.LoginDataDic
            .Select(kv => new McpConnectionInfo(kv.Key, EngineKinds.Parse(kv.Value.Driver), kv.Value.Database))
            .ToList();

    public bool IsConnectionAllowed(string connectionName)
    {
        var allowed = appData.Config.McpAllowedConnections;
        bool listed = Connections.Any(c => string.Equals(c.Name, connectionName, StringComparison.OrdinalIgnoreCase));
        if (!listed)
        {
            return false;
        }

        return allowed is null || allowed.Count == 0
            || allowed.Contains(connectionName, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<DbConnection> OpenConnectionAsync(
        string connectionName,
        string? database,
        CancellationToken cancellationToken = default)
    {
        var service = ResolveService(connectionName);
        var login = FindLogin(connectionName);
        var connection = service.GetConnection(database ?? login?.Database);
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        return connection;
    }

    public Task<EngineSnapshot> GetSnapshotAsync(
        string connectionName,
        string? database,
        CancellationToken cancellationToken = default)
    {
        var login = FindLogin(connectionName);
        string db = database ?? login?.Database ?? string.Empty;
        string cacheKey = $"{connectionName}|{db}";
        if (_snapshots.TryGetValue(cacheKey, out var cached)
            && DateTimeOffset.UtcNow - cached.LoadedAt <= SnapshotTtl)
        {
            return Task.FromResult(cached.Snapshot);
        }

        var service = ResolveService(connectionName);
        var tables = new List<EngineTable>();
        try
        {
            foreach (var obj in service.GetDbObjects(db, string.Empty, string.Empty, TypeInDatabaseEnum.Table))
            {
                tables.Add(ToEngineTable(service, db, obj, EngineObjectKind.Table, isView: false));
            }

            foreach (var obj in service.GetDbObjects(db, string.Empty, string.Empty, TypeInDatabaseEnum.View))
            {
                tables.Add(ToEngineTable(service, db, obj, EngineObjectKind.View, isView: true));
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to load schema for connection '{connectionName}': {ex.Message}", ex);
        }

        var snapshot = new EngineSnapshot(tables, Version: 0, IsPartial: false, LoadedAt: DateTimeOffset.UtcNow);
        _snapshots[cacheKey] = (snapshot.LoadedAt, snapshot);
        return Task.FromResult(snapshot);
    }

    private IDatabaseService ResolveService(string connectionName)
        => resolver.GetDatabaseService(appData, connectionName)
           ?? throw new InvalidOperationException($"Unknown connection '{connectionName}'.");

    private LoginDataModel? FindLogin(string connectionName)
        => appData.LoginDataDic.FirstOrDefault(kv =>
            string.Equals(kv.Key, connectionName, StringComparison.OrdinalIgnoreCase)).Value;

    private static EngineTable ToEngineTable(
        IDatabaseService service,
        string database,
        DatabaseObject obj,
        EngineObjectKind kind,
        bool isView)
    {
        List<EngineColumn>? columns = null;
        try
        {
            columns = service.GetColumns(database, string.Empty, obj.Name, string.Empty)
                .Select(column => new EngineColumn(
                    column.Name,
                    column.FullTypeName,
                    Nullable: !column.ColumnNotNull,
                    IsPrimaryKey: column.IsPrimaryKey,
                    DefaultValue: column.COLDEFAULT))
                .ToList();
        }
        catch (Exception)
        {
            // Column enumeration is best-effort per table; the table itself stays listed.
            columns = null;
        }

        // PluginBase DatabaseObject carries no schema field; SQLite's database
        // (attached name) plays that role, elsewhere the schema stays unknown
        // in this generic snapshot (describe_table still resolves by name).
        string schema = string.Empty;
        return new EngineTable(
            obj.Name,
            Schema: schema,
            Database: string.IsNullOrWhiteSpace(database) ? null : database,
            Kind: kind,
            IsView: isView,
            Columns: columns,
            Description: obj.Desc,
            ObjectType: obj.TextType);
    }
}
