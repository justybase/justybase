using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using JustyBase.Models;
using AvaloniaGrid = Avalonia.Controls.Grid;

namespace JustyBase.Controls.ResultGrid;

public sealed partial class ResultGridControl
{
    private static readonly (ColumnSummaryType Aggregate, string Symbol, string Label)[] AggregateChoices =
    [
        (ColumnSummaryType.Sum, "\u03a3", "Sum"),
        (ColumnSummaryType.Average, "\u03bc", "Average"),
        (ColumnSummaryType.Count, "#", "Count"),
        (ColumnSummaryType.Distinct, "D", "Count distinct"),
        (ColumnSummaryType.Min, "min", "Minimum"),
        (ColumnSummaryType.Max, "max", "Maximum"),
    ];

    private AvaloniaGrid BuildHeader(int columnIndex)
    {
        ResultGridColumn column = _columns[columnIndex];
        bool isSorted = columnIndex == _sortColumn;
        bool hasFilter = _columnFilters.ContainsKey(columnIndex);

        var drag = new TextBlock
        {
            Text = "\u283f",
            Classes = { "headerDrag" },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };

        var label = new TextBlock
        {
            Text = column.Header.ToUpperInvariant(),
            Classes = { "headerLabel" },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = isSorted ? FontWeight.SemiBold : FontWeight.Medium,
        };

        var sort = new TextBlock
        {
            Text = _descending ? "\u25bc" : "\u25b2",
            Classes = { "headerSort" },
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = isSorted,
        };

        var labelPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 4, 0),
            Children = { label, sort },
        };

        var badgeBorder = new Border
        {
            Classes = { "typeBadge", column.TypeClass },
            Child = new TextBlock
            {
                Text = column.Badge,
                Classes = { "typeBadgeText", column.TypeClass },
            },
        };

        var filter = new Button
        {
            Name = FilterButtonName,
            Classes = { "headerAction" },
            Tag = columnIndex,
            Content = CreateIcon("M1,1 L11,1 L7,6 L7,11 L5,9 L5,6 Z", 11),
            Focusable = false,
        };
        if (hasFilter)
        {
            filter.Classes.Add("active");
        }

        ToolTip.SetTip(filter, hasFilter ? $"Filter {column.Header} (active)" : $"Filter {column.Header}");
        filter.Click += OnFilterButtonClick;

        bool pinned = _pinnedColumns.Contains(columnIndex);
        var pin = new Button
        {
            Name = PinButtonName,
            Classes = { "headerAction" },
            Tag = columnIndex,
            Content = CreateIcon("M8,1 L11,1 L9.5,4.5 L9.5,8 L8.5,8 L8.5,11 L7.5,11 L7.5,8 L6.5,8 L6.5,4.5 Z", 12),
            Focusable = false,
        };
        if (pinned)
        {
            pin.Classes.Add("active");
        }

        ToolTip.SetTip(pin, pinned ? $"Unpin {column.Header}" : $"Pin {column.Header} to the left");
        pin.Click += OnPinButtonClick;

        var group = new Button
        {
            Name = GroupButtonName,
            Classes = { "headerAction" },
            Tag = columnIndex,
            Content = CreateIcon("M6,1 L11,3.5 L6,6 L1,3.5 Z M1,6 L6,8.5 L11,6 L11,7.5 L6,10 L1,7.5 Z", 12),
            Focusable = false,
        };
        bool grouped = _groupColumns.Contains(columnIndex);
        if (grouped)
        {
            group.Classes.Add("active");
        }

        ToolTip.SetTip(group, grouped ? $"Ungroup {column.Header}" : $"Group by {column.Header}");
        group.Click += OnGroupButtonClick;

        var panel = new AvaloniaGrid
        {
            Tag = columnIndex,
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        AvaloniaGrid.SetColumn(drag, 0);
        AvaloniaGrid.SetColumn(labelPanel, 1);
        AvaloniaGrid.SetColumn(badgeBorder, 2);
        AvaloniaGrid.SetColumn(pin, 3);
        AvaloniaGrid.SetColumn(filter, 4);
        AvaloniaGrid.SetColumn(group, 5);
        panel.Children.Add(drag);
        panel.Children.Add(labelPanel);
        panel.Children.Add(badgeBorder);
        panel.Children.Add(pin);
        panel.Children.Add(filter);
        panel.Children.Add(group);
        return panel;
    }

    private static PathIcon CreateIcon(string geometry, double size) => new()
    {
        Data = Geometry.Parse(geometry),
        Width = size,
        Height = size,
    };

    /// <summary>Sorts by a column, flipping the direction when the column is already sorted.</summary>
    private void ToggleSort(int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        if (_sortColumn == columnIndex)
        {
            _descending = !_descending;
        }
        else
        {
            _sortColumn = columnIndex;
            _descending = false;
        }

        RebuildModels(preserveScroll: true);
    }

    private void OnFilterButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int columnIndex } button)
        {
            return;
        }

        Flyout flyout = BuildColumnFlyout(columnIndex, showSummary: false);
        button.Flyout = flyout;
        flyout.ShowAt(button);
        e.Handled = true;
    }

    private void OnGroupButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int columnIndex })
        {
            return;
        }

        ToggleGroup(columnIndex);
        e.Handled = true;
    }

    private void OnPinButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int columnIndex })
        {
            return;
        }

        TogglePin(columnIndex);
        e.Handled = true;
    }

    // ------------------------------------------------------------------
    // Filter / summary flyout
    // ------------------------------------------------------------------

    private Flyout BuildColumnFlyout(int columnIndex, bool showSummary)
    {
        ResultGridColumn column = _columns[columnIndex];
        List<TableRow> source = _table is null
            ? []
            : _table.Rows.Where(row => MatchesOtherFilters(row, columnIndex)).ToList();

        _columnFilters.TryGetValue(columnIndex, out HashSet<object?>? selectedValues);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (TableRow row in source)
        {
            string text = ColumnText(row, columnIndex);
            counts[text] = counts.TryGetValue(text, out int count) ? count + 1 : 1;
        }

        var options = new List<FilterOption>(counts.Count);
        foreach ((string text, int count) in counts)
        {
            options.Add(new FilterOption(text, count)
            {
                IsSelected = selectedValues is null || selectedValues.Contains(text),
            });
        }

        options.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Text, right.Text));
        int totalValues = options.Count;
        bool truncated = totalValues > FilterValueLimit;

        var panel = new Border
        {
            Classes = { "filterPanel" },
            Width = 368,
            MaxHeight = 560,
        };
        var root = new DockPanel { LastChildFill = true };
        panel.Child = root;

        var close = new Button
        {
            Classes = { "filterClose" },
            Content = "\u00d7",
            Focusable = false,
        };
        ToolTip.SetTip(close, "Close");

        var heading = new StackPanel
        {
            Spacing = 1,
            Children =
            {
                new TextBlock { Text = "FILTER COLUMN", Classes = { "filterEyebrow" } },
                new TextBlock { Text = column.Header, Classes = { "filterTitle" } },
            },
        };
        var header = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8, 10, 8),
        };
        header.Children.Add(heading);
        AvaloniaGrid.SetColumn(close, 1);
        header.Children.Add(close);
        var headerBorder = new Border
        {
            Classes = { "filterHeader" },
            Child = header,
        };
        DockPanel.SetDock(headerBorder, Avalonia.Controls.Dock.Top);
        root.Children.Add(headerBorder);

        var filterTab = new Button
        {
            Classes = { "filterTab" },
            Content = "Filter",
            Focusable = false,
        };
        var summaryTab = new Button
        {
            Classes = { "filterTab" },
            Content = "Summary",
            Focusable = false,
        };
        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Children = { filterTab, summaryTab },
        };
        var tabsHost = new Border
        {
            Classes = { "filterTabsHost" },
            Child = tabs,
        };
        DockPanel.SetDock(tabsHost, Avalonia.Controls.Dock.Top);
        root.Children.Add(tabsHost);

        var paneHost = new AvaloniaGrid();
        root.Children.Add(paneHost);

        var filterPane = new DockPanel { LastChildFill = true };
        var filterBody = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(12, 10, 12, 8),
        };

        var byLabel = new TextBlock
        {
            Text = "FILTER BY",
            Classes = { "filterSectionLabel" },
        };
        var byMode = new ComboBox
        {
            ItemsSource = new[] { "Values" },
            SelectedIndex = 0,
            Classes = { "filterCombo" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ToolTip.SetTip(byMode, "Distinct values");
        var byStack = new StackPanel
        {
            Spacing = 4,
            Children = { byLabel, byMode },
        };
        DockPanel.SetDock(byStack, Avalonia.Controls.Dock.Top);
        filterBody.Children.Add(byStack);

        var search = new TextBox
        {
            PlaceholderText = "Search values",
            Classes = { "filterInput" },
            Margin = new Thickness(0, 9, 0, 0),
        };
        DockPanel.SetDock(search, Avalonia.Controls.Dock.Top);
        filterBody.Children.Add(search);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 7, 0, 0),
        };
        var all = CreatePanelButton("Select all", "filterActionButton");
        var none = CreatePanelButton("Deselect all", "filterActionButton");
        var invert = CreatePanelButton("Invert", "filterActionButton");
        actions.Children.Add(all);
        actions.Children.Add(none);
        actions.Children.Add(invert);
        DockPanel.SetDock(actions, Avalonia.Controls.Dock.Top);
        filterBody.Children.Add(actions);

        var selection = new TextBlock
        {
            Classes = { "filterSummary" },
            Margin = new Thickness(0, 7, 0, 0),
        };
        DockPanel.SetDock(selection, Avalonia.Controls.Dock.Bottom);
        filterBody.Children.Add(selection);

        var list = new ListBox
        {
            Classes = { "filterValueList" },
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinHeight = 90,
            MaxHeight = 230,
        };
        list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<FilterOption>(
            (option, _) =>
            {
                if (option is null)
                {
                    return new Border();
                }

                var value = new TextBlock
                {
                    Text = option.Text,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var count = new TextBlock
                {
                    Text = option.Count.ToString("N0", CultureInfo.CurrentCulture),
                    Classes = { "filterCount" },
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
                var content = new AvaloniaGrid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children = { value, count },
                };
                AvaloniaGrid.SetColumn(count, 1);

                var checkBox = new CheckBox
                {
                    Classes = { "filterValue" },
                    Content = content,
                    IsChecked = option.IsSelected,
                    Tag = option.Text,
                };
                checkBox.Click += (_, _) =>
                {
                    option.IsSelected = checkBox.IsChecked == true;
                    UpdateSelection();
                };
                return checkBox;
            });

        var listHost = new Border
        {
            Classes = { "filterValues" },
            Margin = new Thickness(0, 8, 0, 0),
            Child = list,
        };
        filterBody.Children.Add(listHost);

        var filterFooter = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(12, 8, 12, 9),
        };
        var clear = CreatePanelButton("Clear filter", "filterClear");
        var cancel = CreatePanelButton("Cancel", "filterFooterButton");
        var apply = CreatePanelButton("Apply", "filterApply");
        filterFooter.Children.Add(clear);
        AvaloniaGrid.SetColumn(cancel, 2);
        filterFooter.Children.Add(cancel);
        AvaloniaGrid.SetColumn(apply, 3);
        filterFooter.Children.Add(apply);
        var filterFooterBorder = new Border
        {
            Classes = { "filterFooter" },
            Child = filterFooter,
        };
        DockPanel.SetDock(filterFooterBorder, Avalonia.Controls.Dock.Bottom);
        filterPane.Children.Add(filterFooterBorder);
        filterPane.Children.Add(filterBody);

        var summaryPane = new DockPanel { LastChildFill = true };
        var summaryBody = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(12, 10, 12, 8),
        };
        var summaryList = new StackPanel { Spacing = 1 };
        foreach ((ColumnSummaryType aggregate, string symbol, string label) in AggregateChoices)
        {
            bool active = _aggregates.TryGetValue(columnIndex, out HashSet<ColumnSummaryType>? values) &&
                values.Contains(aggregate);
            var symbolBlock = new TextBlock
            {
                Text = symbol,
                Classes = { "aggregateSymbol" },
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            var labelBlock = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new AvaloniaGrid
            {
                ColumnDefinitions = new ColumnDefinitions("30,*"),
                Children = { symbolBlock, labelBlock },
            };
            AvaloniaGrid.SetColumn(labelBlock, 1);

            var checkBox = new CheckBox
            {
                Classes = { "filterValue", "summaryChoice" },
                Content = row,
                IsChecked = active,
                Tag = aggregate,
            };
            checkBox.IsCheckedChanged += (_, _) =>
                SetAggregate(columnIndex, aggregate, checkBox.IsChecked == true);
            summaryList.Children.Add(checkBox);
        }

        var summaryListHost = new Border
        {
            Classes = { "summaryList" },
            Child = summaryList,
        };
        summaryBody.Children.Add(summaryListHost);
        var summaryFooter = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8, 12, 9),
        };
        var done = CreatePanelButton("Done", "filterFooterButton");
        done.MinWidth = 90;
        done.HorizontalAlignment = HorizontalAlignment.Right;
        AvaloniaGrid.SetColumn(done, 1);
        summaryFooter.Children.Add(done);
        var summaryFooterBorder = new Border
        {
            Classes = { "filterFooter" },
            Child = summaryFooter,
        };
        DockPanel.SetDock(summaryFooterBorder, Avalonia.Controls.Dock.Bottom);
        summaryPane.Children.Add(summaryFooterBorder);
        summaryPane.Children.Add(summaryBody);

        paneHost.Children.Add(filterPane);
        paneHost.Children.Add(summaryPane);

        IReadOnlyList<FilterOption> visibleOptions = [];

        void UpdateSelection()
        {
            int selected = options.Count(static option => option.IsSelected);
            string cap = truncated ? $"  list truncated to {FilterValueLimit:N0}" : string.Empty;
            selection.Text = $"{selected:N0} selected{cap}";
        }

        void RefreshList()
        {
            string query = search.Text?.Trim() ?? string.Empty;
            visibleOptions = options
                .Where(option => query.Length == 0 ||
                    option.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(FilterValueLimit)
                .ToList();
            list.ItemsSource = visibleOptions;
            UpdateSelection();
        }

        void ShowTab(bool summary)
        {
            filterPane.IsVisible = !summary;
            summaryPane.IsVisible = summary;
            SetActive(filterTab, !summary);
            SetActive(summaryTab, summary);
        }

        RefreshList();
        search.TextChanged += (_, _) => RefreshList();
        ShowTab(showSummary);

        all.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = true;
            }

            RefreshList();
        };
        none.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = false;
            }

            RefreshList();
        };
        invert.Click += (_, _) =>
        {
            foreach (FilterOption option in visibleOptions)
            {
                option.IsSelected = !option.IsSelected;
            }

            RefreshList();
        };

        filterTab.Click += (_, _) => ShowTab(summary: false);
        summaryTab.Click += (_, _) => ShowTab(summary: true);

        var flyout = new Flyout
        {
            Content = panel,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterTheme = this.TryFindResource("FilterFlyoutPresenter", out object? presenterTheme)
                ? presenterTheme as ControlTheme
                : null,
        };

        close.Click += (_, _) => flyout.Hide();
        apply.Click += (_, _) =>
        {
            ApplyColumnFilter(
                columnIndex,
                options.Where(static option => option.IsSelected)
                    .Select(static option => option.Text)
                    .ToArray(),
                totalValues);
            flyout.Hide();
        };
        clear.Click += (_, _) =>
        {
            ClearColumnFilter(columnIndex);
            flyout.Hide();
        };
        cancel.Click += (_, _) => flyout.Hide();
        done.Click += (_, _) => flyout.Hide();

        return flyout;
    }

    private bool MatchesOtherFilters(TableRow row, int exceptColumn)
    {
        foreach ((int column, HashSet<object?> values) in _columnFilters)
        {
            if (column == exceptColumn)
            {
                continue;
            }

            if (!values.Contains(ColumnText(row, column)))
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyColumnFilter(int columnIndex, string[] values, int totalValues)
    {
        if (values.Length == 0 || values.Length == totalValues)
        {
            _columnFilters.Remove(columnIndex);
        }
        else
        {
            _columnFilters[columnIndex] = [.. values];
        }

        _lastAction = _columnFilters.ContainsKey(columnIndex)
            ? $"filter {_columns[columnIndex].Header}: {values.Length:N0} values"
            : $"cleared filter {_columns[columnIndex].Header}";
        RebuildModels(preserveScroll: true);
        FilterChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, _lastAction);
    }

    private void ClearColumnFilter(int columnIndex)
    {
        if (!_columnFilters.Remove(columnIndex))
        {
            return;
        }

        RebuildModels(preserveScroll: true);
        _lastAction = $"cleared filter {_columns[columnIndex].Header}";
        FilterChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, _lastAction);
    }

    /// <summary>One-click filter used by the result grid's "Filter by this value" menu item.</summary>
    public void FilterByValue(int columnIndex, string value)
    {
        if (columnIndex < 0 || columnIndex >= _columns.Count)
        {
            return;
        }

        _columnFilters[columnIndex] = [value];
        RebuildModels(preserveScroll: true);
        // RebuildModels resets LastAction to the row count, so set ours afterwards.
        _lastAction = $"filter {_columns[columnIndex].Header}: {value}";
        FilterChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, _lastAction);
    }

    /// <summary>Clears the filter of a single column (the menu counterpart of "Clear all").</summary>
    public void ClearColumnFilterFor(int columnIndex) => ClearColumnFilter(columnIndex);

    private void SetAggregate(int columnIndex, ColumnSummaryType aggregate, bool enabled)
    {
        if (enabled)
        {
            if (!_aggregates.TryGetValue(columnIndex, out HashSet<ColumnSummaryType>? values))
            {
                values = [];
                _aggregates[columnIndex] = values;
            }

            values.Add(aggregate);
            _lastAction = $"aggregate {_columns[columnIndex].Header}: {aggregate}";
        }
        else if (_aggregates.TryGetValue(columnIndex, out HashSet<ColumnSummaryType>? values))
        {
            values.Remove(aggregate);
            if (values.Count == 0)
            {
                _aggregates.Remove(columnIndex);
            }

            _lastAction = $"cleared aggregate {_columns[columnIndex].Header}: {aggregate}";
        }

        RebuildModels(preserveScroll: true);
    }

    private static Button CreatePanelButton(string text, string classes)
    {
        var button = new Button
        {
            Content = text,
            Focusable = false,
        };
        foreach (string item in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            button.Classes.Add(item);
        }

        return button;
    }

    private static void SetActive(Button button, bool active)
    {
        if (active)
        {
            button.Classes.Add("active");
        }
        else
        {
            button.Classes.Remove("active");
        }
    }

    private sealed class FilterOption(string text, int count)
    {
        public string Text { get; } = text;

        public int Count { get; } = count;

        public bool IsSelected { get; set; }
    }
}

