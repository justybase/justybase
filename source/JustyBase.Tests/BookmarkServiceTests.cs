using JustyBase.Common;
using JustyBase.Services;

namespace JustyBase.Tests;

public sealed class BookmarkServiceTests
{
    [Fact]
    public void Toggle_adds_removes_and_keeps_lines_sorted()
    {
        var options = new AppOptions();
        int saves = 0;
        var service = new BookmarkService(options, () => saves++);
        string path = Path.Combine(Path.GetTempPath(), "bookmarks", "a.sql");

        Assert.True(service.Toggle(path, 10));
        Assert.True(service.Toggle(path, 3));
        Assert.True(service.IsBookmarked(path, 10));
        Assert.Equal([3, 10], service.GetLines(path));
        Assert.Equal(2, saves);

        Assert.False(service.Toggle(path, 10));
        Assert.Equal([3], service.GetLines(path));
        Assert.Equal(3, saves);
    }

    [Fact]
    public void Bookmarks_follow_the_current_config_after_settings_replace_it()
    {
        var first = new AppOptions();
        AppOptions current = first;
        int saves = 0;
        var service = new BookmarkService(() => current, () => saves++);
        string path = Path.Combine(Path.GetTempPath(), "bookmarks", "replaced.sql");
        string key = BookmarkService.NormalizeKey(path);

        Assert.True(service.Toggle(path, 4));
        Assert.True(first.Bookmarks!.ContainsKey(key));

        // The settings dialog assigns a brand-new AppOptions instance.
        current = new AppOptions();
        Assert.True(service.Toggle(path, 5));

        Assert.True(current.Bookmarks!.ContainsKey(key));
        Assert.Contains(5, current.Bookmarks[key]);
        Assert.DoesNotContain(5, first.Bookmarks[key]);
        Assert.Equal(2, saves);
    }

    [Fact]
    public void Next_and_previous_wrap_around()
    {
        var service = new BookmarkService(new AppOptions());
        string path = Path.Combine(Path.GetTempPath(), "bookmarks", "b.sql");
        service.Toggle(path, 5);
        service.Toggle(path, 9);
        service.Toggle(path, 20);

        Assert.Equal(9, service.NextLine(path, 5));
        Assert.Equal(5, service.NextLine(path, 20));
        Assert.Equal(20, service.PreviousLine(path, 5));
        Assert.Equal(5, service.PreviousLine(path, 9));
        Assert.Equal(-1, service.NextLine(Path.Combine(Path.GetTempPath(), "nope.sql"), 1));
        Assert.Equal(-1, service.PreviousLine(Path.Combine(Path.GetTempPath(), "nope.sql"), 1));
    }

    [Fact]
    public void AllBookmarks_flattens_sorted_by_path_then_line()
    {
        var service = new BookmarkService(new AppOptions());
        string bPath = Path.Combine(Path.GetTempPath(), "bookmarks", "b.sql");
        string aPath = Path.Combine(Path.GetTempPath(), "bookmarks", "a.sql");
        service.Toggle(bPath, 7);
        service.Toggle(aPath, 12);
        service.Toggle(aPath, 2);

        IReadOnlyList<(string FilePath, int Line)> all = service.AllBookmarks();

        Assert.Equal(3, all.Count);
        Assert.Equal((BookmarkService.NormalizeKey(aPath), 2), all[0]);
        Assert.Equal((BookmarkService.NormalizeKey(aPath), 12), all[1]);
        Assert.Equal((BookmarkService.NormalizeKey(bPath), 7), all[2]);
    }

    [Fact]
    public void Toggle_rejects_empty_path_and_bad_lines()
    {
        var service = new BookmarkService(new AppOptions());

        Assert.False(service.Toggle(null, 1));
        Assert.False(service.Toggle("", 1));
        Assert.False(service.Toggle("x.sql", 0));
        Assert.Empty(service.AllBookmarks());
    }

    [Fact]
    public void Untitled_keys_stay_session_keys_instead_of_becoming_paths()
    {
        var service = new BookmarkService(new AppOptions());
        service.Toggle("untitled:doc-1", 4);

        Assert.Equal("untitled:doc-1", Assert.Single(service.AllBookmarks()).FilePath);
        Assert.True(service.IsBookmarked("untitled:doc-1", 4));
    }

    [Fact]
    public void RemoveAll_drops_every_line_of_the_document()
    {
        var service = new BookmarkService(new AppOptions());
        service.Toggle("untitled:doc-2", 1);
        service.Toggle("untitled:doc-2", 2);

        Assert.True(service.RemoveAll("untitled:doc-2"));
        Assert.Empty(service.GetLines("untitled:doc-2"));
        Assert.False(service.RemoveAll("untitled:doc-2"));
    }
}
