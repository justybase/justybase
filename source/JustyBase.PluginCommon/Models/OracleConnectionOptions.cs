namespace JustyBase.PluginCommon.Models;

/// <summary>
/// Oracle-specific connection options stored beside the generic login data.
/// Every field is optional: null/empty keeps the legacy behavior (EZCONNECT
/// <c>host:port/service</c> built from the server, port and database fields).
/// The driver applies these per connection through
/// <c>OracleConnectionStringBuilder</c> properties (TNS admin directory,
/// wallet location, DBA privilege) instead of mutating process-global
/// <c>OracleConfiguration</c> state.
/// </summary>
public sealed record OracleConnectionOptions
{
    /// <summary>
    /// Full data source override (EZCONNECT string, TNS alias or descriptor),
    /// used verbatim instead of host/port/database composition.
    /// </summary>
    public string? ConnectStringOverride { get; init; }

    /// <summary>Directory holding <c>tnsnames.ora</c>/<c>sqlnet.ora</c> (ODP.NET <c>TnsAdmin</c>), applied per connection.</summary>
    public string? TnsAdminDirectory { get; init; }

    /// <summary>Wallet directory for TCPS (ODP.NET <c>WalletLocation</c>); defaults to <see cref="TnsAdminDirectory"/> when set.</summary>
    public string? WalletDirectory { get; init; }

    /// <summary>
    /// DBA privilege role (<c>DBA Privilege</c>): <c>SYSDBA</c>, <c>SYSOPER</c>,
    /// <c>SYSASM</c>, <c>SYSBACKUP</c>, <c>SYSDG</c>, <c>SYSKM</c>, <c>SYSRAC</c>.
    /// Empty/null means a normal connection.
    /// </summary>
    public string? Role { get; init; }

    /// <summary>Interpret the database field as an instance SID (<c>host:port:SID</c>) instead of a service name.</summary>
    public bool UseSid { get; init; }

    /// <summary>Session current schema applied after connect (<c>ALTER SESSION SET CURRENT_SCHEMA</c>).</summary>
    public string? CurrentSchema { get; init; }

    /// <summary>Session <c>NLS_DATE_FORMAT</c> applied after connect.</summary>
    public string? NlsDateFormat { get; init; }

    /// <summary>Session <c>NLS_TIMESTAMP_FORMAT</c> applied after connect.</summary>
    public string? NlsTimestampFormat { get; init; }

    /// <summary>Session <c>NLS_LANGUAGE</c> applied after connect.</summary>
    public string? NlsLanguage { get; init; }

    /// <summary>Session <c>NLS_TERRITORY</c> applied after connect.</summary>
    public string? NlsTerritory { get; init; }
}
