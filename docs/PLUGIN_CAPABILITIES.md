# Database plugin capabilities

JustyBase is **Netezza-first**. Other engines are available with uneven maturity. Use this matrix when evaluating multi-DB support.

| Engine | Maturity | SQL intelligence | Schema groups | Table actions | Notes |
|--------|----------|------------------|---------------|---------------|-------|
| **Netezza (dotnet)** | **stable** | Netezza | Full | Full | Primary product path |
| **DB2** | **experimental** | Db2 | Tables, views, procedures, sequences, functions, synonyms, aggregates, indexes, partitions, triggers, tablespaces | Full except Netezza-only actions | Highly experimental: in-development managed DRDA driver (`JustyBase.Db2` 0.1.0, LUW-only). Do not use in production. External tables not implemented |
| **Postgres** | **stable** | PostgreSQL | Tables, views, procedures, sequences, functions, indexes, partitions | No deleted/grant/synonym/CTAS actions; VACUUM/ANALYZE replace GROOM/STATISTICS | Synonyms, aggregates, triggers and tablespaces are not exposed by the driver |
| **Oracle** | **advanced** | Oracle | Tables, views, materialized views, procedures, functions, packages, object types, sequences, synonyms, indexes, partitions, triggers, tablespaces | Partial | DBMS_METADATA DDL for tables/views/materialized views/routines/packages (spec + body)/object types/triggers/indexes/sequences/synonyms; metadata-driven partition/subpartition `ALTER TABLE` scripts; materialized-view refresh; tablespace browsing; per-connection TNS admin/wallet/role/connect-string options, session current-schema/NLS init, DBMS_OUTPUT capture after PL/SQL blocks, PL/SQL compile diagnostics; EXPLAIN PLAN/ANALYZE with tuning hints, cached plans, session monitor with cancel/kill, DBMS_STATS + ALTER TABLE MOVE maintenance; CLOB/BLOB/RAW result values materialize as strings/byte[]. Live-verified on 23ai (CDB/PDB) and 19c (non-CDB) |
| **DuckDB** | **experimental** | PostgreSQL (approximation) | Tables, views | Partial | On-demand driver-host extension; no procedures, synonyms, sequences, index/trigger catalogs |
| **MySQL** | **stub** | MySQL | Tables, views | Query/cleanup helpers only | On-demand driver-host extension; connection and query smoke only; DDL, procedures and synonyms are hidden until P4 |
| **SQLite** | **stable** | SQLite | Tables, views, indexes, triggers | Full for the SQLite object model | Native catalog browsing, foreign keys, ATTACH, SQLite DDL and diagnostics; no procedures/functions/sequences/synonyms |
| **Excel File SQL** | **experimental** | SQLite (authoring approximation) | Tables, views | Read-only | `.xlsx` and `.xlsb` worksheets are exposed as DuckDB-backed tables; export supports separate `.xlsx`/`.xlsb` result tabs |
| **Microsoft Access** | **experimental** | Access | Tables, views | Partial | `.mdb`/`.accdb` through `JustyBase.UCanAccessCs`; read-only by default; no comments, EXPLAIN or duplicates |

**Maturity legend**

- **stable** — suitable for day-to-day use of core IDE flows (connect, browse, run, common scripts)
- **advanced** — broad, live-verified coverage of the engine's core object model and authoring flows; remaining gaps are documented and outside the primary path
- **experimental** — works for many flows; expect gaps and rough edges
- **stub** — connection / query smoke only; do not expect feature parity

SQLite, DuckDB, Excel File SQL and Microsoft Access may be loaded via the plugin directory rather than the default in-process registration list.

Schema context menus and tree groups are gated by `DatabaseCapabilities` (`JustyBase.PluginCommon/Models/DatabaseCapabilities.cs`). A flag may be enabled only when the action produces valid SQL or an explicit explanatory comment; actions that would throw, return an empty string or return the legacy `"not supported"` sentinel are hidden. `SupportsIndexes`/`SupportsTriggers` gate catalog browsing, while `SupportsIndexDdl`/`SupportsTriggerDdl` gate DDL for existing objects. `SupportsDropObject` and `SupportsConstraints` separate destructive/constraint actions from read-only DDL.

## SQL intelligence routing

