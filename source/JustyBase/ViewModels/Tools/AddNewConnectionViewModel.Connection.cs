using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using JustyBase.Common.Contracts;
using JustyBase.Common.Models;
using JustyBase.Helpers.Shared;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services;
using JustyBase.SqliteDriver.Samples;
using Avalonia.Platform.Storage;
using System.Collections.ObjectModel;
using System.Data.Common;

namespace JustyBase.ViewModels.Tools;

public sealed partial class AddNewConnectionViewModel
{
    private readonly IGeneralApplicationData _generalApplicationData;
    private readonly IAvaloniaSpecificHelpers _avaloniaSpecificHelpers;
    private readonly IMessageForUserTools? _messageForUserTools;
    private readonly ISimpleLogger _simpleLogger;
    private readonly Services.Documents.IDatabaseServiceResolver? _resolver;
    private string _previousDriverDefaultPort = string.Empty;

    private static readonly IReadOnlyList<ConnectionDriverOption> _driversList =
    [
#if POSTGRES
        new("Postgres", "PostgreSQL", "Open-source relational database", "5432", true, false),
#endif
#if MYSQL
        new("MySQL", "MySQL", "Popular relational database", "3306", true, false),
#endif
#if ORACLE
        new("Oracle", "Oracle", "Enterprise relational database", "1521", true, false),
#endif
#if DB2
        new("DB2", "IBM Db2", "IBM relational database", "50000", true, false),
#endif
        new("NetezzaSQL", "Netezza", "Analytics and data warehouse database", "5480", true, false),
        new("SQLite", "SQLite", "Local database file", string.Empty, false, true),
#if DUCKDB
        new("DuckDB", "DuckDB", "Local analytical database file", string.Empty, false, true),
#endif
#if EXCEL_SQL
        new("Excel", "Excel / File SQL", "Query XLSX and XLSB workbooks with SQL", string.Empty, false, true),
#endif
#if ACCESS
        new("Access", "Microsoft Access", "Query and edit MDB and ACCDB files", string.Empty, false, true),
#endif
    ];

    public AddNewConnectionViewModel(IFactory factory, IGeneralApplicationData generalApplicationData, IMessageForUserTools messageForUserTools, ISimpleLogger simpleLogger, IAvaloniaSpecificHelpers avaloniaSpecificHelpers, Services.Documents.IDatabaseServiceResolver? resolver = null)
    {
        _generalApplicationData = generalApplicationData;
        _avaloniaSpecificHelpers = avaloniaSpecificHelpers;
        _messageForUserTools = messageForUserTools;
        _simpleLogger = simpleLogger;
        _resolver = resolver;
        this.Factory = factory;

        InitializeCommandsAndSamples();
    }

    private void InitializeCommandsAndSamples()
    {
        AddNewCommand = new AsyncRelayCommand(AddNewAsync);
        DeleteCommand = new RelayCommand(Delete);
        CloneConnectionCommand = new RelayCommand(CloneConnection);
        RefreshConnectionsCommand = new RelayCommand(RefreshConnections);
        TestConnectionCommand = new AsyncRelayCommand(TestConnectionAsync, CanTestConnection);
        OpenDatabaseFileCommand = new AsyncRelayCommand(OpenDatabaseFileAsync);
        CreateDatabaseFileCommand = new AsyncRelayCommand(CreateDatabaseFileAsync);
        UseMemoryDatabaseCommand = new RelayCommand(UseMemoryDatabase);
        SelectedSqliteSamplePack = SqliteSampleCatalog.Packs[0];
        foreach (ConnectionDriverOption driver in _driversList)
        {
            VisibleDrivers.Add(driver);
        }
        SelectedDriver = _driversList[0];
        UpdateSqliteSampleObjects();
    }

    public ICommand AddNewCommand { get; private set; } = null!;
    public ICommand DeleteCommand { get; private set; } = null!;
    public ICommand CloneConnectionCommand { get; private set; } = null!;
    public ICommand RefreshConnectionsCommand { get; private set; } = null!;
    public ICommand TestConnectionCommand { get; private set; } = null!;
    public ICommand OpenDatabaseFileCommand { get; private set; } = null!;
    public ICommand CreateDatabaseFileCommand { get; private set; } = null!;
    public ICommand UseMemoryDatabaseCommand { get; private set; } = null!;

    [ObservableProperty]
    public partial bool ShowExistings { get; set; } = true;

    [ObservableProperty]
    public partial string DriverSearchText { get; set; } = string.Empty;

    public ObservableCollection<ConnectionDriverOption> VisibleDrivers { get; } = [];

