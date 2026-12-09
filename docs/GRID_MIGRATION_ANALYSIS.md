# Grid migration analysis (CellGrid / TreeGrid)

Status: implemented on `feature/cellgrid-treegrid-migration`; this document is the written
analysis the migration asked for. It records what the production panels did before the change,
which gaps the owner-drawn controls had, and the decisions taken.

## Scope

Migrated in this change:

| Panel | Old host | New host |
|---|---|---|
| Result grid | `TreeDataGrid` + `ResultGridControl` partials | `ResultGridControl` facade over `CellGrid` |
| Import preview | `TreeDataGrid` (`previewGrid`) | `CellGrid` |
| History list | `ListBox` with a templated row per entry | `CellGrid` (compact headers, no per-column actions) |
| Schema tree | `TreeView` | `TreeGrid` |
| Schema search | `TreeView` | `TreeGrid` |
| SQL outline | `TreeView` | `TreeGrid` |

Deliberately out of scope (stage 2): the Settings navigation and the Git commit list keep plain
`TreeView`s because they host arbitrary controls / multi-line templated rows, which `TreeGrid`
does not model. `CompactTreeViewItemTheme` therefore stays until those two screens migrate.

## Integration decision

`JustyBase.Grid` has no git remote, and CI checks out only `JustyBase`, `JustyBase.NetezzaSql`
and `JustyBase.UCanAccessCs`. A `ProjectReference` to a fourth sibling would break every CI job.
The two library projects (`JustyBase.Grid.Core`, `JustyBase.Grid.Avalonia`) are therefore vendored
under `source/JustyBase.Grid` and added to both solutions. Their root namespace is
`JustyBase.GridEngine` (not `JustyBase.Grid`) so `Avalonia.Controls.Grid` is not shadowed.

`TreeDataGrid.Core` / `TreeDataGrid.Controls.Avalonia` package references and their Fluent theme
include are removed. The README dependency table is updated and third-party notices regenerated.

## Behaviour inventory and gap matrix

### Result grid

| Behaviour | Production | `CellGrid` | Decision |
|---|---|---|---|
| Data source | `TableOfSqlResults.Rows` or `FilteredRows` when `Rows` is empty | `ResultTableData` over `object?[]` | Adapter builds `ResultTableData` from the same rows; values are not copied |
| `RefreshData` / suspend-resume | keeps filters, grouping, sort, pins, hidden columns | `Table` reset everything | Added `CellGrid.UpdateTable` (state-preserving) and used it for refreshes |
| Selection | rectangular selection; `Ctrl+click` multi-range | one rectangular range | v1 keeps the single range; documented limit |
| Clipboard | NULL -> empty, bool -> `true`/`false` | NULL -> `NULL`, bool -> `✓ true` | Facade keeps production formatting for copy paths |
| Find | expands groups, searches raw values, wraps | formatted text, visible rows | Facade expands groups and keeps its own match cycle; formatted match is accepted |
| Column filter | raw-value comparison in rebuild (inconsistent with UI) | formatted-value filter | Adopts the consistent formatted-value filter (visible bug fix) |
| Aggregates / summary | internal strip, multi-line per column | internal strip, `SummaryLineCount` | Added `SummaryLines(column)`; values rendered by `CellGrid` |
| Grouping panel | external XAML panel with VM chips and drag events | internal grouping strip with chip drag | External panel removed; `CellGrid` strip is the single UI. `GroupingChanged` still syncs `SqlResultsViewModel.GroupedColumns` |
| Column menu | XAML `ContextMenu` on the facade, wired by header text | built-in menu, `ContextRequested` handled | Added `UseBuiltInMenu` and mirrored the facade `ContextMenu` onto the `CellGrid` |
| Drag auto-scroll | timer extended selection at viewport edges | none | Added edge auto-scroll to `CellGrid` |
| Header double click | platform `Tapped` gesture | `ClickCount` only | `CellGrid` combines platform click count with its own time/distance fallback |
| Status line | `LastAction` strings | different `StatusText` | Facade keeps production status strings and summary text |

### Schema tree