`SqlDialectResolver` maps each connected engine to the lexer, parser, linter, authoring catalog and outline used by the editor:

| Engine | `SqlDialect` | Lint ids |
|--------|--------------|----------|
| Netezza | `Netezza` | `NZ001`+ / `NZP` procedure rules / `NZ1xx` |
| DB2 | `Db2` | `DB2L001`–`DB2L008` |
| PostgreSQL | `PostgreSql` | PostgreSQL version diagnostics only (no quality rules yet) |
| Oracle | `Oracle` | `ORA001`–`ORA005` (+ PL/SQL scope `ORA006`/`ORA007`) |
| MySQL | `MySql` | none |
| DuckDB | `PostgreSql` (approximation until a dedicated dialect exists) | none |
| SQLite | `Sqlite` | `SQLITE001`–`SQLITE006` |
| Microsoft Access | `Access` | `ACC001`–`ACC005` |
| Excel File SQL | `Sqlite` (historical authoring approximation) | `SQLITE001`–`SQLITE006` |
| MsSqlTrusted | `Mssql` | `MSS001`–`MSS008` (no driver registered) |

The shared severity options `LintSeverityNz001`/`002`/`003` map by rule name onto the active dialect: Netezza `NZ001`–`NZ003`, Db2 `DB2L001`–`DB2L003`, Oracle `ORA001`–`ORA003`, SQL Server `MSS001`–`MSS003` and Access `ACC001`–`ACC003`. Netezza keeps its historical extra mappings (`NZ004`, `NZ005`, `NZ008`, `NZ011`, `NZ012`, `NZ013`, `NZ015`, `NZ025`, `NZ102` and the legacy `SQL043`–`SQL046` aliases). Disabling the linter turns off every rule in the active registry.

## Schema groups

| Group | Netezza | DB2 | PostgreSQL | Oracle | DuckDB | MySQL | SQLite | Access | Excel |
|---|---|---|---|---|---|---|---|---|---|
| Tables | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Views | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Materialized views | – | – | – | ✓ | – | – | – | – | – |
| External tables | ✓ | – | – | – | – | – | – | – | – |
| Procedures | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – |
| Packages | – | – | – | ✓ | – | – | – | – | – |
| Object types | – | – | – | ✓ | – | – | – | – | – |
| Sequences | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – |
| Functions | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – |
| Synonyms | ✓ | ✓ | – | ✓ | – | – | – | – | – |
| Aggregate | ✓ | ✓ | – | – | – | – | – | – | – |
| Indexes | – | ✓ | ✓ | ✓ | – | – | ✓ | – | – |
| Partitions | – | ✓ | ✓ | ✓ | – | – | – | – | – |
| Triggers | – | ✓ | – | ✓ | – | – | ✓ | – | – |
| Tablespaces | – | ✓ | – | ✓ | – | – | – | – | – |
| Fluids | ✓ | – | – | – | – | – | – | – | – |

## Table actions

| Action | Netezza | DB2 | PostgreSQL | Oracle | DuckDB | MySQL | SQLite | Access | Excel |
|---|---|---|---|---|---|---|---|---|---|
| DDL → tab / clipboard | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ | ✓ | ✓* |
| Top 100 / count rows | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Duplicates | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ |
| Deleted rows | ✓ | – | – | – | – | – | – | – | – |
| GRANT template | ✓ | – | – | – | – | – | – | – | – |
| Maintenance (GROOM/VACUUM/ANALYZE) | ✓ | ✓ | ✓ | ✓ | – | – | ✓ | – | – |
| Materialized view refresh | – | – | – | ✓ | – | – | – | – | – |
| Statistics (ANALYZE/RUNSTATS) | ✓ | ✓ | ✓ | ✓ | – | – | ✓ | – | – |
| Distribution chart / code | ✓ | – | – | – | – | – | – | – | – |
| Empty table | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – |
| Recreate | ✓ | ✓ | – | ✓ | – | – | – | – | – |
| Import data | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – |
| Export data | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Comments | ✓ | ✓ | ✓ | ✓ | – | – | – | – | – |
| PK / UNIQUE templates | ✓ | ✓ | ✓ | ✓ | – | ✓ | – | ✓ | – |
| EXPLAIN | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ |
| Rename | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – |
| Create table from (CTAS) | ✓ | ✓ | – | ✓ | – | – | ✓ | ✓ | – |
| Drop object | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – |
| Compare DDL | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ | ✓ | ✓ |
| Find usages / impact | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Schema value search | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | – | ✓ |

