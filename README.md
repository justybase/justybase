# JustyBase

<p align="center">
  <img src="pictures/justybase-banner.png" alt="JustyBase — Local-first SQL workspace" width="100%">
</p>

<p align="center">
  <strong>Local-first SQL workspace for IBM Netezza.</strong><br>
  A fast, privacy-minded desktop IDE for querying, exploring schemas, and shipping SQL — with local FIM ghost text and a read-only MCP server for external AI agents.
</p>

[![CI](https://github.com/justybase/justybase/actions/workflows/dotnet-test.yml/badge.svg)](https://github.com/justybase/justybase/actions/workflows/dotnet-test.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-11-purple.svg)](https://dotnet.microsoft.com/download/dotnet/11.0)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D4?logo=windows&logoColor=white)](https://github.com/justybase/justybase/releases)
[![Linux](https://img.shields.io/badge/Linux-x64-FCC624?logo=linux&logoColor=black)](https://github.com/justybase/justybase/releases)
[![macOS](https://img.shields.io/badge/macOS-ARM64-000000?logo=apple&logoColor=white)](https://github.com/justybase/justybase/releases)

## Table of contents

- [Overview](#overview)
- [Why JustyBase](#why-justybase)
- [Features](#features)
- [Screenshots](#screenshots)
- [Workflow demos](#workflow-demos)
- [AI and data privacy](#ai-and-data-privacy)
- [Technology stack](#technology-stack)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [How to build](#how-to-build)
- [Quick verification](#quick-verification)
- [Tests](#tests)
- [Architecture](#architecture)
- [Download](#download)
- [Contributing](#contributing)
- [License](#license)
- [Support](#support)

## Overview

JustyBase is a local-first, cross-platform SQL IDE for IBM Netezza. It brings together a powerful editor, schema exploration, Git-aware workflows, and optional on-device AI assistance—without forcing your SQL workflow into the browser.

## Why JustyBase

If you work with SQL in a desktop environment and want a tool that stays close to the database, keeps the workflow fast, and supports local AI-driven assistance, JustyBase is designed for that balance.

It is especially useful for:

- fast exploratory querying on Netezza,
- interactive schema inspection,
- Git-backed SQL file workflows,
- local FIM ghost-text completion and MCP access for external AI agents.

## Features

- **SQL editor** with syntax highlighting, folding, and autocomplete
- **Quick Open** via `Ctrl+P` for SQL files, docs, file roots, and known explorer paths
- **Embedded FIM AI** for local ghost-text SQL completions via a bundled llama.cpp llama-server (GGUF)
- **Git integration** with status, staging, history, diff, and commit workflow support
- **MCP server** (`--mcp`, Settings → MCP Server): read-only tools for external AI agents (Claude Code, Codex, OpenCode, Copilot) over your saved connections — schema browsing and guarded SELECT execution; passwords never leave the process
- **Data grid** with grouping, filtering, and export to Excel, CSV, and Parquet
- **Large result handling** with a shared memory budget and typed SQLite spill, so results beyond 250,000 rows stay pageable, sortable and fully exportable ([docs/RESULT_STORE.md](docs/RESULT_STORE.md))
- **Multi-connection management** for multiple database sessions
- **Netezza-first database support** for IBM Netezza Performance Server
- **Excel File SQL** for `.xlsx` and `.xlsb` workbooks, with each worksheet exposed as a SQL table and exports to separate `.xlsx`/`.xlsb` result tabs
- **Microsoft Access** `.mdb`/`.accdb` support through the local pure-.NET UCanAccess provider and a dedicated Access SQL dialect
- **Other database engines**: PostgreSQL and SQLite are stable, Oracle is advanced (live-verified on 19c and 23ai), and DB2, DuckDB and MySQL remain experimental or work in progress
- **Self-contained ReadyToRun** release packages for deployment without a separately installed .NET runtime

> The result grid, the import preview, the schema tree, the schema search and the SQL outline are rendered by the vendored owner-drawn `CellGrid`/`TreeGrid` in `source/JustyBase.Grid`. They build with the app, need no extra package or sibling checkout, and replace the former table and schema tree controls.

> [!WARNING]
> **DB2 support is highly experimental — do not use it in production.** It is based on the prerelease `JustyBase.Db2` managed .NET driver (`0.1.0-alpha.1`) and its optional `JustyBase.Db2.IBMCompat` compatibility layer. The compatibility layer implements only a selected subset of IBM's `IBM.Data.Db2` API; it is not a complete or binary-compatible replacement for IBM's provider. The driver targets Db2 LUW, and protocol/platform coverage is limited and must be validated against your own server and workload. Expect connection, query, metadata, or bulk-import failures; do not use production databases or credentials, and always verify generated DDL scripts before running them elsewhere.

## Screenshots

Dark theme screenshots are shown below for a consistent presentation.

<p align="center">
  <img src="pictures/evo_dark.png" alt="JustyBase SQL editor, schema explorer, and query results" width="900">
</p>

| Import workflow | Settings |
|---|---|
| <img src="pictures/import_dark.png" alt="Import workflow" width="420"> | <img src="pictures/settings_dark.png" alt="Settings" width="420"> |

## Workflow demos

### Local ghost-text completion

<img src="pictures/justybase-ghost-text.gif" alt="Ghost-text SQL completion in the JustyBase editor" width="900">

### AI-assisted SQL workflow

<img src="pictures/justybase-sql-workflow.gif" alt="AI-assisted SQL workflow in JustyBase" width="900">

### Results exploration and filtering

<img src="pictures/justybase-data-workflow.gif" alt="Query results exploration and filtering in JustyBase" width="900">

## Technology stack

* [Avalonia](https://avaloniaui.net/) — cross-platform .NET UI
* [Dock](https://github.com/wieslawsoltes/Dock) — docking layout
* [CellGrid/TreeGrid](source/JustyBase.Grid) — the owner-drawn result grid, import preview and tree controls, vendored in this repository
* [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) — Avalonia-based text editor (port of AvalonEdit)
* [SpreadSheetTasks](https://github.com/justybase/SpreadSheetTasks) — Excel I/O
* [Sylvan CSV](https://github.com/MarkPflug/Sylvan) — fast CSV
* [llama.cpp](https://github.com/ggml-org/llama.cpp) — bundled `llama-server` for embedded FIM ghost text (GGUF)
* [Velopack](https://velopack.io/) — Windows installation and desktop updates from GitHub Releases

## Requirements

- **.NET 11.0 SDK**
- **Windows x64**, **Linux x64**, **macOS ARM64**
- No grid package to restore: `CellGrid`/`TreeGrid` build from `source/JustyBase.Grid`

## Quick start

```bash
# 1) Clone the repository
git clone https://github.com/justybase/justybase.git
cd justybase

# 2) Restore, build, and run
dotnet restore JustyBase.slnx
dotnet build JustyBase.slnx -c Debug
cd source/JustyBase
dotnet run
```

Builds require the sibling checkouts `../JustyBase.NetezzaSql` and `../JustyBase.UCanAccessCs`; place both next to this repository before restoring the solution. The GitHub Actions workflow definitions check them out next to `JustyBase` before restore/build.

On first launch, add an IBM Netezza connection from the schema or connections UI, open a SQL document, and execute a query. Other database connectors are under active development and are not part of the current support commitment.

### Dependencies

| Dependency | How it is resolved |
|------------|--------------------|
| **CellGrid/TreeGrid** | The owner-drawn grid lives in `source/JustyBase.Grid` (`JustyBase.Grid.Core` + `JustyBase.Grid.Avalonia`) and builds with the solution. It renders the result grid, the import preview, the schema tree, the schema search and the SQL outline. Settings and Git keep their `TreeView` navigation until a later phase; no `ProDataGrid`/`Avalonia.Controls.DataGrid` dependency is required. |
| **Netezza SQL libraries** | Required `../JustyBase.NetezzaSql` sibling, referenced as projects for parser, DDL, catalog, core, and import/export. The embedded-AI library (`JustyBase.Ai.Embedded`, local FIM) is referenced only when `EnableAi=true` (the default); `JustyBase.DriverIpc` (out-of-process driver hosts) and `JustyBase.Ai.Contracts` (dependency-free git/UI-dispatcher/error-store contracts) are always referenced. `JustyBase.NetezzaDriver` remains a separate NuGet dependency. |
| **JustyBase.UCanAccessCs** | Required `../JustyBase.UCanAccessCs` sibling, referenced by `AccessPlugin` for `.mdb`/`.accdb` execution and optional encrypted-ACCDB support. Its parser dependency also points to the local Netezza parser project. |
| **JustyBase.Db2** | NuGet packages `JustyBase.Db2` + `JustyBase.Db2.IBMCompat`, restored from NuGet (default `0.1.0-alpha.1`; pin with `-p:JustyBaseDb2PackageVersion=...`). No local sibling checkout. |

### AI and data privacy

AI features are opt-in and disabled by default. There are two local surfaces:

- **Embedded FIM** downloads a user-selected GGUF model from the documented model source and runs inference locally through a bundled llama.cpp `llama-server` subprocess. SQL text used for a suggestion stays on the workstation after the model is downloaded.
- **MCP server** (Settings → MCP Server, or `JUSTYBASE_MCP=1`): exposes read-only tools to external AI agents running on your machine — connection/schema browsing and guarded SELECT-only queries (data-changing statements are rejected). An optional per-connection allowlist restricts which saved connections agents can see; passwords never leave the process.

The application does not expose arbitrary workspace file reads or result-grid rows to any AI tool. Credentials are stored in the application's protected local data store. See [docs/EMBEDDED_FIM.md](docs/EMBEDDED_FIM.md) for model details.

## How to build

### Standard build

```bash
dotnet build JustyBase.slnx -c Release
```

### No-AI build

Set `EnableAi=false` to build the application without the optional embedded-AI components (llama.cpp model management for local FIM). The no-AI build keeps the dependency-free `JustyBase.Ai.Contracts` project (git port, UI dispatcher, SQL execution error store), and the MCP server remains available.

```bash
# Whole no-AI solution (excludes the AI projects)
dotnet build JustyBase.NoAi.slnx -c Release -p:EnableAi=false

# Or only the application
dotnet build source/JustyBase/JustyBase.csproj -c Release -p:EnableAi=false
```

In this variant the FIM menu entries and settings pages are hidden, AI-specific source files are excluded by the project file, and the remaining integration points use `#if AI`. The library-only no-AI build is available from the sibling repository as `JustyBase.NetezzaSql.NoAi.slnf`. See [docs/NO_AI_BUILD.md](docs/NO_AI_BUILD.md) for the full list of excluded components and verification commands.

### Publish variants

Release packaging produces one shipping build per platform (no Full/Slim package split). All engines (including the SQL Server plugin), plugins and AI/FIM are compiled into the application; heavy database drivers (MySQL, DuckDB/Excel, Oracle) are installed on demand as driver-host extension packages and run out-of-process:

- `aot-self-contained` (Windows): self-contained **Native AOT** build (`PublishAot=true`, `PublishTrimmed=true`, `PublishReadyToRun=false`). The packaging machine needs the Visual Studio C++ x64 build tools (`Microsoft.VisualStudio.Component.VC.Tools.x86.x64`); `scripts/package-windows.ps1` locates them via `vswhere` and imports the `vcvars64` environment.
- `self-contained` (Linux/macOS): self-contained **ReadyToRun** build (`PublishAot=false`, `PublishReadyToRun=true`, `PublishTrimmed=false`).

Manual Windows AOT publish:

```bash
cd source/JustyBase
dotnet publish -r win-x64 -c Release -f net11.0 \
  -p:PublishAot=true -p:PublishTrimmed=true -p:PublishReadyToRun=false \
  --self-contained true
```

Manual Linux/macOS ReadyToRun publish:

```bash
cd source/JustyBase
dotnet publish -r win-x64 -c Release -f net11.0 \
  -p:PublishAot=false -p:PublishReadyToRun=true -p:PublishTrimmed=false \
  --self-contained true
```

Examples:

```text
publishWindows.bat <version>
./publishLinux.sh <version> artifacts
./publishMacOS.sh <version> osx-arm64 artifacts
```

The GitHub Actions release workflow builds a single self-contained Native AOT package on Windows and self-contained ReadyToRun packages on Linux/macOS. Trimming is disabled on Linux/macOS for provider compatibility.

Windows installations created with Velopack automatically check the JustyBase GitHub Releases feed once per 24 hours, including prereleases. Updates download in the background and ask before restarting the application. The manual **Check for updates** command is available from the main window. The Windows installer is published to the standard `win` channel and, during the transition, the same build is mirrored to the legacy `win-slim` channel so existing Slim installations keep receiving updates. Settings → Others → **Distribution variant** still allows moving an installed legacy `win-slim` copy to the standard `win` channel (explicit channel with downgrade allowed, applied on restart, keeping connections, settings and open files). Development runs and the Linux/macOS ZIP distributions do not perform automatic updates.

Netezza SQL and UCanAccess sources are required sibling checkouts for local builds. The GitHub Actions workflow definitions place both repositories next to `JustyBase` before restore/build; no NuGet fallback is used for these libraries.

## Quick verification

```bash
dotnet build .\source\JustyBase\JustyBase.csproj -c Debug
# Launch the app once, connect to a Netezza instance, and then run the live verification test if needed.
dotnet test .\source\JustyBase.LiveTests\JustyBase.LiveTests.csproj -c Debug --filter FullyQualifiedName~ReadmeSqlResultsHero
```

For more details, see [docs/TESTING.md](docs/TESTING.md).

## Tests

```bash
dotnet test source/JustyBase.Tests/JustyBase.Tests.csproj
dotnet test source/JustyBase.HeadlessTests/JustyBase.HeadlessTests.csproj
```

Coverage is published as a CI artifact in Cobertura format. CI status is shown above. For optional live Netezza validation, see [docs/INTEGRATION_TESTS.md](docs/INTEGRATION_TESTS.md).

## Architecture

- Short architectural overview: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- Engine and plugin maturity matrix: [docs/PLUGIN_CAPABILITIES.md](docs/PLUGIN_CAPABILITIES.md)

## Download

Pre-built releases are available on the [GitHub Releases page](https://github.com/justybase/justybase/releases).

## Contributing

For contribution guidelines and development workflow details, see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.

Third-party NuGet packages bundled with the application are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). The file is generated from the production
dependency graphs and is available from the in-app **About → Third-party notices** dialog.

## Support

- [GitHub Issues](https://github.com/justybase/justybase/issues)
- Active project development and ongoing maintenance
