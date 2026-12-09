using System.Globalization;
using Avalonia;
using Avalonia.Media;
using JustyBase.Converters;

namespace JustyBase.Helpers;

/// <summary>
/// Resolves the <c>IconKey</c> a <c>TreeGridNode</c> carries to the 16 px bitmap the schema tree
/// and schema search draw. The keys are the production icon families:
/// <c>db:NetezzaSQL</c> for a connection and <c>type:Table</c> / <c>type:Column</c> for objects.
/// </summary>
public static class SchemaIconLookup
{
    private static readonly Dictionary<string, IImage?> Cache = new(StringComparer.Ordinal);
    private static DatabaseIconConverter? _converter;

    public static IImage? Resolve(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        lock (Cache)
        {
            if (Cache.TryGetValue(key, out IImage? cached))
            {
                return cached;
            }
        }

        string name = key.StartsWith("db:", StringComparison.Ordinal) ||
                      key.StartsWith("type:", StringComparison.Ordinal)
            ? key[(key.IndexOf(':') + 1)..]
            : key;

        _converter ??= Application.Current?.TryFindResource("databaseIconConverter", out object? found) == true
            ? found as DatabaseIconConverter
            : null;
        _converter ??= new DatabaseIconConverter();

        IImage? image = _converter.Convert(name, typeof(IImage), null, CultureInfo.InvariantCulture) as IImage;
        lock (Cache)
        {
            Cache[key] = image;
        }

        return image;
    }

    public static string KeyFor(JustyBase.Models.Tools.DbSchemaModel model) =>
        model.ActualTypeInDatabase switch
        {
            JustyBase.PluginCommon.Enums.TypeInDatabaseEnum.Connection =>
                $"db:{model.DatabaseTypeEnumValue}",
            JustyBase.PluginCommon.Enums.TypeInDatabaseEnum.otherNoneEntry => string.Empty,
            _ => $"type:{model.ActualTypeInDatabase}"
        };
}
