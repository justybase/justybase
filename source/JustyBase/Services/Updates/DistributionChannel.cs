namespace JustyBase.Services.Updates;

/// <summary>
/// Velopack update channels. The project ships one build under the <c>JustyBase</c>
/// package id on the standard <c>win</c> channel; the legacy <c>win-slim</c> channel
/// receives the same build during the migration window so existing Slim installations
/// keep updating, and the channel constant keeps the feed separation explicit.
/// </summary>
public static class DistributionChannel
{
    /// <summary>Standard update channel of the single shipping build.</summary>
    public const string Full = "win";

    /// <summary>Legacy Slim channel, mirrored with the same build during migration.</summary>
    public const string Slim = "win-slim";

    /// <summary>Maps a user-facing variant name ("Full" / "Slim" / "light") to its Velopack channel.</summary>
    public static string? FromVariant(string? variant)
        => variant?.Trim().ToLowerInvariant() switch
        {
            "full" => Full,
            "slim" or "light" => Slim,
            _ => null,
        };

    /// <summary>Maps an installed Velopack channel to its user-facing variant name, or null for unknown channels.</summary>
    public static string? ToVariant(string? channel)
        => string.Equals(channel, Full, StringComparison.OrdinalIgnoreCase) ? "Full"
        : string.Equals(channel, Slim, StringComparison.OrdinalIgnoreCase) ? "Slim"
        : null;
}
