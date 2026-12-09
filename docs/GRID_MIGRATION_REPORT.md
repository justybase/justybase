# Grid migration report

Branch: `feature/cellgrid-treegrid-migration` (local, not pushed)

## Commits

- `c47f66b` feat(grid): vendor CellGrid/TreeGrid and move the schema tree to TreeGrid
- `158a9db` feat(grid): move schema search and SQL outline to TreeGrid
- `9386016` feat(grid): host results and import preview in CellGrid
- `e74dc2e` fix(schema): let the tree name column use the full pane width

## What changed

- Vendored `JustyBase.Grid.Core` and `JustyBase.Grid.Avalonia` under `source/JustyBase.Grid`
  (namespace `JustyBase.GridEngine`), added to `JustyBase.slnx` and `JustyBase.NoAi.slnx`.
- Removed the `TreeDataGrid` packages, Fluent theme include and styles; the app no longer uses
  `TreeDataGrid` anywhere.
- `ResultGridControl` is now a facade over `CellGrid`; its public surface (columns, selection,
  find, filters, aggregates, pins, visibility, order, scroll, context menu, status) is unchanged.
- Import preview is a `CellGrid`; the history document uses the same grid with compact headers and
  no per-column action glyphs.
- Schema tree, schema search and SQL outline are `TreeGrid`s with adapters for lazy loading,
  selection/reveal, context menu, tooltips and double-click activation. Header boundaries are
  draggable, so a narrow pane can give the name column more room.
- Library additions (all additive): `TreeGridNode.ExpandedChanged`, `TreeGrid.NodeActivated`,
  `TreeGrid.RowTip`, `TreeGrid.ScrollToNode`, `TreeGrid.ColumnWidth`, `TreeGrid.ResetColumnWidth`,
  draggable header boundaries, configurable `TreeGridColumn.FontSize`/`Opacity`,
  `CellGrid.UpdateTable`, `CellGrid.FilterChanged`, `CellGrid.SummaryLines`,
  `CellGrid.ScrollToColumn`, `CellGrid.ClearSelection`, `CellGrid.HasSelection`,
  `CellGrid.UseBuiltInMenu`, `CellGrid.SetColumnWidth`, `CellGrid.ShowHeaderActions`,
  `CellGrid.ShowTypeBadges`, public `CellGrid.RowHeight`, edge auto-scroll, manual double-click
  fallback, public drag-ghost metrics, and public row metrics on `TreeGrid`.
- `App.axaml` gained `TreeGridSelectionBrush`, `TreeGridSelectionTextBrush`,
  `TreeGridRowHoverBrush`.
- README, third-party notices and AGENTS.md describe the new renderer.

## Verification

| Command | Result |
|---|---|
| `dotnet build JustyBase.slnx -c Debug` | success |
| `dotnet build source/JustyBase/JustyBase.csproj -p:EnableAi=false` (after a clean) | success |
| `dotnet test source/JustyBase.Tests/JustyBase.Tests.csproj --filter "Category!=Integration&Category!=Live"` | 1179 passed |
| `dotnet test source/JustyBase.HeadlessTests/JustyBase.HeadlessTests.csproj` | 130 passed |
| `dotnet format whitespace/style` on the changed files | clean |

The No-AI build must start from clean output when an AI build ran before it; otherwise the stale
Avalonia XAML cache keeps the removed `AiChatView`/LiveMarkdown resources in the compile.

## Known limits

See `docs/GRID_MIGRATION_ANALYSIS.md`:

1. single rectangular selection (no multi-range),
2. no row/cell automation peers,
3. no schema-search match highlighting,
4. Settings/Git keep `TreeView` (stage 2),
5. dead virtual-grouping services/tests still in the tree.
