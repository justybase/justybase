using JustyBase.Common.Models;
using JustyBase.Helpers.Shared;
using JustyBase.PluginCommon.Enums;
using JustyBase.Services.Documents;

namespace JustyBase.ViewModels.Documents;

/// <summary>
/// Connection safety badge and tab-title prefix for SQL documents. The badge
/// text comes from the selected connection's safety mode/environment tag; the
/// title prefix ("[PRODUCTION] file.sql") makes the guard visible even when
/// the editor toolbar is not.
/// </summary>
public sealed partial class SqlDocumentViewModel
{
    /// <summary>Badge for the selected connection, or null when it carries no guard/tag.</summary>
    public string? ConnectionSafetyBadgeText
    {
        get
        {
            if (SelectedConnectionIndex < 0 || SelectedConnectionIndex >= SqlDocumentViewModelHelper.ConnectionsList.Count)
            {
                return null;
            }

            ConnectionItem item = SqlDocumentViewModelHelper.ConnectionsList[SelectedConnectionIndex];
            return SqlSafetyGate.BuildBadgeText(item.SafetyMode, item.EnvironmentTag);
        }
    }

    public bool HasConnectionSafetyBadge => ConnectionSafetyBadgeText is not null;

    private void RefreshConnectionSafetyBadge()
    {
        OnPropertyChanged(nameof(ConnectionSafetyBadgeText));
        OnPropertyChanged(nameof(HasConnectionSafetyBadge));
    }

    private void RefreshTitleSafetyPrefix()
    {
        if (string.IsNullOrEmpty(Title))
        {
            return;
        }

        Title = ApplyConnectionSafetyPrefix(Title, ConnectionSafetyBadgeText);
    }

    /// <summary>
    /// Replaces any existing safety prefix of <paramref name="title"/> with
    /// <paramref name="badgeText"/> (or drops it when null), preserving the
    /// dirty-document asterisk suffix.
    /// </summary>
    internal static string ApplyConnectionSafetyPrefix(string? title, string? badgeText)
    {
        if (string.IsNullOrEmpty(title))
        {
            return title ?? string.Empty;
        }

        bool dirty = title.EndsWith('*');
        string core = dirty ? title[..^1] : title;

        if (core.StartsWith('['))
        {
            int close = core.IndexOf(']');
            if (close > 1 && IsSafetyBadgeText(core[1..close]))
            {
                core = core[(close + 1)..].TrimStart();
            }
        }

        string result = badgeText is null ? core : $"[{badgeText}] {core}";
        return dirty ? result + "*" : result;
    }

    private static bool IsSafetyBadgeText(string inside)
    {
        foreach (string part in inside.Split('·'))
        {
            string token = part.Trim();
            if (token is "PRODUCTION" or "READ-ONLY" or "DEV" or "TEST" or "PROD")
            {
                return true;
            }
        }

        return false;
    }
}