| Behaviour | Production | `TreeGrid` | Decision |
|---|---|---|---|
| Lazy loading | seeded `Loading…` child, load on `IsExpanded`, generation/cancel/500-row cap | `HasChildren` is `Children.Count > 0` | `ExpandedChanged` event added; adapter mirrors `DbSchemaModel.IsExpanded` both ways and refreshes on `ChildrenLoaded` |
| Reveal | `ExpandToNodeFull` then select | `SelectedNode` + `ScrollToNode` | Adapter posts selection/scroll after the load completes |
| Comment | 10 px inline comment with tooltip | no per-column style initially | Added `FontSize`/`Opacity` to `TreeGridColumn`; the comment column was later dropped because it stole the name width in narrow panes, and the row tooltip now falls back to the full name |
| Double click | inserted the object name | branch toggles, leaf did nothing | Added `NodeActivated` for leaves and wired it in `DbSchemaView` |
| Context menu | `TreeView.ContextMenu` + `Opening` | inherited `ContextMenu`, right-click selects | Works; right-click selects the row and focuses the tree |
| Header | none | `ShowHeader` defaults to `true` | `ShowHeader="False"` in production |
| Theme | Fluent selection brushes | hard-coded accent | `TreeGridSelectionBrush` / `TreeGridSelectionTextBrush` / `TreeGridRowHoverBrush` added to `App.axaml` |

### Schema search

| Behaviour | Production | `TreeGrid` | Decision |
|---|---|---|---|
| Type groups | `SchemaSearchGroup` instances reused across searches | plain nodes | Adapter reuses one node per group so expansion survives a refresh |
| Highlight | `HighlightTextBlock` in Name/Parent | none | Not ported in this pass; documented follow-up |
| Row tooltip | `RowTip` binding | none | Added `TreeGrid.RowTip` |
| Columns | external Type/Name/Parent/Schema header | internal header | Internal header; type icon is drawn in the first column, so the separate Type column is gone. The Parent column only appears while the results contain column rows (it is empty for tables/views) |
| Double click | `DoubleTappedAction` | `NodeActivated` | Wired |
| Empty state | overlay | unchanged overlay above the tree | Works |

The toolbar is a two-column grid: the search field takes the free width (max 240 px) and the
connection picker plus the three 26 px actions stay on the right. Below roughly 300 px the
actions move into a single right-edge `…` flyout, so the pane never clips a control. The
settings block uses 22 px `ToggleSwitch.compact` rows. Header boundaries are draggable in
`TreeGrid` (double-click restores the declared width), which lets the person narrow `Parent`
and `Schema` and give the name column more room.

### SQL outline

Symbols, line numbers and icons map to columns. Every symbol starts expanded, as before. Double
click navigates to the editor through `NodeActivated`.

## Test migration

These gates asserted the internals of the old controls and were rewritten against the new public
surface without weakening their intent:

- `ResultGridHeaderUxHeadlessTests`
- `ResultGridSummaryAlignmentHeadlessTests`
- `ResultGridSummaryVisibilityHeadlessTests`
- `ResultGridDragAutoScrollHeadlessTests`
- `SchemaTreeIndentHeadlessTests`
- `ResultGridExpansionHeadlessTests`
- `ResultGridControlHeadlessTests` (header/drag geometry)
- `SqlResultsColumnHeaderInsertHeadlessTests` (header/cell pointer geometry)
- `SqlResultsFindFlowHeadlessTests` (drag-to-group)
- `ResultGridNewBehaviorHeadlessTests` (grouping strip and chip reorder)
- `ResultGridContextMenuHeadlessTests` (right-click target)
- `ResultGridMigrationGuardTests` / `DocumentationConsistencyTests` / `SchemaSearchDefaultsTests`

All other result-grid and schema gates run unchanged.

## Known limits / follow-ups

1. Single rectangular selection (no `Ctrl+click` multi-range).
2. No row/cell automation peers; the controls expose a control-level automation name only.
3. Schema-search match highlighting is not implemented yet.
4. Settings and Git still use `TreeView`.
5. The dead `ResultGridVirtualGrouping`/`ResultGridGroupPlan` services and their tests remain for
   a follow-up cleanup; they are no longer referenced by the result grid.
