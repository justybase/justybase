using JustyBase.Common.Models;
using JustyBase.QuickOpen;
using JustyBase.Services.Actions;
using JustyBase.Services.Workspace;

namespace JustyBase.Tests;

public sealed class QuickOpenSearchServiceTests
{
    [Fact]
    public async Task Collect_and_search_covers_files_git_open_and_content()
    {
        string root = Path.Combine(Path.GetTempPath(), "qo-" + Guid.NewGuid().ToString("N"));
        string git = Path.Combine(root, "repo");
        try
        {
            Directory.CreateDirectory(Path.Combine(git, ".git"));
            Directory.CreateDirectory(Path.Combine(root, "extra"));
            File.WriteAllText(Path.Combine(git, "dim_customer.sql"), "select * from dim_customer;\nwhere id = 1;");
            File.WriteAllText(Path.Combine(root, "extra", "fact_sales.sql"), "select dim from fact;");
            File.WriteAllText(Path.Combine(root, "extra", "readme.txt"), "not sql");

            string[] known = Directory.GetFiles(root, "*.sql", SearchOption.AllDirectories);
            var svc = new QuickOpenSearchService();
            string openId = Guid.NewGuid().ToString("N");

            var candidates = svc.CollectCandidates(
                [root],
                known,
                git,
                [(openId, "untitled.sql", null, "create table dim_open (id int);")]);

            Assert.Contains(candidates, c => c.DisplayName.Equals("dim_customer.sql", StringComparison.OrdinalIgnoreCase)
                && c.Sources.HasFlag(QuickOpenSource.Git)
                && c.Sources.HasFlag(QuickOpenSource.Files));
            Assert.Contains(candidates, c => c.DisplayName.Equals("fact_sales.sql", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(candidates, c => c.DocumentId == openId && c.Sources.HasFlag(QuickOpenSource.Open));
            Assert.DoesNotContain(candidates, c => c.DisplayName.Equals("readme.txt", StringComparison.OrdinalIgnoreCase));

            var paths = candidates.Where(c => c.FilePath is not null).Select(c => c.FilePath!).ToArray();
            Assert.Equal(paths.Length, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            var names = svc.SearchByName(candidates, "dim");
            Assert.NotEmpty(names);
            Assert.Contains(names, h => h.DisplayName.Contains("dim", StringComparison.OrdinalIgnoreCase)
                || h.DisplayPath.Contains("dim", StringComparison.OrdinalIgnoreCase)
                || h.DisplayName.Equals("untitled.sql", StringComparison.OrdinalIgnoreCase));

            var content = await svc.SearchByContentAsync(candidates, "dim", TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.NotEmpty(content);
            Assert.Contains(content, h => h.LineNumber is > 0 && !string.IsNullOrWhiteSpace(h.Snippet));

            var list = QuickOpenSearchService.BuildList(names, content);
            Assert.Contains(list, e => e.IsHeader && e.HeaderText == "files");
            Assert.Contains(list, e => e.IsHeader && e.HeaderText == "in files");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SearchSymbols_MapsPositionAndOrdersByKind()
    {
        SqlIndexedSymbol[] symbols =
        [
            new("customer_alias", SqlIndexedSymbolKind.Alias, "C:\\a.sql", 12, 8, 120),
            new("customers", SqlIndexedSymbolKind.Table, "C:\\b.sql", 3, 15, 30),
        ];

        IReadOnlyList<QuickOpenHit> hits = QuickOpenSearchService.SearchSymbols(symbols, "customer");

        Assert.Equal(2, hits.Count);
        Assert.Equal(QuickOpenHitKind.Symbol, hits[0].Kind);
        Assert.Equal("customers", hits[0].DisplayName);
        Assert.Equal("C:\\b.sql", hits[0].FilePath);
        Assert.Equal(3, hits[0].LineNumber);
        Assert.Equal(14, hits[0].MatchIndex);
        Assert.Equal(9, hits[0].MatchLength);
    }

    [Fact]
    public void SearchSymbols_PrefixMatchOutranksBetterKindSubstring()
    {
        SqlIndexedSymbol[] symbols =
        [
            new("sales_customer", SqlIndexedSymbolKind.Table, "C:\\a.sql", 1, 1, 0),
            new("cust", SqlIndexedSymbolKind.Alias, "C:\\b.sql", 2, 1, 0),
        ];

        IReadOnlyList<QuickOpenHit> hits = QuickOpenSearchService.SearchSymbols(symbols, "cust");

        Assert.Equal(2, hits.Count);
        Assert.Equal("cust", hits[0].DisplayName);
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public void BuildList_AddsSymbolsHeader()
    {
        SqlIndexedSymbol[] symbols =
        [
            new("customers", SqlIndexedSymbolKind.Table, "C:\\b.sql", 3, 15, 30),
        ];

        IReadOnlyList<QuickOpenHit> hits = QuickOpenSearchService.SearchSymbols(symbols, "cust");
        IReadOnlyList<QuickOpenListEntry> list = QuickOpenSearchService.BuildList([], [], hits);

        Assert.Contains(list, entry => entry.IsHeader && entry.HeaderText == "symbols");
    }

    [Fact]
    public void SearchActions_CarriesTheActionIdAndShortcut()
    {
        IdeAction[] actions =
        [
            new("document.save", "Save Document", "File", _ => Task.CompletedTask, Shortcut: "Ctrl+S"),
            new("document.rename", "Rename Symbol", "Edit", _ => Task.CompletedTask, Shortcut: "F2"),
        ];

        QuickOpenHit hit = Assert.Single(QuickOpenSearchService.SearchActions(actions, "save doc"));

        Assert.Equal(QuickOpenHitKind.Action, hit.Kind);
        Assert.Equal("document.save", hit.ActionId);
        Assert.Contains("Ctrl+S", hit.DisplayPath);
    }

    [Fact]
    public void SearchSchema_RanksTablesBeforeColumnsAndCarriesInsertText()
    {
        QuickOpenSchemaObject[] objects =
        [
            new("customer_id", QuickOpenSchemaObjectKind.Column, "JUST_DATA", "ADMIN", "CUSTOMER", "JUST_DATA.ADMIN.CUSTOMER", "customer_id"),
            new("CUSTOMER", QuickOpenSchemaObjectKind.Table, "JUST_DATA", "ADMIN", null, "JUST_DATA.ADMIN", "JUST_DATA.ADMIN.CUSTOMER"),
        ];

        QuickOpenHit first = QuickOpenSearchService.SearchSchema(objects, "customer")[0];

        Assert.Equal(QuickOpenHitKind.SchemaObject, first.Kind);
        Assert.Equal("CUSTOMER", first.DisplayName);
        Assert.Equal("JUST_DATA.ADMIN.CUSTOMER", first.InsertText);
        Assert.Contains("table", first.DisplayPath);
    }

    [Fact]
    public void SearchHistory_CarriesTheFullSqlForOpening()
    {
        HistoryEntry[] entries =
        [
            new()
            {
                Date = new DateTime(2026, 11, 8, 14, 5, 22),
                Connection = "JustData",
                Database = "JUST_DATA",
                SQL = "SELECT *\nFROM CUSTOMER;",
                Status = HistoryRunStatus.Success,
                DurationMs = 123,
            },
        ];

        QuickOpenHit hit = Assert.Single(QuickOpenSearchService.SearchHistory(entries, "customer"));

        Assert.Equal(QuickOpenHitKind.History, hit.Kind);
        Assert.Equal("SELECT *\nFROM CUSTOMER;", hit.Payload);
        Assert.Contains("14:05:22", hit.DisplayPath);
        Assert.Contains("123", hit.DisplayPath);
    }

    [Fact]
    public void BuildList_AddsEveryGoToEverythingSection()
    {
        QuickOpenHit action = new(QuickOpenHitKind.Action, "Save", "File", null, null,
            QuickOpenSource.None, 1, null, ActionId: "document.save");
        QuickOpenHit schema = new(QuickOpenHitKind.SchemaObject, "CUSTOMER", "table", null, null,
            QuickOpenSource.None, 1, null, InsertText: "CUSTOMER");
        QuickOpenHit history = new(QuickOpenHitKind.History, "SELECT 1", "history", null, null,
            QuickOpenSource.None, 1, null, Payload: "SELECT 1;");
        QuickOpenHit file = new(QuickOpenHitKind.FileName, "a.sql", "files", null, null,
            QuickOpenSource.Files, 1, null);

        IReadOnlyList<QuickOpenListEntry> list = QuickOpenSearchService.BuildList(
            [file], [], [], [action], [schema], [history]);

        Assert.Collection(
            list.Where(entry => entry.IsHeader),
            entry => Assert.Equal("actions", entry.HeaderText),
            entry => Assert.Equal("files", entry.HeaderText),
            entry => Assert.Equal("tables and columns", entry.HeaderText),
            entry => Assert.Equal("query history", entry.HeaderText));
    }
}
