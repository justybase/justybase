using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using System.Globalization;

namespace JustyBase.PluginDatabaseBase.Database;

/// <summary>
/// Instance-owned registry for database service factories and connection caches.
/// Registered as a DI singleton; also exposed via <see cref="Shared"/> for plugin bootstrap.
/// </summary>
public sealed class DatabaseServiceRegistry
{
    private static DatabaseServiceRegistry? _shared;
    private static readonly Lock SharedInitLock = new();

    /// <summary>
    /// Process-wide registry used by static helpers and plugin loaders before/alongside DI.
    /// </summary>
    public static DatabaseServiceRegistry Shared
    {
        get
        {
            if (_shared is not null)
            {
                return _shared;
            }

            lock (SharedInitLock)
            {
                return _shared ??= new DatabaseServiceRegistry();
            }
        }
    }

    /// <summary>
    /// Ensures DI owns the same instance as <see cref="Shared"/> (call from composition root).
    /// </summary>
    public static DatabaseServiceRegistry UseSharedInstance() => Shared;

    private readonly Dictionary<string, IDatabaseService> _cachedDbServices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lockCachedDbServices = new();
    private readonly Dictionary<DatabaseTypeEnum, DatabaseServiceFactory> _implementations = [];
    private readonly Lock _lockImplementations = new();
    private readonly SshTunnelManager _sshTunnels = new();

    public event Action? SchemaCacheLoaded;

    private void NotifySchemaCacheLoaded() => SchemaCacheLoaded?.Invoke();

    /// <summary>
    /// Single normalization point for connection names. Credentials storage
    /// (<c>LoginDataDic</c>) is case-insensitive, so the service cache must be
    /// too — otherwise "MyConn" and "MYCONN" silently create two services and
    /// two sets of pooled connections for one saved connection.
    /// </summary>
    internal static string NormalizeConnectionName(string connectionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        return connectionName.Trim().ToUpperInvariant();
    }

