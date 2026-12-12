using JustyBase.ImportExport.Import;
using JustyBase.Postgres.Catalog;
using JustyBase.Postgres.Ddl;
using JustyBase.Postgres.Schema;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using Npgsql;
using System.Data.Common;
using System.Text;

namespace PostgresPlugin;

public sealed class Postgres : DatabaseService
{
    public override DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.PostgreSql;

    public Postgres(DbConnectionOptions options)
        : base(options)
    {
        AutoCompletDatabaseMode = CurrentAutoCompletDatabaseMode.DatabaseSchemaTable | CurrentAutoCompletDatabaseMode.SchemaTable;
        PrefrerUpperCase = false;
    }

    public override DbConnection GetConnection(string? databaseName, bool pooling = true)
    {
        databaseName ??= Database;

        NpgsqlConnectionStringBuilder builder = new()
        {
            Username = Username,
            Password = Password,
            Host = Ip,
            Database = databaseName,
            Timeout = CONNECTION_TIMEOUT,
            Pooling = pooling
        };
        if (int.TryParse(Port, out int port) && port > 0)
        {
            builder.Port = port;
        }

        if (!string.IsNullOrWhiteSpace(SslMode) &&
            Enum.TryParse<Npgsql.SslMode>(SslMode, ignoreCase: true, out Npgsql.SslMode sslMode))
        {
            builder.SslMode = sslMode;
        }

        var conn = new NpgsqlConnection(builder.ConnectionString);
        conn.Notice += Conn_Notice;
        return conn;
    }

    private void Conn_Notice(object sender, NpgsqlNoticeEventArgs e)
    {
        DbMessageAction?.Invoke(e.Notice.MessageText);
    }

    public override void ChangeDatabaseSpecial(DbConnection con, string databaseName)
    {
        if (con.State != System.Data.ConnectionState.Open)
        {
            con.Open();
        }

        base.ChangeDatabaseSpecial(con, databaseName);
    }

    protected override string GetSqlTablesAndOtherObjects(string dbName)
    {
        // Shared catalog (JustyBase.Postgres): one SQL serves this base (ordinals)
        // and the desktop host (named columns + appended loader extras).
        return PostgresCatalogSql.ObjectsSql;
    }

    protected override string GetSqlOfColumns(string dbName)
    {
        return PostgresCatalogSql.ColumnsSql;
    }

    protected override List<(string, string)> GetDatabases()
    {
        var databases = new List<(string, string)>();
        using var con = GetConnection(Database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = PostgresCatalogSql.DatabasesSql;

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            databases.Add((rdr.GetString(0), "public"));
        }

        return databases;
    }

    public override IEnumerable<DatabaseForeignKey> GetForeignKeys(string database, string schema, string? table)
    {
        var rows = new List<(string Name, string Table, string Column, string ReferencedTable, string ReferencedColumn, string? ReferencedDatabase, string? ReferencedSchema)>();
        using var con = GetConnection(database);
        con.Open();

        using var cmd = con.CreateCommand();
        cmd.CommandText = PostgresCatalogSql.ForeignKeysSql(schema ?? string.Empty,
            string.IsNullOrWhiteSpace(table) ? null : table);

        using var rdr = cmd.ExecuteReader();
        while (rdr.Read())
        {
            rows.Add((rdr.GetString(0), rdr.GetString(1), rdr.GetString(2), rdr.GetString(3), rdr.GetString(4),
                database, rdr.GetString(5)));
        }

        return BuildForeignKeys(rows);
    }

    protected override string? GetExternalTableSql(string database)
    {
        // PostgreSQL FDW/external tables are not exposed by this driver.
        return null;
    }

    protected override string? GetProceduresSql(string database, string objectFilterName)
    {
        return PostgresCatalogSql.ProceduresSql(objectFilterName);
    }

    protected override string? GetViewsSql(string database, string objectFilterName)
    {
        // Includes materialized views (pg_matviews), unlike the information_schema default.
        return PostgresCatalogSql.ViewsSql;
    }

