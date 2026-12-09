using JustyBase.Common;

namespace JustyBase.Services;

/// <summary>
/// Per-file editor line bookmarks persisted in <see cref="AppOptions.Bookmarks"/>.
/// Keys are normalized absolute paths (case-insensitive on Windows); line lists are
/// kept sorted and duplicate-free. Every mutation persists through the supplied
/// callback and raises <see cref="Changed"/> so editor margins can refresh.
/// </summary>
public sealed class BookmarkService
{
    private readonly AppOptions _options;
    private readonly Action? _persist;
    private readonly Lock _lock = new();

    public BookmarkService(AppOptions options, Action? persist = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _persist = persist;
    }

    public event EventHandler? Changed;

    public static string NormalizeKey(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(filePath.Trim());
        }
        catch (ArgumentException)
        {
            return filePath.Trim();
        }
    }

    public IReadOnlyList<int> GetLines(string? filePath)
    {
        string key = NormalizeKey(filePath);
        if (key.Length == 0)
        {
            return [];
        }

        lock (_lock)
        {
            return Bookmarks.TryGetValue(key, out List<int>? lines) && lines.Count > 0
                ? lines.OrderBy(static line => line).ToList()
                : [];
        }
    }

    public bool IsBookmarked(string? filePath, int line)
    {
        string key = NormalizeKey(filePath);
        if (key.Length == 0 || line < 1)
        {
            return false;
        }

        lock (_lock)
        {
            return Bookmarks.TryGetValue(key, out List<int>? lines) && lines.Contains(line);
        }
    }

    /// <summary>Toggles one line; returns whether it is bookmarked afterwards.</summary>
    public bool Toggle(string? filePath, int line)
    {
        string key = NormalizeKey(filePath);
        if (key.Length == 0 || line < 1)
        {
            return false;
        }

        bool bookmarked;
        lock (_lock)
        {
            if (!Bookmarks.TryGetValue(key, out List<int>? lines))
            {
                lines = [];
                Bookmarks[key] = lines;
            }

            if (lines.Remove(line))
            {
                bookmarked = false;
                if (lines.Count == 0)
                {
                    Bookmarks.Remove(key);
                }
            }
            else
            {
                lines.Add(line);
                lines.Sort();
                bookmarked = true;
            }
        }

        PersistAndNotify();
        return bookmarked;
    }

    /// <summary>Smallest bookmarked line after <paramref name="currentLine"/> (wrapping), or -1.</summary>
    public int NextLine(string? filePath, int currentLine)
    {
        IReadOnlyList<int> lines = GetLines(filePath);
        if (lines.Count == 0)
        {
            return -1;
        }

        foreach (int line in lines)
        {
            if (line > currentLine)
            {
                return line;
            }
        }

        return lines[0];
    }

    /// <summary>Largest bookmarked line before <paramref name="currentLine"/> (wrapping), or -1.</summary>
    public int PreviousLine(string? filePath, int currentLine)
    {
        IReadOnlyList<int> lines = GetLines(filePath);
        if (lines.Count == 0)
        {
            return -1;
        }

        for (int i = lines.Count - 1; i >= 0; i--)
        {
            if (lines[i] < currentLine)
            {
                return lines[i];
            }
        }

        return lines[^1];
    }

    public IReadOnlyList<(string FilePath, int Line)> AllBookmarks()
    {
        lock (_lock)
        {
            return Bookmarks
                .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .SelectMany(static pair => pair.Value
                    .OrderBy(static line => line)
                    .Select(line => (pair.Key, line)))
                .ToList();
        }
    }

    private Dictionary<string, List<int>> Bookmarks => _options.Bookmarks ??= [];

    private void PersistAndNotify()
    {
        _persist?.Invoke();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