    [ObservableProperty]
    public partial ConnectionDriverOption? SelectedDriver { get; set; }

    [ObservableProperty]
    public partial bool IsTestingConnection { get; set; }

    [ObservableProperty]
    public partial bool HasConnectionTestResult { get; set; }

    [ObservableProperty]
    public partial bool ConnectionTestIsSuccess { get; set; }

    [ObservableProperty]
    public partial string ConnectionTestStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConnectionTestDetails { get; set; } = string.Empty;

    public bool CanSave => !IsTestingConnection && IsFormComplete;
    public bool CanTest => !IsTestingConnection && IsFormComplete;
    public bool IsConnectionTestVisible => HasConnectionTestResult || IsTestingConnection;

    public string DriverError { get; private set; } = string.Empty;
    public string NameError { get; private set; } = string.Empty;
    public string ServerError { get; private set; } = string.Empty;
    public string PortError { get; private set; } = string.Empty;
    public string DatabaseError { get; private set; } = string.Empty;
    public string UserNameError { get; private set; } = string.Empty;
    public bool HasNameError => !string.IsNullOrEmpty(NameError);
    public bool HasServerError => !string.IsNullOrEmpty(ServerError);
    public bool HasPortError => !string.IsNullOrEmpty(PortError);
    public bool HasDatabaseError => !string.IsNullOrEmpty(DatabaseError);
    public bool HasUserNameError => !string.IsNullOrEmpty(UserNameError);

    public bool IsFormComplete
        => !string.IsNullOrWhiteSpace(ConName)
            && SelectedDriver is not null
            && (SelectedDriver.UsesFilePath || !string.IsNullOrWhiteSpace(Server))
            && (!IsPortVisible || int.TryParse(Port, out int port) && port is > 0 and <= 65535)
            && !string.IsNullOrWhiteSpace(Database)
            && (!IsAuthenticationVisible || !string.IsNullOrWhiteSpace(UserName))
            && (!IsSshVisible || !SshEnabled || !string.IsNullOrWhiteSpace(SshHost));

    public Action? CloseWindowAction { get; set; }

