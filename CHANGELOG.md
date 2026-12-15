# Changelog

All notable changes to JustyBase are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [1.6.0] - 2026-12-15

### Added

- Database extensions (Settings → Database extensions): MySQL, DuckDB, Excel-file and Oracle engines now run out-of-process in NativeAOT driver-host sidecars (`justybase-driver-host-mysql` / `-duckdb` / `-oracle`) installed on demand instead of being linked into the application. The plugins speak the shared `JustyBase.DriverIpc` protocol (stdio managed / TCP attach) through a remote ADO.NET connection, so the installers no longer ship `duckdb.dll`, ODP.NET or the MySQL driver. Install or remove an extension from the new settings page; without it, connections of that engine report a clear "install the extension" hint. On Oracle, LONG-typed `DATA_DEFAULT` arrives empty over IPC (ODP.NET's `InitialLONGFetchSize` setter faults under NativeAOT trimming); DDL generated through `DBMS_METADATA` is unaffected.

### Changed

- Single shipping build: the Full/Slim build matrix is gone from the Windows/Linux/macOS packaging scripts and the release workflow. Every build compiles the same composition (Db2, Access, Postgres, SQL Server, DuckDB, Excel and Oracle plugins plus AI/FIM); heavy engines still require their optional driver-host extension, so none of the heavy database drivers are linked into the application. For migration the Windows installer also publishes the same build to the legacy `win-slim` Velopack channel, so existing Slim installations keep receiving updates and can switch to `win` from Settings.
- The animated Lottie splash was replaced with a static logo (`Avalonia.Labs.Lottie` and the animation assets removed; third-party inventory shrinks accordingly).

### Fixed

- Settings → Database extensions no longer duplicates rows after installing or removing an extension: the refresh marshals to the UI thread and updates the observable collection in place, and install/remove commands guard against concurrent execution.

## [1.5.0-rc.1] - 2026-12-13

Release candidate for the shared-core consolidation cycle (Etapy 1–3), the MCP server, and the built-in chat removal. Local installer artifacts built and smoke-tested on installed copies (Full + Slim); multi-platform GitHub release not yet cut.

### Added

- MCP server: run the app with `--mcp` to expose read-only tools (saved connections, schema browsing, guarded SELECT execution, EXPLAIN, SQL analysis) to external AI agents such as Claude Code, Codex, OpenCode and Copilot. Enable it in Settings -> MCP Server (or set `JUSTYBASE_MCP=1`), optionally restrict it to an allowlist of connections, and copy ready-made client configuration snippets from the same page. Data-changing statements are rejected by design.

- Connection safety modes: every saved connection can be marked Normal, Read-only or Production (plus a Dev/Test/Prod display tag and a WHERE requirement for mutations). Read-only connections reject mutating statements before they reach the engine (PostgreSQL/SQLite also get a server-side read-only session), production connections ask once per run with classification counts and a SQL preview, and the effective mode is shown as an editor chip and a `[PRODUCTION]`/`[READ-ONLY]` document-title prefix. The same gate applies to AI chat executions (actor `ai`). See [docs/SAFETY_AND_AUDIT.md](docs/SAFETY_AND_AUDIT.md).
- Audit log: every executed or blocked statement is recorded in a local SQLite `audit.db` (timestamp, actor, connection, statement class, fingerprint + length instead of SQL text, duration, rows affected, redacted error, per-run correlation id; 90-day retention), browsable in the new **Audit Log** document (toolbar button or Ctrl+Shift+A) with free-text and correlation filters. See [docs/SAFETY_AND_AUDIT.md](docs/SAFETY_AND_AUDIT.md).
- Result charts: the results toolbar gained **Chart**, which opens any result as a line/bar/pie/scatter chart document with auto-detected axes (date/text category + numeric series, text-number sniffing, stride sampling for huge results).
- Explain plan tree: **Explain tree** in the results toolbar and **Explain plan tree** in the schema menu parse textual EXPLAIN output (PostgreSQL arrow plans, indented Netezza plans) into a tree document with timing summary lines, falling back to raw lines when there is no structure.
- Schema diagram: table positions are now saved per connection/database/schema and restored on open, catalog column types are preserved, and the diagram toolbar exports DBML, SVG and PNG.
- Schema compare: **Compare schema with another connection…** in the schema menu builds a reviewable migration script (CREATE missing objects, commented DROPs for extras, both DDLs for changed objects) and opens it in a new tab targeted at the destination connection.
- Column profiles: **Column profile** in the schema menu shows per-column row/null/distinct/min/max statistics from one aggregate pass, with on-demand top-10 values per column (skipped on Access, which has no COUNT(DISTINCT)).
- Result grid columns can be pinned to the left with the new header pin button. Pinned columns render in a frozen block that shares one vertical scroll with the rest of the grid, so wide results keep their identifying columns visible without a second copy of the data.
- Column headers can be dragged by the grip on their left edge: dropping on the grouping panel adds a grouping level, dropping on another header of the same block reorders the columns. A floating label follows the pointer while dragging.
- Multiple aggregates for one column now stack on separate lines in the summary strip; every line stays right-aligned with its column.
- The result grid context menu gained the self-contained actions from the VS Code result grid: copy the cell value or column name, copy the right-clicked row as TSV/Markdown/JSON/SQL INSERT, sort ascending/descending, filter by the cell value, clear that column's filter and hide the column (the left panel stays in sync). These act on the cell that was right-clicked.
- The schema tree shows table/view/column comments, and schema search groups matches by object type.
- Opt-in Windows DWM flip-model swapchain for Avalonia 12.2 (`Win32PlatformOptions.UseCompositionSwapChain`), enabled with `JUSTYBASE_COMPOSITION_SWAPCHAIN=1` and off by default until the smoke test in `docs/GRAPHICS_COMPOSITION_SWAPCHAIN.md` passes. `JustyBase.Screenshot` and the headless tests are not affected.
- Column-type inlay hints: qualified column references such as `e.SALARY` show their cached catalog type inline (muted, non-editable text) and disappear as soon as the document changes, until the debounced analysis publishes the new positions. Powered by the shared `NzInlayHintService` (metadata types, alias/statement resolution, range filter and cancellation).
- Completion ranking learns from accepted items: the editor records accepted engine completions in `completion-usage.json` (bounded frequency + recency) and feeds them to the shared engine as an intra-tier tie-breaker. A corrupt or stale sidecar never breaks completion.
- Lint quick fixes now come from the engine's production action metadata: the context menu labels each action **safe** or **review**, applies only its minimal text edits instead of replacing the whole document, keeps the caret on the edit, and refuses to apply when the document changed after analysis.
- Local SQL ghost text: while typing an identifier the editor shows the remaining characters of the best catalogue completion inline (muted, no AI model). Tab accepts, Escape dismisses, typing clears it, and it never renders inside strings, comments or mid-word. Enabled by default under **Settings → Editor behavior → Local SQL ghost text**; in AI builds it also fills in whenever embedded FIM is off or returns nothing.
- Workspace symbols stay live: unsaved edits reach Quick Open (`@`) after a short idle, an open buffer is never overwritten by a folder rescan, closing a tab releases it back to the disk version, and prefix matches now outrank substring matches across symbol kinds.
- Workspace-aware Go to Definition: F12/Ctrl+click on a table, view or CTE name that has no local alias/CTE target now looks up `CREATE TABLE/VIEW/PROCEDURE/SEQUENCE/SYNONYM` (and CTE) definitions in the symbol index, opens the defining file and places the caret on the name. Ambiguous names point to Quick Open instead of guessing. Qualified references index only the final relation name, so schema/database segments no longer pollute symbol search.
- Rename now reports a blocked rename (capture risk or unsafe dialect spelling) instead of silently doing nothing, and leaves the caret on the first renamed occurrence.
- JOIN knowledge: after a completed JOIN target (`... JOIN CUSTOMERS C `) the completion list now offers ready-made `ON O.CUSTOMER_ID = C.ID` continuations from declared foreign keys, including the reverse direction and composite keys.
- Oracle live-test harness (Phase 0 of the Oracle roadmap): `scripts/test-oracle-live.ps1` provisions an ephemeral Oracle 23ai Free container in WSL (loopback only) and runs the sibling parser/linter live suite plus new Avalonia driver live tests (`Category=OracleLive`) with `ORACLE_LIVE_TEST_REQUIRED=true`, so configuration gaps fail instead of skipping. Numeric Oracle version detection (`OracleVersionInfo`: 12.2 `DEFAULT_ON_NULL`, 18c `ALTER SYSTEM CANCEL SQL`, 23ai `BOOLEAN`/`INTERSECT`/`EXCEPT` gates) replaces the previous lexicographic version comparison, and measurable promotion gates are recorded in [docs/PLUGIN_CAPABILITIES.md](docs/PLUGIN_CAPABILITIES.md).
- Oracle catalog and DDL overhaul (Phase 1): the driver now loads a filtered, commented catalog (tables/views/materialized views/procedures/functions/sequences/synonyms/indexes/triggers with `VALID`/`INVALID` status), full Oracle column types (`NUMBER(p,s)`, CHAR/BYTE semantics, `TIMESTAMP(p) TZ`, identity markers, real defaults), foreign keys, routine argument signatures and `DBMS_METADATA` DDL for every browsable object type (including packages and function-based indexes), plus Oracle-valid CTAS, recreate and procedure-call templates. A new Materialized Views schema group is gated by the `SupportsMaterializedViews` capability. Verified live against the Phase 0 container harness.
- Oracle connection and execution polish (Phase 2): connections are built per-connection from explicit Oracle options (connect-string override, TNS admin/wallet directories, DBA privilege role, SID addressing, current schema and NLS session parameters) with no process-global `OracleConfiguration` mutation, and the saved port is honored. After PL/SQL blocks, buffered `DBMS_OUTPUT` lines are drained into the output log (`SET SERVEROUTPUT ON/OFF` is handled), PL/SQL compile failures surface `ALL_ERRORS` diagnostics with editor error positions, SQL*Plus `DEFINE` and `&name`/`&&name`/`&1` substitution prompting works in Oracle documents, and the driver exposes cross-session `ALTER SYSTEM CANCEL SQL` (18c+) used by the session tooling. The Oracle statement scanner now keeps DECLARE sections and CREATE PACKAGE/PROCEDURE units in one statement.
- Oracle PL/SQL authoring depth (Phase 3, in the shared `JustyBase.NetezzaSql` parser): CREATE units are analyzed structurally (declarations, RECORD/collection types, parametric cursors, nested subprograms, labels) with strict rejection of malformed forms, while anonymous blocks keep the lenient token-range behavior. Scope diagnostics now cover standalone SELECTs, unused variables/cursors, unassigned OUT parameters, missing FUNCTION returns, unknown RECORD fields (`ORA006`) and invalid subscripts (`ORA007`), including column validation of SQL embedded in blocks. Adds the `ORA005` NULL-comparison lint rule, PL/SQL pseudo-types and fuller builtin signatures in the Oracle authoring catalog, Oracle shared-corpus conformance coverage (74/74 accepted cases), and a parser performance guard (construction ×1000 < 1 ms; representative parse ×50 in 26 ms).
- Oracle explain, tuning and operations (Phase 4): EXPLAIN PLAN through a managed `PLAN_TABLE` (created on demand, serialized per driver instance) with DBMS_XPLAN readback, EXPLAIN ANALYZE actuals via `DBMS_SQL` + `GATHER_PLAN_STATISTICS` rendered into the explain tree, cached-plan lookup by SQL_ID, and ORTA-001…007 tuning hints appended to schema explain output. The explain tree now parses the Oracle pipe format including A-Rows/A-Time actuals. Schema maintenance gains `DBMS_STATS` gathering and `ALTER TABLE MOVE` with index rebuilds, and the session monitor covers Oracle sessions from `V$SESSION` with deferred kill and SQL cancel actions.
- Oracle schema depth and result fidelity (Phase 5): the schema tree now exposes Packages and Object types groups, table partitions/subpartitions nest under their table, and Oracle lists tablespaces (falling back to the user-visible tablespaces when `DBA_TABLESPACES` is not granted). Materialized views gain a **Refresh** action that opens `DBMS_MVIEW.REFRESH`, and DDL designers cover Oracle index/partition/package/sequence templates, including package spec+body in one script and metadata-driven `ALTER TABLE … ADD PARTITION`/`ADD SUBPARTITION` output. Result rows materialize CLOB/NCLOB as strings and BLOB/RAW as byte arrays so LOB columns display and export correctly.
- Oracle 19c version matrix and **advanced** maturity (Phase 6): the live harness now accepts any image/SID and auto-detects CDB vs non-CDB (`V$DATABASE.CDB`), provisioning either a discovered PDB or the SID without `ALTER SESSION SET CONTAINER`; the 19c EE 19.3 non-CDB run passes the sibling parser/linter suite 14/14 and the driver suite 16/16 under the privileged variant. The only version-specific divergence was ODP.NET on 19c rejecting a trailing semicolon on `ALTER TABLE … MOVE` (ORA-14133); the live splitter now strips the terminator like the editor runner, while generated scripts keep their SQL*Plus terminators. Oracle's capability matrix row moves from experimental to advanced; 23ai CDB/PDB evidence remains the reference for PDB resolution.

### Changed

- AI chat removed: the Copilot/Codex/OpenAI-compatible chat backends, embedded chat and the AI Chat dock panel are gone. FIM inline completion on the local llama-server model is unchanged and now the only built-in AI surface; use the MCP server (above) to give external agents access to your connections and schema.
- Replaced ProDataGrid with TreeDataGrid 12.2.0 across the application. The result grid is now `Controls/ResultGrid/ResultGridControl` (sorting, grouping, column filters, aggregates, find, pinned columns, row details), and the remaining tool lists use plain Avalonia `ListBox`/`TreeView`/`TreeDataGrid` hosts. ProDataGrid package references, adapter services, XAML behaviors and their tests were removed; `ResultGridGroupingFactory` keeps only the AOT-safe grouping helpers.
- Expanding or collapsing a group in the result grid now only re-reads the rows in the viewport. The grid keeps one group index per grouping and exposes it through `VirtualResultRows`, so a click no longer re-filters, re-sorts or materializes the whole result: 200 000 rows expand with fewer than two thousand realized row objects.
- Group headers are anchored at the grid's left edge instead of the grouped column, and nested levels are indented. Grouping now freezes the outermost grouped column (moving it to the left) so its header cannot scroll out of view; the frozen width grows to fit the label and `DateTime` keys show only the date.
- Grouping chips in the GROUP BY panel can be dragged onto another chip to change the grouping order; the new order also moves the automatic freeze to the new outermost column.
- The floating label used while dragging a column header now lives in a top-level popup anchored to the window, so it stays visible above the GROUP BY panel and follows the cursor on every move (Avalonia 12 freezes `PlacementMode.Pointer` at its opening position).
- Schema search now matches columns by their parent table/view as well as by their own name, searches object comments and multi-word queries require every word to match (so `dim id` finds the ID column of `DIMDATE`). Matches are highlighted in the Name and Parent columns, the row list gained a Parent column, a status line reports match/definition counts and an empty state explains a search that found nothing. The filter panel now exposes parent, comment, owner and database filters (previously only in the view model), and Enter/F4 reveals the selection, Ctrl+F focuses the query and Esc clears it. Definition search also covers functions and triggers, and groups keep their expanded state when the result set changes.
- The "go to column" box was replaced by a hideable left column panel modelled on the VS Code result grid. It lists every column with a type badge, finds columns by name, toggles visibility (All/None), and scrolls to a column when its name is clicked. Clicking a hidden column's name reveals it again. Rows can be dragged by the grip to reorder columns, and the panel mirrors the grid's current column order. The result toolbar is now a compact, uniform strip of icon buttons; the column-panel toggle is an icon placed before the search field.
- Selected-cell statistics show `Sum`/`Min`/`Max` for numeric selections and `Count`/`Distinct` for text or mixed ones.
- Result grid rows are 23 px and column headers 24 px; the schema tree and schema search use the same 12 px font and 22 px rows, and the Filter/Summary flyout tabs have breathing room between them.
- The Filter/Summary tabs of the column header flyout are a compact 22 px strip with a flat active underline instead of tall filled buttons.
- Clicking a column header sorts the column again (the TreeDataGrid migration had left the click path connected to a button the header no longer renders). Dragging the header grip still reorders or groups without triggering a sort.
- Avalonia properties across the result grid and AI chat views now use the Avalonia 12.2 `[GeneratedStyledProperty]`/`[GeneratedAttachedProperty]` source generators instead of hand-written `AvaloniaProperty.Register`/`GetValue` boilerplate (`SqlResultsView`, `ChatMarkdownView`, `AiChatMessageBubble`). Generated `*Property` fields keep the existing names, so XAML bindings, static class handlers and existing `SetValue`/`GetValue` call sites are unchanged; `ChatMarkdownView.MarkdownText` keeps its null-to-empty normalization through a generated coercion callback.
- Result-grid services moved from `Services/DataGrid` to `Services/ResultGrid`, and `IDataGridClipboardService`/`DataGridClipboardService` became `IResultGridClipboardService`/`ResultGridClipboardService`. `ResultGridMigrationGuardTests` now scans the repository and fails when any `ProDataGrid`/`Avalonia.Controls.DataGrid` package reference, control or type reappears in production sources.

### Fixed

- Schema search no longer leaves an empty strip left of the query box. The box was stretched with `MaxWidth="240"`, so Avalonia centred it inside the star column and the gap grew with the pane; it now starts at the pane edge and fills the free width.
- **Explain tree** now rejects results that are not EXPLAIN output (more than one column, or a non-text first column) and explains what to run instead of rendering the first column as plan lines. A single-column plan the parser cannot structure shows a **No plan structure detected** hint above the raw output.
- The connection safety gate now splits single-command batches (`Ctrl+F5`, export modes) before classifying them, so `SELECT 1; DROP TABLE t;` can no longer slip past a read-only connection behind the leading read. Control commands (`@sleep`, `@extract`, `@compress`, `@change_connection`, `declare &var`) are treated as non-SQL and `@expCsv`/`@expXlsx` wrappers are classified by their inner query. AI executions use the same split, server-side read-only session and SQL preview.
- A production run asks for confirmation once per connection instead of once per statement (and once more only when `@change_connection` switches to another production connection). The WHERE requirement now only counts a top-level `WHERE`, so `UPDATE t SET c = (SELECT … WHERE …)` is still blocked, and `MERGE` (scoped by `ON`) is no longer rejected by that rule.
- The connection dialog stores the WHERE rule as automatic (null) or explicit on/off, so a production connection can opt out or a normal connection can opt in without the setting collapsing back to the default on save.
- Column profiles skip JSON/XML/LOB/geometry columns instead of failing the whole aggregate and list the skipped columns; the audit viewer coalesces bursts of events; read-only sessions are restored after auto-reconnect; and EXPLAIN/column-profile queries are audited as `user` reads.
- Schema diagram DBML export quotes multi-word catalog types and emits composite primary keys/FKs as `indexes` and composite `Ref` lines; PNG export renders the full diagram at exact coordinates (no auto-fit shift) and caps bitmap dimensions.
- The summary strip no longer reserves an empty 27 px row when nothing is aggregated; it appears only when an aggregate is selected and grows with stacked aggregate lines.
- Resizing a pinned/frozen column no longer leaves a gap or overlaps the scrollable grid: the frozen split is now sized from the realized column width instead of the configured one.
- Schema search groups now start collapsed, so a broad search no longer floods the tool with thousands of expanded rows.
- Selecting an aggregate no longer hides the whole table behind the sum. The layout now keeps two rows at all times (the summary row starts at height 0); replacing the row collection with a different count left `Grid.Row=1` arranged over the grid.
- Double-clicking a group name now expands/collapses that group. The previous single-click handler fired twice on a double click and appeared to do nothing; the expander arrow still works on a single click.
- The GROUP BY bar no longer occupies a permanent strip: like the VS Code result grid it appears only while a column header is being dragged (as a drop target) or when grouping is active, and hides again otherwise.
- Schema tree and schema search use a tighter per-level indent (8 px instead of the Fluent default 16 px), so deep connection/schema/table hierarchies stay readable in the narrow tool pane. The chevron chrome is tightened through a shared compact `TreeViewItem` theme (`Themes/CompactTreeViewItemTheme.axaml`, also used by Outline): the Fluent template binds the chevron margin with `StaticResource`, so the earlier margin resource never reached the template and every row — leaves included — lost 36 px before its content.
- The import panel's Columns list is compact again: it uses a plain ItemsControl instead of padded ListBoxItem containers, with 24 px rows and 12 px text matching the preview grid, so 31 columns fit on screen. The preview grid now has a gap below the PREVIEW panel header instead of its column headers crowding the label.
- Removed a leftover debug progress message that printed the whole pipe-joined type list (`--BIGINT|NVARCHAR(20)|…`) into the import panel's status label, overlapping the PREVIEW header. Long progress messages are now ellipsis-truncated.
- The schema context menu is split into named submenus — DDL & scripts, Inspect data, Table design, Maintenance, Distribution & statistics, Import / export and Dependencies — instead of one long flat list. "Drop object" stays a single top-level action after a separator; engine capability filtering removes any group whose actions are unsupported.

## [1.4.5] - 2026-11-15

### Fixed

- Grouping a result grid no longer collapses every row into a single `<NULL>` group in the Native AOT Windows build. `DataGridPathGroupDescription` resolves `Fields[index]` through reflection that the trimmer removes, so the grid fell back to using the row object as the group key and rendered `TableRow.EMPTY_NAME_PLACEHOLDED` as `<NULL>`. Grouping now uses `ResultGridGroupingFactory`, which reads the column through a compiled delegate and keeps NULLs in one shared sentinel group.
- Grouping a result grid no longer throws `InvalidCastException` when the reported column `TypeCode` disagrees with the runtime values (for example `Int32` values in a column typed as string). Grouped rows are ordered by the runtime value instead of a typed cast.

## [1.4.4] - 2026-11-15

### Changed

- Nullable migration finished: `source/JustyBase` now compiles with full `Nullable=enable` (flow analysis), and every nullable warning was resolved with real null guards instead of suppressions. Shared dialog helpers (`ShowDialogOrShow`) keep modal behaviour when a main window exists and degrade to non-modal windows in designer/headless paths.
- `IHotDocumentVm.FilePath`/`ResetFontStyle`, `TableRow.Fields` and `IDatabaseSchemaQueryService.IsItemSourceContains` now express their real nullability (`string?`/`object?[]`/`Regex?`).
- Bumped `GitHub.Copilot.SDK` to 1.0.34, `LiveMarkdown.Avalonia` to 2.7.0 and `JustyBase.Db2.IBMCompat` to 0.1.0-alpha.5 (`THIRD_PARTY_NOTICES.md` regenerated).

### Fixed

- Comment lines / rename commands, font reset, results export, schema search, file explorer pickers and the AI chat schema tools no longer hit null-reference paths when the editor, window or database service is not ready.
- Restored `CascadingDistinctValueFilterContext.PropertyPath`, which a refactor had dropped from the constructor while the field stayed `readonly`-unassigned, so column filters silently lost their property path.
- Restored the SQLite database icon in the schema tree (`DatabaseIconConverter` lost `_sqliteIcon16` and assigned the table bitmap twice).
- Reattached `ResetFontStyle` when a document's editor is recreated, so a reused tab applies the configured font again.

## [1.4.3] - 2026-11-15

### Fixed

- Large Netezza result sets no longer open a new result tab for every 500-row block: row blocks of the same query are appended to the grid that is already loading.
- The schema tree shows its "Loading…" row only when a node takes longer than about 120 ms to load, and applies the requested expansion once the children arrive instead of requiring a second click.

## [1.4.2] - 2026-11-15

### Security

- CI now fails on any known vulnerable NuGet package (`dotnet list package --vulnerable --include-transitive`), and `NU1902`/`NU1903` are build errors.
- Pinned `System.Security.Cryptography.Pkcs` 11.0.0 to remove the vulnerable 8.0.1 build pulled transitively by `Oracle.ManagedDataAccess.Core` (GHSA-846f-f764-76mx, GHSA-2fmv-rv2c-59x7).
- Releases publish a `SHA256SUMS` manifest covering every uploaded artifact. Authenticode signing and macOS notarization remain future work.

### Added

- `THIRD_PARTY_NOTICES.md`, generated from the production dependency graphs by `scripts/generate-third-party-notices.ps1`, with an **About → Third-party notices** dialog in the application.
- CI gates for `dotnet format --verify-no-changes` (whitespace and style) and a Linux build of the application.
- Definition index with lexer-aware "Find usages", three-level impact analysis and definition search (line numbers and snippets; shared by Schema Search)
- Db2 LUW session monitor via `SYSPROC.MON_GET_CONNECTION` with `FORCE APPLICATION` termination
- Cross-connection table copy dialog with column mapping, target table creation and streamed parameterized inserts
- JSON, XML, TSV and SQL INSERT result exports, plus schema "Export DDL + data…" scripts
- Live Db2 host-layer tests (tree, capability-gated menu, DDL) and the sibling Db2 parser/linter live test project in `JustyBase.slnx`
- Db2 lint rules renamed to `DB2L001`–`DB2L008` to avoid collisions with Rust language diagnostics
- Postgres driver in the Slim variant (now Netezza + SQLite + DB2 + Postgres, still no AI)
- MySQL driver in the Slim variant (now Netezza + SQLite + DB2 + Postgres + MySQL, still no AI)
- Result store rework: a shared 4 GiB memory budget, spill after 250,000 rows (or when the budget is full), typed SQLite columns with exact decimals, SQL-driven paging/sorting/filtering, grouping only after a budget-checked materialization, a 2 GiB disk quota that keeps already-written rows, a 64 MiB LRU page cache, and startup cleanup of orphaned spill files ([docs/RESULT_STORE.md](docs/RESULT_STORE.md))
- Spill-aware export and clipboard: a streaming `SpillResultReader` feeds CSV/TSV/JSON/XML/Parquet/SQL/Excel and "copy all rows"/HTML, so large results are no longer truncated to the visible page
- Spill filtering, sorting, paging and grouping now run their SQLite work off the UI thread with serialized, versioned operations that discard stale pages
- Progress reporting and a **Cancel export** action for long-running result exports; cancelling removes the partial file and restores the result status
- Settings → Others → **Distribution variant** switches an installed Windows build between Full (`win`) and Slim (`win-slim`); the other variant is downloaded with an explicit channel (downgrades allowed) and applied on restart, keeping connections, settings and open files

### Fixed

- Cleared the remaining `CS8604`, `CS8601` and `CS8765` nullability warnings across the application, editor, Netezza plugin, importer helpers and tests.
- `.editorconfig` section globs now use `folder/**`; the previous `folder/**/*.cs` pattern skipped files directly in the folder, so the documented test-project suppressions never applied (685 `CA1707` warnings).
- README no longer claims ProDataGrid 12.0.5 or .NET 10; both were stale.
- Excluded the non-shipped UCanAccess console utility from the production third-party notice scan so CI only requires restored assets for shipped projects.

## [1.4.1] - 2026-11-07

### Added

- Windows Velopack installer for the Slim variant on its own `win-slim` update channel (same `JustyBase` package id, channel-suffixed assets)

## [1.4.0] - 2026-11-07

### Added

- Slim release variant (Netezza + SQLite + DB2 only, `EnableAi=false`, static splash): portable ZIPs for Windows, Linux and macOS plus a Windows Velopack installer on its own `win-slim` update channel via `publishWindows.bat` mode 2 / `scripts/package-windows.ps1 -Slim` / `publishLinux.sh --slim` / `publishMacOS.sh --slim`
- Full release variant now includes every database driver (Oracle, MySQL, DuckDB) with AI chat on all platforms
- `EnableLottie` build flag and `LOTTIE` constant; `LiveMarkdown.Avalonia` now follows `EnableAi` with runtime-loaded styles (`App.LiveMarkdown.cs`)

### Removed

- Light Windows package variant (replaced by Slim)

## [1.3.20] - 2026-10-17

### Added

- Excel File SQL plugin for querying `.xlsx` and `.xlsb` worksheets as SQL tables, plus multi-result export to separate `.xlsx`/`.xlsb` worksheets
- Microsoft Access plugin using the local `JustyBase.UCanAccessCs` provider, including the Access SQL dialect and read-only connection option
- Root MIT `LICENSE` (+ EN/PL copies), restored `CONTRIBUTING.md`, `SECURITY.md`, `CHANGELOG.md`
- `docs/ARCHITECTURE.md` — public layering and SQL run overview
- ProDataGrid 12.0.5 NuGet dependency
- Velopack updates now use GitHub Releases directly; the feed URL remains fixed to the public JustyBase repository
- ISP split: `IDatabaseConnectionInfo`, `IDatabaseSchemaQueryService`, `IDatabaseDdlTextService` under umbrella `IDatabaseService`
- Portfolio tests: product Avalonia headless smokes, `SqlResultsViewModel` / `SqlFoldingStrategy` / Sqlite smoke, formatter/linter goldens
- `SqliteProductPipelineTests` — connect → run → results → CSV export without Netezza (via `DatabaseServiceHelpers` + Microsoft.Data.Sqlite)
- `docs/PLUGIN_CAPABILITIES.md` — stable / experimental / stub matrix for DB engines
- `DatabaseServiceRegistry` — instance-owned connection cache/factories; DI singleton via `IDatabaseServiceResolver`
- `ProductionExceptionHandlingGuardTests` — static guard forbidding empty catch blocks and capping broad `catch (Exception)` in production code
- `DatabaseService.SqlHelpers` — shared `EscapeSqlLiteral`, `EnsureSqlStatement` and `AppendSqlStatements` helpers used by Postgres/SQLite/DB2 plugins
- `SqlResultsViewModel.GridInteraction` — grouping, filter-search, single-column sort and selection statistics moved out of `SqlResultsView` code-behind
- `IDataGridClipboardService.BuildCopyWithHeadersText` — selection-aware clipboard text builder extracted from `SqlResultsView`
- `SqlResultsViewModel.Export` — `ExportAllResults` / `ActionFromButton` split into their own partial file; the clipboard text itself is now built by `IDataGridClipboardService.BuildSelectedCellsColumnText` / `BuildSelectedRangeText` / `BuildRowValuesText`
- `IResultGridColumnReorderService` — column drag/reorder rules (`CanReorderHeaders`, `CalculateNewDisplayIndex`) extracted from the header drop handler in `ColumnHeaderFactory`
- `SqlResultsView.Columns.cs` — DataGrid column construction and header template moved out of `SqlResultsView.axaml.cs`
- `ResultGridColumnSortRules` — sort-glyph toggle and "only columns with a `CustomResultComparer` participate" extracted from `ResultDataGrid_Sorting`
- `ResultGridRowHeaderRules` — 1-based culture-aware row numbering, `odd-row` striping and the group item-count format extracted from `DataGrid_LoadingRow` / `DataGrid_LoadingRowGroup`

### Changed

- Publish scripts use repo-relative paths (no machine-specific roots)
- Netezza/UCanAccess libraries are now **required** sibling checkouts referenced as projects; the NuGet fallback (`UseLocalJustyBaseLibraries` / `JustyBaseNetezzaLibsPackageVersion`) was removed. GitHub Actions workflows check out `justybase/JustyBase.NetezzaSql` and `justybase/JustyBase.UCanAccessCs` next to `JustyBase` before restore/build
- DB2 driver now resolves exclusively from the `JustyBase.Db2` + `JustyBase.Db2.IBMCompat` NuGet packages (default `0.1.0-alpha.1`); the local `../cs-db2` sibling checkout and the `UseLocalDb2Driver` switch were removed
- Windows release packaging switched to self-contained Native AOT (`aot-self-contained` variant, `PublishAot`/`PublishTrimmed`); Linux/macOS remain self-contained ReadyToRun
- Release packages are built with `-p:CopilotSkipCliDownload=true`, so the native GitHub Copilot CLI runtime (~200 MB) is no longer bundled; the Copilot AI-chat backend uses a separately installed `copilot` CLI on `PATH` (or `JUSTYBASE_COPILOT_COMMAND`). When the CLI is missing the AI Chat panel now shows an actionable install hint with a **Check again** button.
- `JustyBase.Ai` defaults to `CopilotSkipCliDownload=true`, so local development builds also omit the Copilot runtime unless overridden with `-p:CopilotSkipCliDownload=false`.
- README quick start, badges, dependency notes, and honest multi-DB maturity labels
- README Tests section notes Cobertura coverage CI artifact
- `ViewLocator` takes `IServiceProvider` (registered from `App` after DI build)
- Partial ViewModels moved out of `ViewModels/Shared` into `Documents/` / `Tools/` (`AddNewConnectionViewModel.Connection`, `DbSchemaViewModel.Schema`, `SchemaSearchViewModel.Search`)
- Extracted `SqlDocumentViewModel.RunStatus`, `SqlCodeEditor.Folding`, and `DatabaseService` Schema/Ddl/Import partials
- App services/VMs prefer `IDatabaseServiceResolver` over static cache helpers
- Renames: `ProcedureCachedInfo`, `ParquetFileWriterFromDataReader`, `GetKeyUniqueCodeText`, `Public.Lib.Services`
- Renames: `HandleExceptions`, `SqlParameterViewModel` / `SqlParameterWindow`, `PipeCommunicationService`, `ThinkSuppressingChatClient`
- Split `SettingsViewModel` into domain partials (`SettingsViewModel.Fim.cs`, `.EmbeddedChat.cs`, `.AiChat.cs`)
- Split `AiChatViewModel` into domain partials (`AiChatViewModel.Tooling.cs`, `.Backend.cs`, `.Composer.cs`)
- Postgres/SQLite/DB2 plugins now reuse the shared SQL helpers instead of local copies
- `SqlResultsView` reduced to a thin adapter; grid-interaction logic delegated to `SqlResultsViewModel` and the `IResultGrid*Service` services
- `SqlResultsView.MoveGroup` validates the drag through `IResultGridGroupingDragService.TryCreateMoveRequest` (previously injected but unused)
- `SqlResultsViewModel` now takes `IDataGridClipboardService` so export/toolbar actions can reuse the tested text builders
- Fixed `JustyBase.HeadlessTests` compile error (`ContentReplacement` was missing its `Changes` argument), so the product smoke tests build and run again

### Fixed

- `DatabaseSearchScopeHelper.ResolveDatabaseOrFirst` now treats a blank requested database (`""`/whitespace) as unqualified and falls back to the first/active database, instead of returning an empty name that never matches
- SQL completion hydrates columns for a `.`-qualified relation when its schema snapshot is still empty, even if a partial engine list already contains column items

### Security

- Removed hardcoded Velopack/Object Storage pre-auth URL from source; documented rotation steps in `SECURITY.md` (invalidate any historical preauth token in Oracle Object Storage)
- Connection passwords now migrate to the OS secret store (Windows Credential Manager, Secret Service via `secret-tool` on Linux, Keychain on macOS) with transparent file fallback; the credentials file becomes metadata-only (format v2) with a one-time `.pre-keychain-*` backup and rotating `.bak.1..3` generations. Downgrade note: a build that only understands v1 restores passwords from `.bak.1`, but a pre-versioning build cannot read the v2 envelope — keep a `.bak`/export if you plan to roll back across many versions
- `LoginDataDic` now returns snapshot copies (no more shared mutable credential state); service cache keys are case-insensitive; settings-only changes persist via `SaveAppConfig()` without rewriting the credentials file

## [Prior]

See [GitHub Releases](https://github.com/justybase/justybase/releases) for packaged builds and release notes.