`*` Excel DDL reads the materialized definition; write actions stay hidden.

## Visualization and analysis

- **Charts** (results toolbar → Chart): any result can be charted as line/bar/pie/scatter. The category axis is auto-detected (date/time column first, then the first text column) and every numeric column becomes a series; text columns that mostly parse as numbers count as numeric. Results are sampled in the chart builder when huge.
- **Explain plan tree** (results toolbar → Explain tree, schema menu → Explain plan tree): parses textual EXPLAIN output (PostgreSQL arrow plans and indented plans such as Netezza) into a tree document with planning/execution-time summary lines; unparseable output falls back to raw lines. The results-toolbar action accepts only a single text column (the output of `EXPLAIN <query>`) and shows a hint on ordinary multi-column results. Gated by `SupportsExplainPlanTree` (Netezza, PostgreSQL).
- **Schema diagram (ERD)**: table positions are saved per connection/database/schema and restored on open; toolbar exports DBML, SVG and PNG. Column types from the catalog feed the DBML export.
- **Schema compare** (schema menu → Compare schema with another connection…): same-engine compare producing a reviewable script (CREATE missing, commented DROP for extras, both DDLs for changed objects) opened in a new tab targeted at the destination connection.
- **Column profile** (schema menu → Column profile): one aggregate pass (count, non-nulls, distinct, min/max) per column plus on-demand top values. Gated by `SupportsColumnProfile` (all engines except Access, whose dialect has no COUNT(DISTINCT)).

## Safety modes and capabilities

Saved connections carry a safety mode (Normal / Read-only / Production) — see
[SAFETY_AND_AUDIT.md](SAFETY_AND_AUDIT.md). `SupportsReadOnlySession` (PostgreSQL, SQLite) additionally enables a server-side read-only session for read-only connections; on every other engine the host-side statement gate is the only enforcement, with least-privilege database credentials as the real boundary.

## Known gaps

- **DuckDB** uses the PostgreSQL intelligence surface until a dedicated `SqlDialect.DuckDb` exists. Its driver exposes only tables and views; procedures, synonyms, sequences and index/trigger catalogs are hidden. Available as an on-demand driver-host extension in the single shipping build.
- **MySQL** is a stub. The connection and query helpers work, but the create-table template, procedures and synonyms are not implemented; DDL/comment/procedure/synonym actions are hidden. Available as an on-demand driver-host extension in the single shipping build and must not be presented as feature-complete.
- **Oracle** is advanced, not stable: the 19c and 23ai live matrices pass, but schema compare still covers tables and views only, package/type bodies are read as one DDL script rather than expanded into tree members, and other engines' Netezza-only actions (distribution, GRANT template) remain unavailable. Statistics/GROOM and EXPLAIN/ANALYZE are wired through `DBMS_STATS`/`EXPLAIN PLAN`; packages, object types, partitions/subpartitions and tablespaces are browsable with metadata-driven DDL.
- **PostgreSQL** has no synonym, aggregate, trigger or tablespace catalog in the driver; CTAS is hidden because the base template emits Netezza's `DISTRIBUTE ON RANDOM`.
- **SQLite** has no procedures, functions, sequences, synonyms or aggregates. `ALTER TABLE ... ADD [PRIMARY KEY|UNIQUE]` is not supported, so PK/UNIQUE templates are hidden.
- **Access** exposes tables and views only; comments, EXPLAIN, duplicates and schema value search are hidden.
- **Excel** is a read-only materialization. Drop, empty, import, rename and constraint actions are hidden.

### Oracle promotion gates

Oracle is **advanced** (parity with the VS Code companion described in `justybase-vscode/docs/oracle.md`), not `stable`, and ships in the single application as an on-demand driver-host extension (no per-variant package split). Every gate below has recorded evidence; a capability flag may be enabled only with unit/live proof behind it (see the flag rule at the top of this document).

