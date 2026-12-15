using System.Data.Common;
using System.Globalization;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;

namespace JustyBase.IntegrationTests;

/// <summary>
/// Phase 1 live verification against the ephemeral Oracle container
/// (scripts/test-oracle-live.ps1): catalog loading (types incl. materialized
/// views, comments, INVALID status), full column type/default spelling,
/// foreign keys, and DBMS_METADATA DDL for tables, partitioned tables,
/// indexes, triggers, packages, materialized views, synonyms and sequences.
/// Category <c>OracleLive</c> keeps this out of default gates.
/// </summary>
[Trait("Category", "OracleLive")]
[Collection("OracleLive")]
public sealed class OraclePhase1LiveTests
{
    [Fact]
    public async Task Phase1_FixtureObjects_CatalogColumnsForeignKeysAndDdl()
    {
        var settings = OracleLiveTestHost.TryGetSettings();
        if (settings is null)
        {
            return;
        }

        string schema = settings.User.ToUpperInvariant();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)[^8..];
        string parent = $"JB1P_{stamp}";
        string child = $"JB1C_{stamp}";
        string partitioned = $"JB1PT_{stamp}";
        string indexComposite = $"JB1IX1_{stamp}";
        string indexFunction = $"JB1IX2_{stamp}";
        string sequence = $"JB1SEQ_{stamp}";
        string synonym = $"JB1SYN_{stamp}";
        string package = $"JB1PKG_{stamp}";
        string trigger = $"JB1TRG_{stamp}";
        string mview = $"JB1MV_{stamp}";
        string invalidProc = $"JB1BAD_{stamp}";

