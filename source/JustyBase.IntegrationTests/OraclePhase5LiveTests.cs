using System.Data.Common;
using System.Globalization;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Phase 5 live verification: package/object-type catalog rows and DDL,
/// partition rows nested under their table plus metadata-driven partition
/// DDL, tablespace browsing, materialized-view refresh, and LOB/RAW row
/// materialization through the driver row reader.
/// </summary>
[Trait("Category", "OracleLive")]
[Collection("OracleLive")]
public sealed class OraclePhase5LiveTests
{
    [Fact]
    public async Task Phase5_Fixture_PackagesPartitionsTypesTablespacesRefreshAndLobs()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string schema = settings.User.ToUpperInvariant();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string package = $"JB5PKG_{stamp}";
        string partitioned = $"JB5PT_{stamp}";
        string composite = $"JB5CP_{stamp}";
        string objectType = $"JB5T_{stamp}";
        string baseTable = $"JB5B_{stamp}";
        string mview = $"JB5MV_{stamp}";
        string lobTable = $"JB5LOB_{stamp}";

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"""
                CREATE OR REPLACE PACKAGE {package} AS
                    FUNCTION VALUE RETURN NUMBER;
                    PROCEDURE TOUCH(P_ID NUMBER);
                END {package};
                """);
            Execute(connection, $"""
                CREATE OR REPLACE PACKAGE BODY {package} AS
                    FUNCTION VALUE RETURN NUMBER IS
                    BEGIN
                        RETURN 42;
                    END VALUE;
                    PROCEDURE TOUCH(P_ID NUMBER) IS
                    BEGIN
                        NULL;
                    END TOUCH;
                END {package};
                """);
            Execute(connection, $"""
                CREATE TABLE {partitioned} (
                    ID NUMBER(10),
                    REGION VARCHAR2(10)
                )
                PARTITION BY LIST (REGION) (
                    PARTITION P_EU VALUES ('EU'),
                    PARTITION P_US VALUES ('US'),
                    PARTITION P_OTHER VALUES (DEFAULT)
                )
                """);
            Execute(connection, $"""
                CREATE TABLE {composite} (
                    ID NUMBER(10),
                    REGION VARCHAR2(10)
                )
                PARTITION BY RANGE (ID)
                SUBPARTITION BY RANGE (REGION)
                (
                    PARTITION P_LOW VALUES LESS THAN (100)
                    (
                        SUBPARTITION P_LOW_A VALUES LESS THAN ('M'),
                        SUBPARTITION P_LOW_B VALUES LESS THAN (MAXVALUE)
                    ),
                    PARTITION P_HIGH VALUES LESS THAN (MAXVALUE)
                    (
                        SUBPARTITION P_HIGH_A VALUES LESS THAN ('M'),
                        SUBPARTITION P_HIGH_B VALUES LESS THAN (MAXVALUE)
                    )
                )
                """);
            Execute(connection, $"""
                CREATE TYPE {objectType} AS OBJECT (
                    ID NUMBER,
                    NAME VARCHAR2(20)
                )
                """);
            Execute(connection, $"CREATE TABLE {baseTable} (ID NUMBER(10) PRIMARY KEY, NAME VARCHAR2(50))");
            Execute(connection, $"INSERT INTO {baseTable} VALUES (1, 'one')");
            Execute(connection, $"CREATE MATERIALIZED VIEW {mview} AS SELECT ID, NAME FROM {baseTable}");
            Execute(connection, $"CREATE TABLE {lobTable} (ID NUMBER(10), DOC CLOB, DATA BLOB, HASH RAW(16))");
            Execute(connection, $"INSERT INTO {lobTable} VALUES (1, 'hello clob', HEXTORAW('010203'), HEXTORAW('DEADBEEF'))");

            service.CacheMainDictionary();
            List<string> databases = service.GetDatabases("").ToList();
            Assert.NotEmpty(databases);
            string database = databases[0];

            var packageObject = Assert.Single(
                service.FindDbObject(database, schema, package, cleanNames: false),
                item => string.Equals(item.dbObject.Name, package, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.Package, packageObject.dbObject.TypeInDatabase);
            Assert.Contains(
                service.GetDbObjects(database, schema, "", TypeInDatabaseEnum.Package),
                item => string.Equals(item.Name, package, StringComparison.OrdinalIgnoreCase));

            var typeObject = Assert.Single(
                service.FindDbObject(database, schema, objectType, cleanNames: false),
                item => string.Equals(item.dbObject.Name, objectType, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.ObjectType, typeObject.dbObject.TypeInDatabase);
            Assert.Contains(
                service.GetDbObjects(database, schema, "", TypeInDatabaseEnum.ObjectType),
                item => string.Equals(item.Name, objectType, StringComparison.OrdinalIgnoreCase));

            var partitionObject = Assert.Single(
                service.FindDbObject(database, schema, $"{partitioned}.P_EU", cleanNames: false),
                item => string.Equals(item.dbObject.Name, $"{partitioned}.P_EU", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.Partition, partitionObject.dbObject.TypeInDatabase);
            Assert.Equal(partitioned, partitionObject.dbObject.ParentObjectName);

            var subpartitionObject = Assert.Single(
                service.FindDbObject(database, schema, $"{composite}.P_LOW_A", cleanNames: false),
                item => string.Equals(item.dbObject.Name, $"{composite}.P_LOW_A", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.Partition, subpartitionObject.dbObject.TypeInDatabase);
            Assert.Equal(composite, subpartitionObject.dbObject.ParentObjectName);

            var partitionObjects = service
                .GetDbObjects(database, schema, "", TypeInDatabaseEnum.Partition)
                .ToList();
            Assert.Contains(partitionObjects, p => string.Equals(p.Name, $"{partitioned}.P_EU", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(partitionObjects, p => string.Equals(p.Name, $"{composite}.P_LOW_A", StringComparison.OrdinalIgnoreCase));

            string packageDdl = await service.GetCreateProcedureText(database, schema, package);
            Assert.Contains("PACKAGE", packageDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("PACKAGE BODY", packageDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("RETURN 42", packageDdl, StringComparison.Ordinal);

            string typeDdl = await service.GetCreateProcedureText(database, schema, objectType);
            // 23ai DBMS_METADATA spells it CREATE OR REPLACE EDITIONABLE TYPE ...
            Assert.Contains("TYPE", typeDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(objectType.ToUpperInvariant(), typeDdl, StringComparison.OrdinalIgnoreCase);

            string partitionDdl = await service.GetCreatePartitionText(database, schema, $"{partitioned}.P_EU");
            Assert.Contains("ADD PARTITION", partitionDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("P_EU", partitionDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("VALUES (", partitionDdl, StringComparison.OrdinalIgnoreCase);

            string subpartitionDdl = await service.GetCreatePartitionText(database, schema, $"{composite}.P_LOW_A");
            Assert.Contains("MODIFY PARTITION", subpartitionDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ADD SUBPARTITION", subpartitionDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("P_LOW_A", subpartitionDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("VALUES LESS THAN", subpartitionDdl, StringComparison.OrdinalIgnoreCase);

            IReadOnlyList<DatabaseObject> tablespaces = service.GetTablespaces(database).ToList();
            Assert.NotEmpty(tablespaces);
            Assert.Contains(tablespaces, t => string.Equals(t.Name, "USERS", StringComparison.OrdinalIgnoreCase));

            // Materialized view refresh picks up the new base row; use the exact
            // script the schema context menu puts in the editor.
            Execute(connection, $"INSERT INTO {baseTable} VALUES (2, 'two')");
            string refreshSql = service.GetRefreshMaterializedViewText(database, schema, mview);
            Assert.Contains("DBMS_MVIEW.REFRESH", refreshSql, StringComparison.OrdinalIgnoreCase);
            Execute(connection, refreshSql);
            int mviewCount = Convert.ToInt32(
                ExecuteScalar(connection, $"SELECT COUNT(*) FROM {mview}"),
                CultureInfo.InvariantCulture);
            Assert.Equal(2, mviewCount);

            // LOB/RAW values materialize as plain .NET values through the driver reader.
            using (DbCommand cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"SELECT DOC, DATA, HASH FROM {lobTable} WHERE ID = 1";
                using DbDataReader reader = cmd.ExecuteReader();
                Assert.True(reader.Read());
                object?[] row = service.GetDatabaseRowReader(reader).ReadOneRow();
                Assert.Equal("hello clob", row[0] as string);
                Assert.Equal(new byte[] { 1, 2, 3 }, row[1] as byte[]);
                Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, row[2] as byte[]);
            }
        }
        finally
        {
            TryExecute(connection, $"DROP MATERIALIZED VIEW {mview}");
            TryExecute(connection, $"DROP TABLE {baseTable} PURGE");
            TryExecute(connection, $"DROP TABLE {lobTable} PURGE");
            TryExecute(connection, $"DROP TABLE {composite} PURGE");
            TryExecute(connection, $"DROP TABLE {partitioned} PURGE");
            TryExecute(connection, $"DROP TYPE {objectType}");
            TryExecute(connection, $"DROP PACKAGE {package}");
        }
    }

    private static void Execute(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryExecute(DbConnection connection, string sql)
    {
        try
        {
            Execute(connection, sql);
        }
        catch (DbException)
        {
            // Cleanup is best-effort; unique names make leftovers harmless.
        }
    }

    private static object? ExecuteScalar(DbConnection connection, string sql)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