    public override async ValueTask GetCreateProcedureTextStringBuilder(StringBuilder sb, string database, string schema, string procName, bool forceFreshCode = false)
    {
        if (!_procedureDictCache.ContainsKey(database) || forceFreshCode)
        {
            await CacheAllObjects([TypeInDatabaseEnum.Procedure], database);
        }

        if (_procedureDictCache.TryGetValue(database, out var d1)
            && d1.TryGetValue(schema, out var d2)
            && d2.TryGetValue(procName, out var d3))
        {
            sb.AppendLine(d3.ProcedureSource);

            if (d3.Desc is not null)
            {
                string cmt = CleanComment(d3.Desc) ?? d3.Desc;
                sb.AppendLine();
                sb.AppendLine($"COMMENT ON PROCEDURE {procName} IS '{cmt}';");
            }
        }
    }

    public override string GetCreateProcedurePatternText()
    {
        return
            """
            CREATE OR REPLACE PROCEDURE public.my_procedure(IN p_id integer)
            LANGUAGE plpgsql
            AS $$
            BEGIN
                -- TODO: add implementation
                RAISE NOTICE 'Input id: %', p_id;
            END;
            $$;
            """;
    }

    public override string GetCreateProcedureCall(string database, string schema, string tableName)
    {
        var ext = "";
        if (tableName.EndsWith(')'))
        {
            int index = tableName.LastIndexOf('(');
            ext = tableName[index..];
            tableName = tableName[..tableName.IndexOf('(')];
        }

        var f = GetQuotedTwoOrTreePartName(database, schema, tableName);
        return $"CALL {f}{ext};";
    }

    protected override string? GetSynonymSql(string database)
    {
        // PostgreSQL has no synonym catalog; synonyms are not emulated.
        return null;
    }

    public override async ValueTask GetCreateTableTextStringBuilder(
        StringBuilder sb,
        string database,
        string schema,
        string tableName,
        string? overrideTableName = null,
        string? middleCode = null,
        string? endingCode = null,
        List<string>? distOverride = null)
    {
        // DDL parts (columns, constraints, indexes, triggers, partitions) load through
        // the shared JustyBase.Postgres loader; rendering lives in the shared generator.
        using var conn = GetConnection(database);
        conn.Open();
        var parts = await PostgresSchemaLoader.LoadTableDdlPartsAsync(conn, schema, tableName, database).ConfigureAwait(false);
        sb.Append(PostgresDdlGenerator.CreateTable(parts, overrideTableName, middleCode, endingCode));
    }
    public override string GetCreateIndexPatternText(string database, string schema, string tableName)
    {
        var tableCl = GetQuotedTwoOrTreePartName(database, schema, tableName);
        string indexName = QuoteNameIfNeeded($"ix_{tableName}_col1");

        return
            $"""
            CREATE INDEX {indexName}
                ON {tableCl} USING btree (<column_name>)
                INCLUDE (<covering_column_optional>)
                WHERE <optional_predicate>;
            """;
    }

