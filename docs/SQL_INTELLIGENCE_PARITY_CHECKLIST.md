# SQL intelligence parity checklist (Avalonia ↔ Lite)

Use the same NZ script in Avalonia and Lite. Packages: `JustyBase.NetezzaSqlParser` **0.2.0-preview.6** / `JustyBase.Netezza` **0.2.0-preview.5**.

## Automated

- [x] Package quick-fix matrix (`LintCodeActionTests`, `NzLintCodeActionsParityTests`)
- [x] Adapter + prefetch contract (`MetadataPrefetchAndAdapterParityTests`)
- [x] Avalonia completion merge policy (`SqlCompletionProviderLegacyPolicyTests`)
- [x] Avalonia Fix-all / InsertText / schema sync unit tests (see `SqlIntelligenceParityHostTests`)

## Manual (same script)

1. `SELECT * FROM sch.tbl` → NZ001; expand with schema when columns cached.
2. `DELETE FROM t;` / `UPDATE t SET a=1;` → NZ003/SQL044 / NZ002/SQL043; Fix / Fix-all safe.
3. `CREATE TABLE t AS SELECT 1;` → NZ011/SQL045; DISTRIBUTE ON RANDOM.
4. `UPDATE t AS x SET a=1` → NZ012/SQL046; remove AS.
5. NZPLSQL `ELSEIF` → NZP012 → `ELSIF`.
6. After connect (no manual Refresh): `FROM schema.` lists tables; `alias.` lists columns (lazy hydrate if ≥500 objects).
7. Diagnostics: **Fix all safe**; caret context menu on marker.
8. Settings → SQL Linter: Off / Warning / Error for NZ001, NZ002, NZ003, NZ011.
9. After analysis: `SELECT e.SALARY FROM EMPLOYEES e` shows the cached column type as muted inlay text after `e.SALARY`; editing hides stale hints immediately.
10. Type `SELECT * FROM DIM` then accept `DIMDATE`; the next request puts `DIMDATE` above equally matching tables. Issues with a fix show **safe**/**review** in the caret quick-fix menu, and applying one edits only the affected span.
11. `SELECT * FROM ORDERS O JOIN CUSTOMERS C ` (trailing space) offers `ON O.CUSTOMER_ID = C.ID` from the declared FK; typing `O` after the target filters straight to it.
12. Type `SELECT * FROM EMP` and pause: `LOYEES` appears as muted ghost text, Tab accepts, Escape dismisses. Toggle it under Settings → Editor behavior → Local SQL ghost text.
13. Ctrl+P → `@`: symbols from unsaved buffers appear after ~1s; a prefix match (e.g. `cust`) ranks above a merely containing alias, and a folder refresh never replaces an open buffer's symbols with the saved file.
14. In a query file, put the caret on a table that is defined by `CREATE TABLE` in another workspace file and press F12: the defining file opens at the name. With two definitions, a message points to Quick Open (`@name`). Renaming a symbol to a name that would capture another reference shows a blocked-rename message.

## Intentional gaps

- NZP021: not in Lite automatic Problems set — documented in `NzProcedureRules.cs`.
- Query-flow / CTE refactor, SAS macros, explain graph, VS Code Problems webview — out of scope.