1. **Conformance** — the neutral corpus Oracle cases pass in the sibling `JustyBase.NetezzaSql` test suites (and `JustyBase.SqlConformance` where applicable) from a clean tree.
2. **Live matrix** — `pwsh ./scripts/test-oracle-live.ps1` provisions an ephemeral Oracle container in WSL (loopback only, throwaway `JBL_LIVE` user, `PLAN_TABLE` installed) and runs, with `ORACLE_LIVE_TEST_REQUIRED=true` so nothing silently skips: the sibling parser/linter live suite (`FullyQualifiedName~OracleLive`) and this repo's driver suite (`Category=OracleLive` in `JustyBase.IntegrationTests`). `-Privileged` additionally grants `SELECT_CATALOG_ROLE` + `ALTER SYSTEM` for the session/explain phases. The image, SID and PDB are configurable (`JUSTYBASE_ORACLE_IMAGE`/`JUSTYBASE_ORACLE_SID`/`JUSTYBASE_ORACLE_PDB`); CDB/PDB and non-CDB images are detected from `V$DATABASE.CDB`. `-Action Down` removes the container and all data.
3. **Version matrix** — the corpora are re-run on 19c and 23ai (21c XE where available) and version-gated divergences are recorded here. Known gates: native `BOOLEAN` columns and `INTERSECT`/`EXCEPT` are 23ai; `ALTER SYSTEM CANCEL SQL` needs 18c+; `ALL_TAB_COLUMNS.DEFAULT_ON_NULL` exists from 12.2.0.1. Version feature checks go through the numeric `OracleVersionInfo` parser in the Oracle plugin, never lexicographic string comparison. The 19c leg uses the public non-CDB `doctorkirk/oracle-19c:19.3` image because Oracle's official 19c registry image requires an account and license acceptance; 23ai uses the `gvenzl/oracle-free:23-slim` CDB/PDB image.
4. **Parser perf** — cold Oracle parser construction is measured and recorded when the grammar is next touched; budget `< 2000 ms` (the VS Code Chevrotain baseline after its December hardening was 831–992 ms).

Phase 0 evidence (2026-12-11, ephemeral 23ai container via the harness above): sibling Oracle live suite 14/14 and Avalonia driver live suite 4/4 under `REQUIRED=true`, plus `OracleVersionInfo` unit tests. Phase 1 evidence (same day): catalog/DDL live fixture green (driver suite 5/5, including partitioned table, function-based index, package spec+body, trigger, sequence, synonym, materialized view and `INVALID` status), enabling `SupportsIndexDdl`/`SupportsTriggerDdl`/`SupportsMaterializedViews`/`SupportsCreateTableFrom`/`SupportsRecreateTable` on that evidence. Phase 2 evidence (same day): driver live suite 10/10 under the privileged harness variant, including per-connection TNS alias resolution, session current-schema/NLS initialization, DBMS_OUTPUT draining, `ALL_ERRORS` compile diagnostics and a real `ALTER SYSTEM CANCEL SQL` against a CPU-bound PL/SQL loop; the Oracle statement scanner now keeps DECLARE sections and CREATE PACKAGE/PROCEDURE units together (28/28 scanner tests in the sibling repo). Phase 3 evidence (same day): structured PL/SQL analysis in the sibling parser (declarations, cursors, RECORD/collection types, nested subprograms; strict garbage rejection inside CREATE units), PL/SQL scope diagnostics (`SQL037`/`SQL038`/`SQL039`/`SQL040` plus `ORA006`/`ORA007` record-field/subscript checks — `ORA` ids because `SQL042`/`SQL043` already mean UPDATE/DELETE-without-WHERE here), ORA005 NULL-comparison lint, expanded authoring catalog, Oracle shared-corpus conformance 74/74 accepted cases (parse + format round trip, local `SqlConformance` category), and measured parser performance: construction ×1000 < 1 ms, representative script parse ×50 in 26 ms (Debug) — gate 4's number is recorded, budget `< 2000 ms` holds with wide headroom. Phase 4 evidence (same day): driver live suite green under the privileged harness variant including EXPLAIN PLAN text, EXPLAIN ANALYZE actuals (`DBMS_SQL` + `V$SQL_PLAN_STATISTICS`), cached-plan readback by SQL_ID, `DBMS_STATS` gathering recorded in `ALL_TABLES`, `ALTER TABLE MOVE` + index rebuild leaving indexes `VALID`, and deferred `ALTER SYSTEM KILL SESSION` terminating a CPU-bound PL/SQL loop while the monitor connection stayed healthy; explain-plan tree parses the Oracle pipe format (actuals included) and schema explain appends ORTA tuning hints. Phase 5 evidence (same day): driver live suite green under the privileged harness variant for package spec+body catalog/DDL, object-type DDL, list and composite range/range partitioned tables with partitions and subpartitions nested under their parent and converted into `ALTER TABLE … ADD/MODIFY PARTITION` scripts, `USERS` tablespace browsing, `DBMS_MVIEW.REFRESH` re-run through the exact schema-menu script, and CLOB/BLOB/RAW values returned as `string`/`byte[]` by the driver row reader; unit coverage pins the index/partition/package/sequence templates, tablespace fallback, model mappings and context-menu gating. Phase 6 evidence (2026-12-12, 19c non-CDB): the harness now detects CDB vs non-CDB from `V$DATABASE.CDB`, provisions without `ALTER SESSION SET CONTAINER` on a non-CDB, and handles the 19c image's `ORACLE_PWD`/`ORACLE_SID`/AL32UTF8 settings; the privileged 19c run passes sibling 14/14 and driver 16/16. The only 19c divergence was ODP.NET rejecting the groom script's `ALTER TABLE … MOVE;` terminator with ORA-14133 when a raw command includes the semicolon — the live test now strips the terminator exactly like the editor statement runner, and the generated script is unchanged. All four gates are green; Oracle is **advanced**.