    public override async ValueTask GetCreateIndexTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string indexName)
    {
        await Task.Run(() =>
        {
            using var conn = GetConnection(database);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = PostgresCatalogSql.IndexDefinitionSql(schema, indexName);

            var ddlObj = cmd.ExecuteScalar();
            if (ddlObj is string ddl && !string.IsNullOrWhiteSpace(ddl))
            {
                stringBuilder.AppendLine(EnsureSqlStatement(ddl));
            }
            else
            {
                stringBuilder.AppendLine($"-- Index {QuoteNameIfNeeded(schema)}.{QuoteNameIfNeeded(indexName)} was not found.");
            }
        });
    }

    public override string GetCreatePartitionPatternText(string database, string schema, string tableName)
    {
        string schemaQuoted = QuoteNameIfNeeded(schema);
        string partitionName = QuoteNameIfNeeded($"{tableName}_p2026q1");
        string parentTable = GetQuotedTwoOrTreePartName(database, schema, tableName);

        return
            $"""
            CREATE TABLE {schemaQuoted}.{partitionName}
                PARTITION OF {parentTable}
                FOR VALUES FROM ('2026-01-01') TO ('2026-04-01');

            -- Alternative:
            -- CREATE TABLE {schemaQuoted}.{partitionName} PARTITION OF {parentTable}
            --     FOR VALUES IN ('A', 'B');
            """;
    }

    public override async ValueTask GetCreatePartitionTextStringBuilder(StringBuilder stringBuilder, string database, string schema, string partitionName)
    {
        await Task.Run(() =>
        {
            using var conn = GetConnection(database);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = PostgresCatalogSql.PartitionDefinitionSql(schema, partitionName);

            var ddlObj = cmd.ExecuteScalar();
            if (ddlObj is string ddl && !string.IsNullOrWhiteSpace(ddl))
            {
                stringBuilder.AppendLine(EnsureSqlStatement(ddl));
            }
            else
            {
                stringBuilder.AppendLine($"-- Partition {QuoteNameIfNeeded(schema)}.{QuoteNameIfNeeded(partitionName)} was not found.");
            }
        });
    }

    public override string GetPostgresIndexPartitionOverview(string database, string schema, string tableName)
    {
        return PostgresCatalogSql.IndexPartitionOverviewSql(schema, tableName);
    }

    public override string GetPostgresMaintenanceCommandPack(string database, string schema, string tableName)
    {
        return PostgresDdlGenerator.MaintenancePack(schema, tableName, database);
    }

    public override string GetGenerateStats(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"ANALYZE VERBOSE {tableCl};";
    }

    public override string GetGroom(string database, string schema, string table)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"VACUUM (VERBOSE, ANALYZE) {tableCl};";
    }

    public override string GetAddComment(string table, string database, string schema)
    {
        string tableCl = GetQuotedTwoOrTreePartName(database, schema, table);
        return $"COMMENT ON TABLE {tableCl} IS '<comment>';";
    }

    public override async ValueTask GetCreateViewTextStringBuilder(StringBuilder sb, string database, string schema, string tableName)
    {
        var (cleanDatabaseName, cleanSchema, cleanTableName) = GetCleanedNames(database, schema, tableName);
        sb.AppendLine($"CREATE OR REPLACE VIEW {cleanDatabaseName}.{cleanSchema}.{cleanTableName} AS ");

        if (!_viewDictCache.ContainsKey(database))
        {
            await CacheAllObjects([TypeInDatabaseEnum.View], database);
        }

        if (_viewDictCache.TryGetValue(database, out var d1)
            && d1.TryGetValue(schema, out var d2)
            && d2.TryGetValue(tableName, out var d3))
        {
            sb.AppendLine(d3.ViewSource);
        }
    }

    public override async Task DbSpecificImportPart(IImportJob importJob, string randName, Action<string>? progress, bool tableExists = false)
    {
        await Task.Run(() =>
        {
            using var conn = GetConnection(null) as NpgsqlConnection;
            if (conn is null)
            {
                return;
            }

            conn.Open();
            if (!tableExists)
            {
                string[] headers = importJob.ReturnHeadersWithDataTypes(DatabaseKind.PostgreSql);
                string sql = $"CREATE TABLE {randName} ({string.Join(',', headers)});";
                using DbCommand cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }

            using var writer = conn.BeginBinaryImport($"COPY {randName} FROM STDIN (FORMAT BINARY)");

            var reader = importJob.AsReader;
            int fieldCount = reader.FieldCount;
            long rowCount = 0;

            while (reader.Read())
            {
                writer.StartRow();

                for (int i = 0; i < fieldCount; i++)
                {
                    if (reader.IsDBNull(i))
                    {
                        writer.WriteNull();
                    }
                    else
                    {
                        writer.Write(reader.GetValue(i));
                    }
                }

                rowCount++;
                if (rowCount % 10000 == 0)
                {
                    progress?.Invoke($"Copied {rowCount:N0}");
                }
            }

            try
            {
                writer.Complete();
            }
            catch (Exception ex)
            {
                progress?.Invoke($"ERROR! Message: {ex.Message}");
                throw;
            }
            finally
            {
                conn.Close();
            }
        });
    }
}