    public void AddDatabaseImplementation(
        DatabaseTypeEnum databaseTypeEnum,
        DatabaseServiceFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_lockImplementations)
        {
            _implementations[databaseTypeEnum] = factory;
        }
    }

    public bool HasDatabaseImplementation(DatabaseTypeEnum typedDriver)
    {
        lock (_lockImplementations)
        {
            return _implementations.ContainsKey(typedDriver);
        }
    }

    public void RemoveCachedConnection(string connectionName)
    {
        if (string.IsNullOrWhiteSpace(connectionName))
        {
            return;
        }

        string normalized = NormalizeConnectionName(connectionName);
        IDatabaseService? removedService = null;
        lock (_lockCachedDbServices)
        {
            if (_cachedDbServices.TryGetValue(normalized, out var cachedService))
            {
                removedService = cachedService;
                _cachedDbServices.Remove(normalized);
            }
        }

        removedService?.ClearCachedData();
        _sshTunnels.StopCached(normalized);
    }

    /// <summary>Stops a transient (connection-test) SSH tunnel started for the connection.</summary>
    public void StopTransientSshTunnel(string connectionName) =>
        _sshTunnels.StopTransient(NormalizeConnectionName(connectionName));

    /// <summary>Stops every live tunnel; called once when the application window closes.</summary>
    public void StopAllSshTunnels() => _sshTunnels.StopAll();

    public IReadOnlyList<IDatabaseService> GetCachedServices()
    {
        lock (_lockCachedDbServices)
        {
            return _cachedDbServices.Values.ToList();
        }
    }

    public bool IsDatabaseConnected(string connectionName)
        => GetDatabaseConnectedLevel(connectionName) >= DatabaseConnectedLevel.Connected;

    public DatabaseConnectedLevel GetDatabaseConnectedLevel(string connectionName)
    {
        if (string.IsNullOrWhiteSpace(connectionName)
            || !TryGetCachedService(NormalizeConnectionName(connectionName), out IDatabaseService? value))
        {
            return DatabaseConnectedLevel.NotConnected;
        }

        return value?.ConnectedLevel ?? DatabaseConnectedLevel.NotConnected;
    }

    public bool IsDriverRegistered(IDatabaseInfo? databaseInfo, string connectionName)
    {
        if (databaseInfo?.LoginDataDic is not null
            && databaseInfo.LoginDataDic.TryGetValue(connectionName, out var loginDataModel))
        {
            DatabaseTypeEnum typedDriver = DatabaseServiceHelpers.StringToDatabaseTypeEnum(loginDataModel.Driver);
            return HasDatabaseImplementation(typedDriver);
        }

        return false;
    }

    public IDatabaseService? GetDatabaseService(
        IDatabaseInfo? databaseInfo,
        string connectionName,
        bool forceRefresh = false,
        bool delayCache = false,
        int connectionTimeout = 0,
        Action<string>? messageAction = null,
        IDatabaseService? ownDatabaseService = null)
    {
        ArgumentNullException.ThrowIfNull(connectionName);

        // Cache key only: LoginDataDic is case-insensitive, so "MyConn" and
        // "MYCONN" must resolve to one cached service. The display Name and
        // stored LoginDataModel keep the caller's original casing.
        string cacheKey = NormalizeConnectionName(connectionName);

        if (forceRefresh)
        {
            RemoveCachedConnection(cacheKey);
        }

        if (TryGetCachedService(cacheKey, out var cachedService1))
        {
            return cachedService1;
        }

        IDatabaseService? databaseService;
        if (ownDatabaseService is null
            && databaseInfo?.LoginDataDic is not null
            && databaseInfo.LoginDataDic.TryGetValue(connectionName, out var loginDataModel))
        {
            string? userName = loginDataModel.UserName;
            string? password = loginDataModel.Password;
            string? port = loginDataModel.Port;
            string? ip = loginDataModel.Server;
            string? db = loginDataModel.Database;
            string driver = loginDataModel.Driver;
            loginDataModel.ConnectionName = connectionName;

            DatabaseTypeEnum typedDriver = DatabaseServiceHelpers.StringToDatabaseTypeEnum(driver);
            var connectionOptions = new DbConnectionOptions(
                Username: userName ?? string.Empty,
                Password: password ?? string.Empty,
                Port: port ?? string.Empty,
                Ip: ip ?? string.Empty,
                Database: db ?? string.Empty,
                ConnectionTimeout: connectionTimeout)
            {
                Db2Options = loginDataModel.Db2Options,
                OracleOptions = loginDataModel.OracleOptions,
                SshOptions = loginDataModel.SshOptions,
                SslMode = loginDataModel.SslMode,
            };

            if (loginDataModel.SshOptions is { Enabled: true } sshOptions)
            {
                try
                {
                    (string sshHost, int sshPort) = ResolveSshTarget(ip, port, typedDriver);
                    connectionOptions = ApplySshTunnel(
                        cacheKey, sshOptions, sshHost, sshPort, transient: false, connectionOptions);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    (databaseInfo?.GlobalLoggerObject ?? ISimpleLogger.EmptyLogger).TrackError(ex, isCrash: false);
                    messageAction?.Invoke($"SSH tunnel failed: {ex.Message}");
                    return null;
                }
            }

            databaseService = CreateDbInstanceService(
                typedDriver,
                connectionOptions,
                databaseInfo.GetDataDir());
            if (databaseService is ILoginDataAwareDatabaseService loginDataAwareDatabaseService)
            {
                loginDataAwareDatabaseService.ApplyLoginData(loginDataModel);
            }
        }
        else
        {
            databaseService = ownDatabaseService;
        }

        if (databaseService is null)
        {
            throw new InvalidOperationException("databaseService should not be null");
        }

        databaseService = CacheDatabaseService(cacheKey, databaseService);
        databaseService.Logger = databaseInfo?.GlobalLoggerObject ?? ISimpleLogger.EmptyLogger;
        databaseService.ConnectedLevel = DatabaseConnectedLevel.Connected;
        databaseService.Name = connectionName;

        if (!delayCache)
        {
            try
            {
                databaseService.CacheMainDictionary();
                NotifySchemaCacheLoaded();
            }
            catch (Exception ex)
            {
                databaseService.Logger.TrackError(ex, isCrash: false);
                RemoveCachedService(cacheKey);
                messageAction?.Invoke($"ERROR {ex.Message}");
                return null;
            }
        }
        else
        {
            Task.Run(() =>
            {
                try
                {
                    databaseService.CacheMainDictionary();
                    NotifySchemaCacheLoaded();
                }
                catch (Exception ex)
                {
                    databaseService.Logger.TrackError(ex, isCrash: false);
                    RemoveCachedService(cacheKey);
                    messageAction?.Invoke($"ERROR {ex.Message}");
                }
            }).ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        return databaseService;
    }

    /// <summary>
    /// Builds a transient (non-cached) service for connection testing.
    /// Unlike <see cref="GetDatabaseService"/>, it never touches the shared cache,
    /// never triggers <c>CacheMainDictionary</c> / <see cref="SchemaCacheLoaded"/>,
    /// and therefore has no global <c>CacheLock</c> or background schema-load side effects.
    /// The caller owns the instance and must dispose connections it opens.
    /// </summary>
    public IDatabaseService CreateTransientService(
        LoginDataModel loginData,
        string dataDirectory,
        int connectionTimeout = 15,
        ISimpleLogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(loginData);

        DatabaseTypeEnum typedDriver = DatabaseServiceHelpers.StringToDatabaseTypeEnum(loginData.Driver);
        var connectionOptions = new DbConnectionOptions(
            Username: loginData.UserName ?? string.Empty,
            Password: loginData.Password ?? string.Empty,
            Port: loginData.Port ?? string.Empty,
            Ip: loginData.Server ?? string.Empty,
            Database: loginData.Database ?? string.Empty,
            ConnectionTimeout: connectionTimeout > 0 ? connectionTimeout : 15)
        {
            Db2Options = loginData.Db2Options,
            OracleOptions = loginData.OracleOptions,
            SshOptions = loginData.SshOptions,
            SslMode = loginData.SslMode,
        };

        if (loginData.SshOptions is { Enabled: true } sshOptions)
        {
            (string sshHost, int sshPort) = ResolveSshTarget(loginData.Server, loginData.Port, typedDriver);
            connectionOptions = ApplySshTunnel(
                NormalizeConnectionName(loginData.ConnectionName ?? string.Empty),
                sshOptions,
                sshHost,
                sshPort,
                transient: true,
                connectionOptions);
        }

        IDatabaseService databaseService = CreateDbInstanceService(
            typedDriver,
            connectionOptions,
            dataDirectory);
        if (databaseService is ILoginDataAwareDatabaseService loginDataAware)
        {
            loginDataAware.ApplyLoginData(loginData);
        }

        databaseService.Logger = logger ?? ISimpleLogger.EmptyLogger;
        databaseService.ConnectedLevel = DatabaseConnectedLevel.NotConnected;
        databaseService.Name = loginData.ConnectionName ?? string.Empty;
        return databaseService;
    }

    private DbConnectionOptions ApplySshTunnel(
        string connectionName,
        SshTunnelOptions sshOptions,
        string targetHost,
        int targetPort,
        bool transient,
        DbConnectionOptions options)
    {
        SshTunnel tunnel = transient
            ? _sshTunnels.StartTransient(connectionName, sshOptions, targetHost, targetPort)
            : _sshTunnels.StartCached(connectionName, sshOptions, targetHost, targetPort);
        return options with
        {
            Ip = "127.0.0.1",
            Port = tunnel.LocalPort.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static (string Host, int Port) ResolveSshTarget(string? host, string? port, DatabaseTypeEnum typedDriver)
    {
        string targetHost = host ?? string.Empty;
        int targetPort = ResolveTargetPort(port, typedDriver);

        // MySQL profiles may carry "host:port" in Server; ssh -L needs them split.
        int colon = targetHost.IndexOf(':');
        if (colon > 0
            && colon == targetHost.LastIndexOf(':')
            && int.TryParse(targetHost[(colon + 1)..], out int embeddedPort)
            && embeddedPort > 0)
        {
            targetHost = targetHost[..colon];
            targetPort = embeddedPort;
        }

        return (targetHost, targetPort);
    }

    private static int ResolveTargetPort(string? port, DatabaseTypeEnum typedDriver)
    {
        if (int.TryParse(port, out int parsed) && parsed > 0)
        {
            return parsed;
        }

        return typedDriver switch
        {
            DatabaseTypeEnum.NetezzaSQL => 5480,
            DatabaseTypeEnum.PostgreSql => 5432,
            DatabaseTypeEnum.MySql => 3306,
            DatabaseTypeEnum.DB2 => 50000,
            DatabaseTypeEnum.Oracle => 1521,
            DatabaseTypeEnum.MsSqlTrusted => 1433,
            _ => 22,
        };
    }

    private IDatabaseService CreateDbInstanceService(
        DatabaseTypeEnum typedDriver,
        DbConnectionOptions options,
        string tempDirectory)
    {
        DatabaseServiceFactory? creator;
        lock (_lockImplementations)
        {
            _implementations.TryGetValue(typedDriver, out creator);
        }

        if (creator is null)
        {
            throw new NotSupportedException("database is not supported");
        }

        IDatabaseService databaseService = creator(options);
        databaseService.TempDataDirectory = tempDirectory;
        return databaseService;
    }

    private bool TryGetCachedService(string connectionName, out IDatabaseService? databaseService)
    {
        lock (_lockCachedDbServices)
        {
            return _cachedDbServices.TryGetValue(connectionName, out databaseService);
        }
    }

    private IDatabaseService CacheDatabaseService(string connectionName, IDatabaseService databaseService)
    {
        lock (_lockCachedDbServices)
        {
            if (_cachedDbServices.TryGetValue(connectionName, out var cachedService))
            {
                return cachedService;
            }

            _cachedDbServices[connectionName] = databaseService;
            return databaseService;
        }
    }

    private void RemoveCachedService(string connectionName)
    {
        // Route through the shared removal so the service and its SSH tunnel are both
        // released (a failed schema load used to keep a stale forward alive).
        RemoveCachedConnection(connectionName);
    }
}