### Definition index, impact and definition search

`SourceIndexService` reads every procedure, view and (where supported) external-table definition once per connection and keeps the text for 15 minutes. References are found with the dialect lexer instead of a plain text filter:

- `Parsed`: a qualified name that resolves to the target, or an unqualified name in a table position (`FROM`, `JOIN`, `INTO`, `CALL`, ...) of the same schema;
- `Likely`: the name appears as an identifier but may point at another object;
- `Text`: the name appears only inside a string literal or comment (including dynamic SQL).

The schema menu exposes **Find usages** (direct references) and **Impact analysis** (three transitive levels, depth clamped to 1-6 and nodes capped at 500) with line numbers and snippets. The Schema Search "Search definitions" toggle uses the same index, so it reports the matching definition line instead of re-reading cached source text on every keystroke. Run `source/JustyBase.Tests/SourceIndexTests.cs` for the lexer/confidence contract.

### Db2 sessions, copy and export

- **Sessions** (formerly "NZ Sessions") lists Netezza sessions or Db2 LUW connections from `SYSPROC.MON_GET_CONNECTION`. Termination uses `DROP SESSION` on Netezza and `CALL SYSPROC.ADMIN_CMD('force application ( n ) MODE ASYNC')` on Db2; the monitor refuses to terminate its own Db2 application handle.
- **Copy to another connection…** streams one table or view into a table on a different saved connection. Columns map by name, the target table can be created from portable type mappings, and values are bound as parameters; rows never travel through the UI.
- Result export adds **JSON**, **XML**, **TSV** and **SQL INSERT script** next to CSV/Parquet/Excel. **Export DDL + data…** writes the driver's own `CREATE TABLE` followed by streamed `INSERT` statements.

### Db2 lint rule ids

Avalonia and the Rust/Tauri edition previously reused `DB2001`–`DB2004` with different meanings. Avalonia now namespaces its Db2 LUW lint rules as `DB2L001`–`DB2L008` (select star, delete/update without WHERE, Netezza carry-overs, top-N, LIMIT, double-dot). Rust keeps `DB2001`–`DB2004` for its language diagnostics (LIMIT, ILIKE, TEXT, register parentheses). `Db2LintRulesTests` asserts the two namespaces never overlap.

SQLite support covers the native SQLite object model rather than a table-editor abstraction: databases and attached catalogs,
tables, views, columns (including primary-key/generated/hidden flags), indexes (unique/partial/expression/order/collation metadata),
triggers, foreign keys, schema DDL, read-only/immutable sessions, shared in-memory databases, and integrity/foreign-key diagnostics.