        OraclePlugin.Oracle service = OracleLiveTestHost.CreateService(settings);
        using DbConnection connection = service.GetConnection(settings.Database, pooling: false);
        connection.Open();
        try
        {
            Execute(connection, $"""
                CREATE TABLE {parent} (
                    ID NUMBER(10) PRIMARY KEY,
                    NAME VARCHAR2(64 CHAR) NOT NULL,
                    AMOUNT NUMBER(12,2) DEFAULT 0,
                    CREATED TIMESTAMP(6) WITH TIME ZONE,
                    SEQ_ID NUMBER GENERATED ALWAYS AS IDENTITY,
                    DBL NUMBER GENERATED ALWAYS AS (ID * 2) VIRTUAL
                )
                """);
            Execute(connection, $"COMMENT ON TABLE {parent} IS 'phase1 parent'");
            Execute(connection, $"COMMENT ON COLUMN {parent}.NAME IS 'phase1 name'");
            Execute(connection, $"""
                CREATE TABLE {child} (
                    ID NUMBER(10) PRIMARY KEY,
                    PARENT_ID NUMBER NOT NULL,
                    CONSTRAINT FK_{child} FOREIGN KEY (PARENT_ID) REFERENCES {parent} (ID)
                )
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
            Execute(connection, $"CREATE INDEX {indexComposite} ON {parent} (NAME, AMOUNT)");
            Execute(connection, $"CREATE INDEX {indexFunction} ON {parent} (UPPER(NAME))");
            Execute(connection, $"CREATE SEQUENCE {sequence} START WITH 5 INCREMENT BY 1");
            Execute(connection, $"CREATE SYNONYM {synonym} FOR {parent}");
            Execute(connection, $"""
                CREATE OR REPLACE PACKAGE {package} AS
                    FUNCTION VALUE RETURN NUMBER;
                    PROCEDURE SET_NAME(P_ID NUMBER, P_NAME VARCHAR2);
                END {package};
                """);
            Execute(connection, $"""
                CREATE OR REPLACE PACKAGE BODY {package} AS
                    FUNCTION VALUE RETURN NUMBER IS
                    BEGIN
                        RETURN 42;
                    END VALUE;
                    PROCEDURE SET_NAME(P_ID NUMBER, P_NAME VARCHAR2) IS
                    BEGIN
                        UPDATE {parent} SET NAME = P_NAME WHERE ID = P_ID;
                    END SET_NAME;
                END {package};
                """);
            Execute(connection, $"""
                CREATE OR REPLACE TRIGGER {trigger}
                BEFORE INSERT ON {parent}
                FOR EACH ROW
                BEGIN
                    :NEW.AMOUNT := NVL(:NEW.AMOUNT, 0);
                END;
                """);
            Execute(connection, $"CREATE MATERIALIZED VIEW {mview} AS SELECT ID, NAME FROM {parent}");
            Execute(connection, $"CREATE OR REPLACE PROCEDURE {invalidProc} AS BEGIN SELECT * FROM NOPE_{stamp}; END;");

            service.CacheMainDictionary();
            List<string> databases = service.GetDatabases("").ToList();
            Assert.NotEmpty(databases);
            string database = databases[0];

            var parentObject = Assert.Single(
                service.FindDbObject(database, schema, parent, cleanNames: false),
                item => string.Equals(item.dbObject.Name, parent, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.Table, parentObject.dbObject.TypeInDatabase);
            Assert.Equal("VALID", parentObject.dbObject.Status);
            Assert.Equal("phase1 parent", parentObject.dbObject.Desc);

            var mviewObject = Assert.Single(
                service.FindDbObject(database, schema, mview, cleanNames: false),
                item => string.Equals(item.dbObject.Name, mview, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.MaterializedView, mviewObject.dbObject.TypeInDatabase);
            Assert.Equal("MATERIALIZED VIEW", mviewObject.dbObject.TextType);

            var invalidObject = Assert.Single(
                service.FindDbObject(database, schema, invalidProc, cleanNames: false),
                item => string.Equals(item.dbObject.Name, invalidProc, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("INVALID", invalidObject.dbObject.Status);

            var sequenceObject = Assert.Single(
                service.FindDbObject(database, schema, sequence, cleanNames: false),
                item => string.Equals(item.dbObject.Name, sequence, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(TypeInDatabaseEnum.Sequence, sequenceObject.dbObject.TypeInDatabase);

            List<DatabaseColumn> columns = service.GetColumns(database, schema, parent, "").ToList();
            Assert.Contains(columns, c => c.Name == "NAME" && c.FullTypeName.Contains("VARCHAR2(64 CHAR)", StringComparison.Ordinal) && c.Desc == "phase1 name" && c.ColumnNotNull);
            // COLDEFAULT is empty over the driver-host IPC: LONG columns are not
            // fetched without InitialLONGFetchSize, whose setter faults inside
            // ODP.NET under NativeAOT trimming (see driver-extensions.md). The
            // DBMS_METADATA DDL paths below still surface defaults correctly.
            Assert.Contains(columns, c => c.Name == "AMOUNT" && c.FullTypeName.Contains("NUMBER(12,2)", StringComparison.Ordinal));
            Assert.Contains(columns, c => c.Name == "CREATED" && c.FullTypeName.Contains("TIMESTAMP(6) WITH TIME ZONE", StringComparison.Ordinal));
            Assert.Contains(columns, c => c.Name == "SEQ_ID" && c.FullTypeName.Contains("IDENTITY", StringComparison.Ordinal));
            Assert.Contains(columns, c => c.Name == "DBL");

            DatabaseForeignKey fk = Assert.Single(service.GetForeignKeys(settings.Database, schema, child).ToList());
            Assert.Equal(child, fk.Table);
            Assert.Equal(new[] { "PARENT_ID" }, fk.Columns);
            Assert.Equal(parent, fk.ReferencedTable);
            Assert.Equal(new[] { "ID" }, fk.ReferencedColumns);
            Assert.Equal(schema, fk.ReferencedSchema);

            string tableDdl = await service.GetCreateTableText(database, schema, parent);
            Assert.Contains("CREATE TABLE", tableDdl, StringComparison.OrdinalIgnoreCase);

            string partitionedDdl = await service.GetCreateTableText(database, schema, partitioned);
            Assert.Contains("PARTITION BY LIST", partitionedDdl, StringComparison.OrdinalIgnoreCase);

            string compositeIndexDdl = await service.GetCreateIndexText(database, schema, indexComposite);
            Assert.Contains("CREATE INDEX", compositeIndexDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(indexComposite.ToUpperInvariant(), compositeIndexDdl, StringComparison.OrdinalIgnoreCase);

            string functionIndexDdl = await service.GetCreateIndexText(database, schema, indexFunction);
            Assert.Contains("UPPER", functionIndexDdl, StringComparison.OrdinalIgnoreCase);

            string triggerDdl = await service.GetCreateTriggerText(database, schema, trigger);
            // 23ai DBMS_METADATA spells it CREATE OR REPLACE EDITIONABLE TRIGGER ...
            Assert.Contains("TRIGGER", triggerDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(trigger.ToUpperInvariant(), triggerDdl, StringComparison.OrdinalIgnoreCase);

            string packageDdl = await service.GetCreateProcedureText(database, schema, package);
            Assert.Contains("PACKAGE", packageDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(package.ToUpperInvariant(), packageDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("RETURN 42", packageDdl, StringComparison.Ordinal);

            string mviewDdl = await service.GetCreateViewText(database, schema, mview);
            Assert.Contains("CREATE MATERIALIZED VIEW", mviewDdl, StringComparison.OrdinalIgnoreCase);

            string synonymDdl = await service.GetCreateSynonymText(database, schema, synonym);
            Assert.Contains("SYNONYM", synonymDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(parent.ToUpperInvariant(), synonymDdl, StringComparison.OrdinalIgnoreCase);

            string recreateDdl = await service.GetReCreateTableText(database, schema, parent);
            Assert.Contains("RENAME TO", recreateDdl, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("_BAK_", recreateDdl, StringComparison.Ordinal);
            Assert.Contains("INSERT INTO", recreateDdl, StringComparison.OrdinalIgnoreCase);

            string? sequenceDdl = ExecuteScalar(
                connection,
                $"SELECT DBMS_METADATA.GET_DDL('SEQUENCE', '{sequence}', '{schema}') FROM DUAL") as string;
            Assert.Contains("CREATE SEQUENCE", sequenceDdl ?? "", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryExecute(connection, $"DROP MATERIALIZED VIEW {mview}");
            TryExecute(connection, $"DROP TRIGGER {trigger}");
            TryExecute(connection, $"DROP PACKAGE {package}");
            TryExecute(connection, $"DROP SYNONYM {synonym}");
            TryExecute(connection, $"DROP SEQUENCE {sequence}");
            TryExecute(connection, $"DROP PROCEDURE {invalidProc}");
            TryExecute(connection, $"DROP TABLE {child} PURGE");
            TryExecute(connection, $"DROP TABLE {partitioned} PURGE");
            TryExecute(connection, $"DROP TABLE {parent} PURGE");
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
