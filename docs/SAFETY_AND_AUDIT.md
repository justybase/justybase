# Connection safety and audit log

Every saved connection carries a **safety mode** (connection dialog →
Safety), an optional environment tag, and an effective WHERE requirement:

| Mode | Behavior |
|---|---|
| Normal | No guard beyond the existing dialect risk warnings (UPDATE/DELETE without WHERE, DROP, …). |
| Read-only | Statements classified above read (write/destructive/admin) are rejected **before** they reach the engine. Where the driver declares `SupportsReadOnlySession` (PostgreSQL, SQLite) the session is additionally switched server-side (`SET default_transaction_read_only = on` / `PRAGMA query_only = ON`) and restored before the pooled connection is returned. |
| Production | Mutating statements require a confirmation showing the classification counts, any dialect risk warnings, and a redacted SQL preview. One confirmation covers the whole run for that connection; a later `@change_connection` to another production connection asks again. |

The environment tag (Dev/Test/Prod) is display-only: it is shown as a chip in
the SQL editor toolbar and as a `[PRODUCTION]` / `[READ-ONLY]` prefix in the
document tab title. The WHERE requirement is on by default for production
connections and can be forced on/off per connection; UPDATE/DELETE
without a top-level WHERE clause is then blocked outright.

## Statement classification

`SqlStatementClassifier` (`JustyBase.PluginCommon.Safety`) classifies each
statement lexically — literals, comments, quoted identifiers and PostgreSQL
dollar-quoted bodies are masked first — into Metadata / Read / Write /
Destructive / Admin / AdminDestructive, and flags transaction control and
UPDATE/DELETE without a top-level WHERE. `EXPLAIN ANALYZE <statement>` inherits the
explained statement's class, `SELECT … INTO` is a write, and unknown leading
verbs fail closed as Admin, so a read-only connection never silently runs a
statement shape it does not understand.

The gate runs twice by design:

1. **Orchestration** (`SqlRunOrchestrationService`) evaluates the whole script
   against the selected connection before anything executes. Single-command
   runs (`Ctrl+F5`, export modes) are split before classification, so a
   leading `SELECT` cannot hide a later `DROP` in the same batch. Control
   commands (`@sleep`, `@extract`, `@compress`, `@change_connection`,
   `declare &var`) are ignored, and `@expCsv`/`@expXlsx` wrappers are
   classified by their inner SQL.
2. **Execution** (`SqlExecutionService`) re-evaluates every statement right
   before it runs, which also covers `@change_connection` switches mid-script.

AI chat executions (`ChatDatabaseAccess.ExecuteNonQueryAsync`) use the same
gate with actor `ai` and are audited the same way.

## Audit log

Every executed (and every blocked) statement appends one row to
`audit.db` (SQLite, WAL) in the application data folder
(`%AppData%\JustDataEvo\audit.db`):

- timestamp, actor (`user` / `ai`), connection, database, driver;
- statement class of the most dangerous statement class per statement;
- duration, rows affected (when the driver reports them), outcome
  (`Success` / `Failed` / `Cancelled` / `Blocked`);
- a **fingerprint** of the SQL (whitespace-normalized SHA-256, first 16 hex
  chars) plus its length — the SQL text itself is **never stored**;
- the error message, redacted for password/connection-string assignments and
  truncated;
- a per-run **correlation id** shared by all statements of one run (and by the
  gate decision that blocked the run).

Open the log from the **Audit** button in the main toolbar, the command
palette (**Audit Log**, Ctrl+Shift+A), or `IActiveDocumentManager.OpenAuditDocument(correlationId)`
programmatically. The viewer filters by free text and by exact correlation id
and can copy the selected event as JSON. Events older than 90 days are purged
when the store is created.

Limitations, by design:

- The classifier is lexical, not a full parse: exotic dialect constructs can
  misclassify, which is why unknown verbs fail closed but known read shapes
  (e.g. procedures called with `CALL`) are treated as writes.
- Server-side read-only sessions exist only where the capability flag is set
  (PostgreSQL, SQLite); elsewhere the gate is the enforcement boundary and
  least-privilege database credentials remain the real one.
- Audit extras (error toasts linking straight into the viewer, per-actor MCP
  policies) are intentionally not part of this layer yet.