    private async Task AddNewAsync()
    {
        ValidateForm(checkDuplicate: !ShowExistings);
        if (!CanSave)
        {
            return;
        }

        try
        {
            string connectionName = ConName.Trim();
            if (CreateSampleDatabase && IsSqlite)
            {
                if (SelectedSqliteSamplePack is null)
                {
                    throw new InvalidOperationException("Choose a SQLite sample database.");
                }

                DatabaseServiceHelpers.RemoveCachedConnection(connectionName);
                await SqliteSampleDatabaseBuilder.CreateAsync(
                    Server ?? string.Empty,
                    Database ?? string.Empty,
                    SelectedSqliteSamplePack,
                    SqliteSampleObjects.Where(item => item.IsSelected).Select(item => item.Definition.Id));
            }

            string databaseForSave = Database ?? string.Empty;
            string serverForSave = Server ?? string.Empty;
            string driverName = SelectedDriver!.Id;
            bool saved = _generalApplicationData.AddToOrEditLoginData(
                connectionName,
                databaseForSave,
                driverName,
                Pass,
                UserName,
                serverForSave,
                Port);
            if (!saved)
            {
                throw new InvalidOperationException("The connection could not be saved.");
            }

            ApplySelectedDriverOptions(connectionName);
            _generalApplicationData.SaveConfig();
            Refresh(saved);
            CloseWindowAction?.Invoke();
        }
        catch (Exception ex)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            _messageForUserTools?.ShowSimpleMessageBoxInstance(ex);
        }
    }

    private async Task TestConnectionAsync()
    {
        // Re-entrancy guard: AsyncRelayCommand CanExecute is advisory; a second
        // click or Enter key while a test is in flight must not start another probe.
        if (IsTestingConnection)
        {
            return;
        }

        ValidateForm();
        if (!CanTest)
        {
            return;
        }

        IsTestingConnection = true;
        HasConnectionTestResult = false;
        ConnectionTestStatus = "Testing connection...";
        ConnectionTestDetails = string.Empty;
        NotifyCommandState();

        // Build an in-memory probe from the form. The live LoginDataDic is never
        // touched here: mutating it (and restoring in finally) raced with
        // SaveConfig on window close / unobserved-exception handler and could
        // persist half-tested credentials.
        string connectionName = ConName.Trim().ToUpperInvariant();
        var probe = new LoginDataModel
        {
            ConnectionName = connectionName,
            Driver = SelectedDriver!.Id,
            Database = Database,
            Server = Server,
            Port = Port,
            UserName = UserName,
            Password = Pass,
            AccessOptions = IsAccess
                ? new AccessConnectionOptions { ReadOnly = AccessReadOnly }
                : null,
            Db2Options = BuildDb2Options(),
            OracleOptions = BuildOracleOptions(),
            SshOptions = BuildSshOptions(),
            SslMode = BuildSslMode(),
            SafetyMode = BuildSafetyMode(),
            EnvironmentTag = BuildEnvironmentTag(),
            RequireWhereForMutations = UseAutomaticWhereRule ? null : RequireWhereForMutations,
        };

        try
        {
            // Off the UI thread. The transient service never touches the shared
            // registry cache and never triggers CacheMainDictionary /
            // SchemaCacheLoaded, so a slow/unreachable host cannot freeze the UI
            // via the static CacheLock or background schema fan-out.
            // Outer WaitAsync is a safety net for providers that ignore the
            // OpenAsync CancellationToken (ODBC/UCanAccess/DuckDB): the UI
            // unblocks after ~20s even if the worker thread is still stuck in
            // a native connect.
            await Task.Run(async () =>
            {
                IDatabaseService? service = _resolver is not null
                    ? _resolver.CreateTransientService(_generalApplicationData, probe, connectionTimeout: 15)
                    : DatabaseServiceHelpers.CreateTransientService(
                        probe,
                        _generalApplicationData.GetDataDir(),
                        connectionTimeout: 15,
                        logger: _simpleLogger);
                if (service is null)
                {
                    throw new InvalidOperationException("The selected database driver is not available.");
                }

                await using DbConnection connection = service.GetConnection(null, pooling: false);
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
                await connection.OpenAsync(timeout.Token).ConfigureAwait(false);
                if (service is IDatabaseConnectionConfigurator configurator)
                {
                    configurator.ConfigureOpenConnection(connection);
                }
            }).WaitAsync(TimeSpan.FromSeconds(20));

            ConnectionTestIsSuccess = true;
            ConnectionTestStatus = "Connection successful";
            ConnectionTestDetails = $"Connected to {SelectedDriver.DisplayName}.";
        }
        catch (TimeoutException)
        {
            ConnectionTestIsSuccess = false;
            ConnectionTestStatus = "Connection timed out";
            ConnectionTestDetails = "The database did not respond within 20 seconds.";
        }
        catch (OperationCanceledException)
        {
            ConnectionTestIsSuccess = false;
            ConnectionTestStatus = "Connection timed out";
            ConnectionTestDetails = "The database did not respond within 15 seconds.";
        }
        catch (Exception ex)
        {
            _simpleLogger.TrackError(ex, isCrash: false);
            ConnectionTestIsSuccess = false;
            ConnectionTestStatus = "Connection failed";
            ConnectionTestDetails = ex.Message;
        }
        finally
        {
            if (probe.SshOptions is { Enabled: true })
            {
                DatabaseServiceHelpers.StopTransientSshTunnel(connectionName);
            }

            HasConnectionTestResult = true;
            IsTestingConnection = false;
            NotifyCommandState();
        }
    }

    private bool CanTestConnection() => CanTest;

    private void Delete()
    {
        if (string.IsNullOrWhiteSpace(ConName))
        {
            return;
        }

        bool deleted = _generalApplicationData.DeleteFromLoginData(ConName);
        if (deleted)
        {
            DatabaseServiceHelpers.RemoveCachedConnection(ConName);
            _generalApplicationData.SaveConfig();
        }

        int selIndex = Refresh(deleted);
        if (ConnectionList.Any())
        {
            selIndex--;
            SelectedConnection = selIndex >= 0 && selIndex < ConnectionList.Count
                ? ConnectionList[selIndex]
                : ConnectionList[0];
        }
    }

    private int Refresh(bool changed)
    {
        int selIndex = SelectedConnectionIndex;
        if (changed && _messageForUserTools is not null)
        {
            SqlDocumentViewModelHelper.SetConnectionList(_generalApplicationData, _messageForUserTools, _simpleLogger, true);
        }

        RefreshConnections();
        return selIndex;
    }

    [ObservableProperty]
    public partial int SelectedConnectionIndex { get; set; }

    private void CloneConnection()
    {
        ValidateForm();
        if (!CanSave || string.IsNullOrWhiteSpace(ConName))
        {
            return;
        }

        string cloneName = ConName.Trim() + "_Clone";
        _generalApplicationData.AddToOrEditLoginData(cloneName, Database, SelectedDriver!.Id, Pass, UserName, Server, Port);
        ApplySelectedDriverOptions(cloneName.ToUpperInvariant());
        _generalApplicationData.SaveConfig();
        Refresh(true);
        if (ConnectionList.Any())
        {
            SelectedConnection = ConnectionList[^1];
        }
    }

    [ObservableProperty]
    public partial string ConName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DriverIndex { get; set; }

    [ObservableProperty]
    public partial bool CreateSampleDatabase { get; set; }

    [ObservableProperty]
    public partial SqliteSamplePack? SelectedSqliteSamplePack { get; set; }

    [ObservableProperty]
    public partial string Server { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Port { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Database { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    public string Pass
    {
        get;
        set
        {
            SetProperty(ref field, value);
            ValidateForm();
        }
    } = string.Empty;

    public IReadOnlyList<ConnectionDriverOption> DriversList => _driversList;
    public IReadOnlyList<SqliteSamplePack> SqliteSamplePacks => SqliteSampleCatalog.Packs;
    public ObservableCollection<SqliteSampleObjectOption> SqliteSampleObjects { get; } = [];

    public bool IsSqlite => SelectedDriver?.Id == "SQLite";
    public bool IsAccess => SelectedDriver?.Id == "Access";
    public bool IsExcel => SelectedDriver?.Id == "Excel";
    public bool IsDb2 => SelectedDriver?.Id == "DB2";
    public bool IsOracle => SelectedDriver?.Id == "Oracle";
    public IReadOnlyList<string> OracleRoleOptions { get; } = ["Normal", "SYSDBA", "SYSOPER", "SYSASM", "SYSBACKUP", "SYSDG", "SYSKM", "SYSRAC"];
    public bool IsPortVisible => SelectedDriver is not null && !SelectedDriver.UsesFilePath;
    public bool IsAuthenticationVisible => SelectedDriver?.RequiresAuthentication == true;
    public bool IsCredentialsVisible => IsAuthenticationVisible || IsAccess;
    public bool IsDatabaseVisible => SelectedDriver is not null;
    public bool IsFileDatabase => SelectedDriver?.UsesFilePath == true;
    public bool CanCreateFile => IsSqlite || SelectedDriver?.Id == "DuckDB";
    public bool CanUseMemory => CanCreateFile;
    public bool IsSqliteSampleVisible => !ShowExistings && IsSqlite;
    public string ServerLabel => SelectedDriver?.UsesFilePath == true ? "Folder (optional)" : "Host";
    public string DatabaseLabel => SelectedDriver?.UsesFilePath == true ? "Database file" : "Database";
    public string ServerWatermark => SelectedDriver?.UsesFilePath == true ? "Optional folder" : "db.example.com";
    public string DatabaseWatermark => SelectedDriver?.Id switch
    {
        "Excel" => "Path to .xlsx or .xlsb",
        "Access" => "Path to .mdb or .accdb",
        _ when SelectedDriver?.UsesFilePath == true => "Path to .db file",
        _ => "Database name"
    };
    public string DatabaseFileHint => Database.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
        ? "The database will live only for the duration of the session."
        : string.IsNullOrWhiteSpace(Database)
            ? SelectedDriver?.Id switch
            {
                "Excel" => "Choose an .xlsx or .xlsb workbook.",
                "Access" => "Choose an .mdb or .accdb database.",
                _ => "Choose an existing file, create a new one, or use an in-memory database."
            }
            : Database;
    public string SelectedSqliteSampleDescription => SelectedSqliteSamplePack?.Description ?? string.Empty;
    public ObservableCollection<ConnectionItem> ConnectionList => SqlDocumentViewModelHelper.ConnectionsList;

    public ConnectionItem? SelectedConnection
    {
        get;
        set
        {
            SetProperty(ref field, value);
            if (value is null || !_generalApplicationData.LoginDataDic.TryGetValue(value.Name, out LoginDataModel? data))
            {
                return;
            }

            ConName = value.Name;
            SelectedDriver = _driversList.FirstOrDefault(driver => driver.Id == data.Driver);
            Server = data.Server ?? string.Empty;
            Port = data.Port ?? string.Empty;
            Database = data.Database ?? string.Empty;
            UserName = data.UserName ?? string.Empty;
            Pass = data.Password ?? string.Empty;
            AccessReadOnly = data.AccessOptions?.ReadOnly ?? true;
            Db2CurrentSchema = data.Db2Options?.CurrentSchema ?? string.Empty;
            Db2UseSsl = data.Db2Options?.UseSsl ?? false;
            Db2StatementTimeoutSeconds = data.Db2Options?.StatementTimeoutSeconds?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            OracleConnectString = data.OracleOptions?.ConnectStringOverride ?? string.Empty;
            OracleTnsAdminDirectory = data.OracleOptions?.TnsAdminDirectory ?? string.Empty;
            OracleWalletDirectory = data.OracleOptions?.WalletDirectory ?? string.Empty;
            OracleRole = string.IsNullOrWhiteSpace(data.OracleOptions?.Role) ? "Normal" : data.OracleOptions.Role;
            OracleUseSid = data.OracleOptions?.UseSid ?? false;
            OracleCurrentSchema = data.OracleOptions?.CurrentSchema ?? string.Empty;
            OracleNlsDateFormat = data.OracleOptions?.NlsDateFormat ?? string.Empty;
            OracleNlsTimestampFormat = data.OracleOptions?.NlsTimestampFormat ?? string.Empty;
            OracleNlsLanguage = data.OracleOptions?.NlsLanguage ?? string.Empty;
            OracleNlsTerritory = data.OracleOptions?.NlsTerritory ?? string.Empty;
            SshEnabled = data.SshOptions?.Enabled ?? false;
            SshHost = data.SshOptions?.Host ?? string.Empty;
            SshPort = (data.SshOptions?.Port ?? 22).ToString(System.Globalization.CultureInfo.InvariantCulture);
            SshUserName = data.SshOptions?.UserName ?? string.Empty;
            SshIdentityFile = data.SshOptions?.IdentityFile ?? string.Empty;
            SslMode = data.SslMode ?? string.Empty;
            SelectedSafetyMode = data.SafetyMode.ToString();
            SelectedEnvironmentTag = data.EnvironmentTag.ToString();
            UseAutomaticWhereRule = data.RequireWhereForMutations is null;
            RequireWhereForMutations = data.RequireWhereForMutations ?? false;
        }
    }

    partial void OnSelectedDriverChanged(ConnectionDriverOption? value)
    {
        DriverIndex = value is null ? -1 : FindDriverIndex(value);
        if (value is not null && (string.IsNullOrWhiteSpace(Port) || Port == _previousDriverDefaultPort))
        {
            Port = value.DefaultPort;
        }

        _previousDriverDefaultPort = value?.DefaultPort ?? string.Empty;
        CreateSampleDatabase = value?.Id != "SQLite" ? false : CreateSampleDatabase;
        OnPropertyChanged(nameof(IsSqlite));
        OnPropertyChanged(nameof(IsAccess));
        OnPropertyChanged(nameof(IsExcel));
        OnPropertyChanged(nameof(IsDb2));
        OnPropertyChanged(nameof(IsOracle));
        OnPropertyChanged(nameof(IsSshVisible));
        OnPropertyChanged(nameof(SupportsSslMode));
        OnPropertyChanged(nameof(IsPortVisible));
        OnPropertyChanged(nameof(IsAuthenticationVisible));
        OnPropertyChanged(nameof(IsCredentialsVisible));
        OnPropertyChanged(nameof(IsDatabaseVisible));
        OnPropertyChanged(nameof(IsFileDatabase));
        OnPropertyChanged(nameof(CanCreateFile));
        OnPropertyChanged(nameof(CanUseMemory));
        OnPropertyChanged(nameof(IsSqliteSampleVisible));
        OnPropertyChanged(nameof(ServerLabel));
        OnPropertyChanged(nameof(DatabaseLabel));
        OnPropertyChanged(nameof(ServerWatermark));
        OnPropertyChanged(nameof(DatabaseWatermark));
        OnPropertyChanged(nameof(DatabaseFileHint));
        ValidateForm();
        NotifyCommandState();
    }

    partial void OnDriverSearchTextChanged(string value)
    {
        string search = value.Trim();
        VisibleDrivers.Clear();
        foreach (ConnectionDriverOption driver in _driversList.Where(driver =>
                     search.Length == 0
                     || driver.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                     || driver.Description.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            VisibleDrivers.Add(driver);
        }
    }

    partial void OnShowExistingsChanged(bool value)
    {
        if (value)
        {
            CreateSampleDatabase = false;
        }
        else
        {
            SelectedConnection = null;
            ConName = string.Empty;
            Server = string.Empty;
            Port = SelectedDriver?.DefaultPort ?? string.Empty;
            Database = string.Empty;
            UserName = string.Empty;
            Pass = string.Empty;
            AccessReadOnly = true;
            Db2CurrentSchema = string.Empty;
            Db2UseSsl = false;
            Db2StatementTimeoutSeconds = string.Empty;
            OracleConnectString = string.Empty;
            OracleTnsAdminDirectory = string.Empty;
            OracleWalletDirectory = string.Empty;
            OracleRole = "Normal";
            OracleUseSid = false;
            OracleCurrentSchema = string.Empty;
            OracleNlsDateFormat = string.Empty;
            OracleNlsTimestampFormat = string.Empty;
            OracleNlsLanguage = string.Empty;
            OracleNlsTerritory = string.Empty;
            SshEnabled = false;
            SshHost = string.Empty;
            SshPort = "22";
            SshUserName = string.Empty;
            SshIdentityFile = string.Empty;
            SslMode = string.Empty;
            SelectedSafetyMode = nameof(ConnectionSafetyMode.Normal);
            SelectedEnvironmentTag = nameof(ConnectionEnvironmentTag.Unspecified);
            UseAutomaticWhereRule = true;
            RequireWhereForMutations = false;
            HasConnectionTestResult = false;
            ConnectionTestStatus = string.Empty;
            ConnectionTestDetails = string.Empty;
        }

        OnPropertyChanged(nameof(IsSqliteSampleVisible));
        ValidateForm();
    }

    partial void OnSelectedSqliteSamplePackChanged(SqliteSamplePack? value)
    {
        UpdateSqliteSampleObjects();
        OnPropertyChanged(nameof(SelectedSqliteSampleDescription));
    }

    partial void OnIsTestingConnectionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanTest));
        OnPropertyChanged(nameof(IsConnectionTestVisible));
    }

    partial void OnHasConnectionTestResultChanged(bool value)
        => OnPropertyChanged(nameof(IsConnectionTestVisible));

    partial void OnConNameChanged(string value) => ValidateForm();
    partial void OnServerChanged(string value) => ValidateForm();
    partial void OnPortChanged(string value) => ValidateForm();
    partial void OnDatabaseChanged(string value)
    {
        OnPropertyChanged(nameof(DatabaseFileHint));
        ValidateForm();
    }
    partial void OnUserNameChanged(string value) => ValidateForm();

    [ObservableProperty]
    public partial bool AccessReadOnly { get; set; } = true;

    [ObservableProperty]
    public partial string Db2CurrentSchema { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Db2UseSsl { get; set; }

    [ObservableProperty]
    public partial string Db2StatementTimeoutSeconds { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleConnectString { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleTnsAdminDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleWalletDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleRole { get; set; } = "Normal";

    [ObservableProperty]
    public partial bool OracleUseSid { get; set; }

    [ObservableProperty]
    public partial string OracleCurrentSchema { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleNlsDateFormat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleNlsTimestampFormat { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleNlsLanguage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OracleNlsTerritory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SshEnabled { get; set; }

    [ObservableProperty]
    public partial string SshHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SshPort { get; set; } = "22";

    [ObservableProperty]
    public partial string SshUserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SshIdentityFile { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SslMode { get; set; } = string.Empty;

    public static IReadOnlyList<string> SslModeOptions { get; } =
        ["", "Disable", "Prefer", "Require", "VerifyCA", "VerifyFull"];

    [ObservableProperty]
    public partial string SelectedSafetyMode { get; set; } = nameof(ConnectionSafetyMode.Normal);

    [ObservableProperty]
    public partial string SelectedEnvironmentTag { get; set; } = nameof(ConnectionEnvironmentTag.Unspecified);

    [ObservableProperty]
    public partial bool RequireWhereForMutations { get; set; }

    /// <summary>
    /// When true (default) the WHERE rule follows the mode: required on
    /// production connections, optional elsewhere. Unchecking it stores an
    /// explicit true/false in <see cref="RequireWhereForMutations"/> so a
    /// production connection can opt out.
    /// </summary>
    [ObservableProperty]
    public partial bool UseAutomaticWhereRule { get; set; } = true;

    public static IReadOnlyList<string> SafetyModeOptions { get; } =
        [nameof(ConnectionSafetyMode.Normal), nameof(ConnectionSafetyMode.ReadOnly), nameof(ConnectionSafetyMode.Production)];

    public static IReadOnlyList<string> EnvironmentTagOptions { get; } =
        [nameof(ConnectionEnvironmentTag.Unspecified), nameof(ConnectionEnvironmentTag.Dev), nameof(ConnectionEnvironmentTag.Test), nameof(ConnectionEnvironmentTag.Prod)];

    public bool IsSshVisible => SelectedDriver is { UsesFilePath: false };

    /// <summary>Generic SSL mode is plumbed currently for PostgreSQL and MySQL drivers.</summary>
    public bool SupportsSslMode => SelectedDriver?.Id is "Postgres" or "MySQL";

    partial void OnSshEnabledChanged(bool value) => ValidateForm();

    partial void OnSshHostChanged(string value) => ValidateForm();

    private void ValidateForm(bool checkDuplicate = false)
    {
        NameError = string.IsNullOrWhiteSpace(ConName) ? "Enter a connection name." : string.Empty;
        if (checkDuplicate && !string.IsNullOrWhiteSpace(ConName)
            && _generalApplicationData.LoginDataDic.ContainsKey(ConName.Trim().ToUpperInvariant()))
        {
            NameError = "A connection with this name already exists.";
        }

        DriverError = SelectedDriver is null ? "Select a database type." : string.Empty;
        ServerError = SelectedDriver?.UsesFilePath == false && string.IsNullOrWhiteSpace(Server)
            ? "Enter a host name or IP address."
            : string.Empty;
        bool invalidPort = IsPortVisible
            && (!int.TryParse(Port, out int port) || port is < 1 or > 65535);
        PortError = invalidPort
            ? "Enter a port between 1 and 65535."
            : string.Empty;
        DatabaseError = string.IsNullOrWhiteSpace(Database) ? "Enter a database name or file path." : string.Empty;
        UserNameError = IsAuthenticationVisible && string.IsNullOrWhiteSpace(UserName)
            ? "Enter a username."
            : string.Empty;

        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(HasNameError));
        OnPropertyChanged(nameof(DriverError));
        OnPropertyChanged(nameof(ServerError));
        OnPropertyChanged(nameof(HasServerError));
        OnPropertyChanged(nameof(PortError));
        OnPropertyChanged(nameof(HasPortError));
        OnPropertyChanged(nameof(DatabaseError));
        OnPropertyChanged(nameof(HasDatabaseError));
        OnPropertyChanged(nameof(UserNameError));
        OnPropertyChanged(nameof(HasUserNameError));
        OnPropertyChanged(nameof(IsFormComplete));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanTest));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        if (TestConnectionCommand is AsyncRelayCommand testCommand)
        {
            testCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task OpenDatabaseFileAsync()
    {
        IStorageProvider? storageProvider = _avaloniaSpecificHelpers.GetStorageProvider();
        if (storageProvider is null)
        {
            return;
        }

        string[] patterns = SelectedDriver?.Id switch
        {
            "SQLite" => ["*.db", "*.sqlite", "*.sqlite3"],
            "DuckDB" => ["*.duckdb", "*.db"],
            "Excel" => ["*.xlsx", "*.xlsb"],
            "Access" => ["*.mdb", "*.accdb"],
            _ => []
        };
        IReadOnlyList<IStorageFile> files = await storageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType($"{SelectedDriver?.DisplayName ?? "Database"} files") { Patterns = patterns },
                    FilePickerFileTypes.All
                ]
            });

        if (files.Count == 0)
        {
            return;
        }

        Server = string.Empty;
        Database = files[0].Path.LocalPath;
        HasConnectionTestResult = false;
        OnPropertyChanged(nameof(DatabaseFileHint));
    }

    private async Task CreateDatabaseFileAsync()
    {
        if (!CanCreateFile)
        {
            return;
        }

        IStorageProvider? storageProvider = _avaloniaSpecificHelpers.GetStorageProvider();
        if (storageProvider is null)
        {
            return;
        }

        string extension = IsSqlite ? "db" : "duckdb";
        IStorageFile? file = await storageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                FileTypeChoices = [new FilePickerFileType($"{SelectedDriver?.DisplayName ?? "Database"} files") { Patterns = [$"*.{extension}"] }],
                DefaultExtension = extension,
                SuggestedFileName = $"database.{extension}",
                ShowOverwritePrompt = true
            });
        if (file is null)
        {
            return;
        }

        Server = string.Empty;
        Database = file.Path.LocalPath;
        HasConnectionTestResult = false;
        OnPropertyChanged(nameof(DatabaseFileHint));
    }

    private void UseMemoryDatabase()
    {
        if (!CanUseMemory)
        {
            return;
        }

        Server = string.Empty;
        Database = ":memory:";
        HasConnectionTestResult = false;
        OnPropertyChanged(nameof(DatabaseFileHint));
    }

    private static int FindDriverIndex(ConnectionDriverOption driver)
    {
        for (int index = 0; index < _driversList.Count; index++)
        {
            if (_driversList[index] == driver)
            {
                return index;
            }
        }

        return -1;
    }

    private void UpdateSqliteSampleObjects()
    {
        SqliteSampleObjects.Clear();
        if (SelectedSqliteSamplePack is null)
        {
            return;
        }

        foreach (SqliteSampleObjectDefinition definition in SelectedSqliteSamplePack.Objects)
        {
            SqliteSampleObjects.Add(new SqliteSampleObjectOption(definition) { IsSelected = true });
        }
    }

    private void ApplySelectedDriverOptions(string connectionName)
    {
        _generalApplicationData.SetAccessOptions(
            connectionName,
            IsAccess ? new AccessConnectionOptions { ReadOnly = AccessReadOnly } : null);
        _generalApplicationData.SetDb2Options(connectionName, BuildDb2Options());
        _generalApplicationData.SetOracleOptions(connectionName, BuildOracleOptions());
        _generalApplicationData.SetSshOptions(connectionName, BuildSshOptions());
        _generalApplicationData.SetSslMode(connectionName, BuildSslMode());
        _generalApplicationData.SetSafetyOptions(
            connectionName,
            BuildSafetyMode(),
            BuildEnvironmentTag(),
            UseAutomaticWhereRule ? null : RequireWhereForMutations);
    }

    private SshTunnelOptions? BuildSshOptions()
    {
        if (!IsSshVisible || !SshEnabled || string.IsNullOrWhiteSpace(SshHost))
        {
            return null;
        }

        int sshPort = int.TryParse(SshPort, out int parsed) && parsed is > 0 and <= 65535
            ? parsed
            : 22;

        return new SshTunnelOptions
        {
            Enabled = true,
            Host = SshHost.Trim(),
            Port = sshPort,
            UserName = string.IsNullOrWhiteSpace(SshUserName) ? null : SshUserName.Trim(),
            IdentityFile = string.IsNullOrWhiteSpace(SshIdentityFile) ? null : SshIdentityFile.Trim(),
        };
    }

    private string? BuildSslMode() =>
        SupportsSslMode && !string.IsNullOrWhiteSpace(SslMode) ? SslMode.Trim() : null;

    private ConnectionSafetyMode BuildSafetyMode()
        => Enum.TryParse<ConnectionSafetyMode>(SelectedSafetyMode, ignoreCase: true, out ConnectionSafetyMode mode)
            ? mode
            : ConnectionSafetyMode.Normal;

    private ConnectionEnvironmentTag BuildEnvironmentTag()
        => Enum.TryParse<ConnectionEnvironmentTag>(SelectedEnvironmentTag, ignoreCase: true, out ConnectionEnvironmentTag tag)
            ? tag
            : ConnectionEnvironmentTag.Unspecified;

    private Db2ConnectionOptions? BuildDb2Options()
    {
        if (!IsDb2)
        {
            return null;
        }

        int? statementTimeout = int.TryParse(
            Db2StatementTimeoutSeconds,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out int parsedTimeout) && parsedTimeout > 0
                ? parsedTimeout
                : null;

        return new Db2ConnectionOptions
        {
            CurrentSchema = string.IsNullOrWhiteSpace(Db2CurrentSchema) ? null : Db2CurrentSchema.Trim(),
            UseSsl = Db2UseSsl,
            StatementTimeoutSeconds = statementTimeout,
        };
    }

    private OracleConnectionOptions? BuildOracleOptions()
    {
        if (!IsOracle)
        {
            return null;
        }

        static string? Clean(string value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        string? role = Clean(OracleRole);
        if (string.Equals(role, "Normal", StringComparison.OrdinalIgnoreCase))
        {
            role = null;
        }

        var options = new OracleConnectionOptions
        {
            ConnectStringOverride = Clean(OracleConnectString),
            TnsAdminDirectory = Clean(OracleTnsAdminDirectory),
            WalletDirectory = Clean(OracleWalletDirectory),
            Role = role,
            UseSid = OracleUseSid,
            CurrentSchema = Clean(OracleCurrentSchema),
            NlsDateFormat = Clean(OracleNlsDateFormat),
            NlsTimestampFormat = Clean(OracleNlsTimestampFormat),
            NlsLanguage = Clean(OracleNlsLanguage),
            NlsTerritory = Clean(OracleNlsTerritory),
        };

        bool anySet = options.ConnectStringOverride is not null
            || options.TnsAdminDirectory is not null
            || options.WalletDirectory is not null
            || options.Role is not null
            || options.UseSid
            || options.CurrentSchema is not null
            || options.NlsDateFormat is not null
            || options.NlsTimestampFormat is not null
            || options.NlsLanguage is not null
            || options.NlsTerritory is not null;
        return anySet ? options : null;
    }
}
