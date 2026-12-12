using JustyBase.Common;
using JustyBase.Common.Contracts;
using JustyBase.Common.Helpers;
using JustyBase.Common.Models;
using JustyBase.PluginCommon.Contracts;
using JustyBase.PluginCommon.Enums;
using JustyBase.PluginCommon.Models;
using JustyBase.PluginDatabaseBase;
using JustyBase.PluginDatabaseBase.Database;
using JustyBase.Services;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace JustyBase;

public sealed partial class GeneralApplicationData : IGeneralApplicationData
{
    private readonly ISimpleLogger _simpleLogger;
    private readonly IMessageForUserTools _messageForUserTools;
    private readonly IOtherHelpers _otherHelpers;
    private readonly IEncryptionHelper _encryptionHelper;
    private readonly ICredentialSecretStore _secretStore;
    public ISimpleLogger GlobalLoggerObject => _simpleLogger;


    private Dictionary<string, LoginDataModel>? _loginTmp;
    private readonly Lock _credentialsLock = new();
    private bool _credentialsLoadFailed;
    private readonly CredentialsFileStore _credentialsStore;

    public IReadOnlyDictionary<string, LoginDataModel> LoginDataDic
    {
        get
        {
            lock (_credentialsLock)
            {
                if (_loginTmp is null)
                {
                    GenerateLoginDicLocked();
                }

                // Snapshot, not the live dictionary: readers enumerate without
                // holding the lock and can never corrupt in-memory state, even
                // from background threads. Mutations go through
                // AddToOrEditLoginData / DeleteFromLoginData / SetAccessOptions.
                return CredentialsFileStore.SnapshotOf(_loginTmp);
            }
        }
    }

    /// <summary>
    /// Loads credentials. Must be called with <see cref="_credentialsLock"/> held.
    /// Never throws: on failure <see cref="_credentialsLoadFailed"/> is set and the
    /// corrupt file is preserved, so a later <see cref="SaveCredentials"/> cannot
    /// silently destroy user data.
    /// </summary>
    [MemberNotNull(nameof(_loginTmp))]
    private void GenerateLoginDicLocked()
    {
        var result = new Dictionary<string, LoginDataModel>(StringComparer.OrdinalIgnoreCase);
        CredentialsLoadResult load = _credentialsStore.Load(result);

        if (load == CredentialsLoadResult.NoFile)
        {
            // First run — no file at all: seed the sample connection.
            AddSampleConnectionTo(result);
        }
        else if (load == CredentialsLoadResult.Failed)
        {
            _credentialsLoadFailed = true;
            // Leave result empty and do NOT seed the sample: seeding here
            // would let the next SaveConfig permanently overwrite the
            // (possibly recoverable) on-disk file with a fake connection.
            // Loaded (even empty — a valid "user deleted everything" state) and
            // RestoredFromBackup need no further action.
        }
        else
        {
            HydrateSecretsFromStore(result);
        }

        _loginTmp = result;
    }

    /// <summary>
    /// Phase B hydration (see <see cref="CredentialsSecretMigrator"/>).
    /// Must be called with <see cref="_credentialsLock"/> held.
    /// </summary>
    private void HydrateSecretsFromStore(Dictionary<string, LoginDataModel> connections)
    {
        KeychainFallbackCount = 0;
        KeychainFallbackCount = CredentialsSecretMigrator.Hydrate(connections, _secretStore, _simpleLogger);
    }

    private static void AddSampleConnectionTo(Dictionary<string, LoginDataModel> target)
    {
        target["SAMPLE_CONNECTION"] = new LoginDataModel()
        {
            Database = "name_of_database",
            DefaultIndex = 0,
            Driver = "NetezzaSQL",
            ConnectionName = "SAMPLE_CONNECTION",
            Password = "password",
            UserName = "login",
            Server = "123.456.7.89",
            Port = "5480"
        };
    }

    private Dictionary<string, LoginDataModel> GenerateLoginDic()
    {
        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            return _loginTmp;
        }
    }

    private void AddSampleConnection()
    {
        if (_loginTmp is null)
        {
            _loginTmp = new Dictionary<string, LoginDataModel>(StringComparer.OrdinalIgnoreCase);
        }

        AddSampleConnectionTo(_loginTmp);
    }

    public bool AddToOrEditLoginData(string name, string database, string driver, string password, string userName, string server, string? port = null)
    {
        name = name.ToUpperInvariant();
        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            Dictionary<string, LoginDataModel> dic = _loginTmp;
            LoginDataModel element;
            if (dic.TryGetValue(name, out LoginDataModel? outVal1))
            {
                element = outVal1;
                element.ConnectionName = name;
                element.Driver = driver;
            }
            else
            {
                element = new LoginDataModel()
                {
                    ConnectionName = name,
                    Driver = driver,
                };
                dic[name] = element;
            }

            element.Database = database;
            element.DefaultIndex = 0;
            element.Password = password;
            element.UserName = userName;
            element.Server = server;
            element.Port = port;
            // Snowflake-only fields were removed with Snowflake support; keep them
            // null on edits so stale values from old credential files do not survive.
            element.Role = null;
            element.Warehouse = null;
            element.Schema = null;
            // A successful explicit edit means the in-memory state is intentional,
            // so a previous load failure must not block future saves.
            _credentialsLoadFailed = false;
            return true;
        }
    }

    public bool DeleteFromLoginData(string name)
    {
        name = name.ToUpperInvariant();
        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            bool removed = _loginTmp.Remove(name);
            if (removed)
            {
                // An explicit delete is intentional user state — same reasoning as edit.
                _credentialsLoadFailed = false;
                // Best-effort: a missing secret is not an error.
                _secretStore.TryRemoveSecret(name);
            }

            return removed;
        }
    }

    public void SetAccessOptions(string name, AccessConnectionOptions? options)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.AccessOptions = options;
            }
        }
    }

    public void SetDb2Options(string name, Db2ConnectionOptions? options)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.Db2Options = options;
            }
        }
    }

    public void SetOracleOptions(string name, OracleConnectionOptions? options)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.OracleOptions = options;
            }
        }
    }

    public void SetSshOptions(string name, SshTunnelOptions? options)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.SshOptions = options;
            }
        }
    }

    public void SetSslMode(string name, string? sslMode)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.SslMode = sslMode;
            }
        }
    }

    public void SetSafetyOptions(
        string name,
        JustyBase.PluginCommon.Enums.ConnectionSafetyMode safetyMode,
        JustyBase.PluginCommon.Enums.ConnectionEnvironmentTag environmentTag,
        bool? requireWhereForMutations)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            if (_loginTmp.TryGetValue(name.ToUpperInvariant(), out LoginDataModel? loginData))
            {
                loginData.SafetyMode = safetyMode;
                loginData.EnvironmentTag = environmentTag;
                loginData.RequireWhereForMutations = requireWhereForMutations;
            }
        }
    }

    public AppOptions Config { get; set; }
    public string SelectedTabIdFromStart { get; set; } = string.Empty;

    private Dictionary<string, string>? _fastReplace;
    public Dictionary<string, string> FastReplaceDictionary => _fastReplace ??= Config.AllSnippets.Where(x => x.Value.snippetType == SnippetModel.FAST_STRING).Select(x => new KeyValuePair<string, string>(x.Key, x.Value.Text ?? string.Empty)).ToDictionary();

    private List<string>? _typoList;
    public List<string> TypoPatternList => _typoList ??= Config.AllSnippets.Where(x => x.Value.snippetType == SnippetModel.TYPO_STRING).Select(x => x.Key).ToList();


    public bool CollapseFoldingOnStartup => Config.CollapseFoldingOnStartup;
    public Dictionary<string, (string snippetType, string? Description, string? Text, string? Keyword)> GetAllSnippets => Config.AllSnippets;

    public Dictionary<string, string> VariablesDictionary { get; set; } = [];

    /// <summary>
    /// Update/plugin feed URL support has been removed.
    /// This property now always resolves to an empty string.
    /// </summary>
    public string DownloadPluginsBasePath => string.Empty;
    public void ClearTempSippetsObjects()
    {
        _typoList = null;
        _fastReplace = null;
    }

    public string GetCurrentCopyVersion()
    {
        //Assembly assembly = Assembly.GetExecutingAssembly();
        //return FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion;
        if (Environment.ProcessPath is not string filename)
        {
            return string.Empty;
        }

        return FileVersionInfo.GetVersionInfo(filename).ProductVersion ?? string.Empty;
    }

    /// <summary>
    /// Connections whose password could not be hydrated from the OS secret
    /// store during the last load (store wiped externally or unavailable).
    /// Used for a one-time UI notice; reset on every load.
    /// </summary>
    internal int KeychainFallbackCount { get; private set; }

    public GeneralApplicationData(IMessageForUserTools messageForUserTools, IOtherHelpers otherHelpers, ISimpleLogger simpleLogger, IEncryptionHelper encryptionHelper, ICredentialSecretStore? secretStore = null)
    {
        _messageForUserTools = messageForUserTools;
        _otherHelpers = otherHelpers;
        _simpleLogger = simpleLogger;
        _encryptionHelper = encryptionHelper;
        _secretStore = secretStore ?? new Services.Credentials.UnavailableSecretStore();
        _credentialsStore = new CredentialsFileStore(
            IGeneralApplicationData.CredentialsPathEvo,
            encryptionHelper,
            simpleLogger);

        if (!Directory.Exists(IGeneralApplicationData.ConfigDirectoryEvo))
        {
            Directory.CreateDirectory(IGeneralApplicationData.ConfigDirectoryEvo);
        }
        if (!Directory.Exists(IGeneralApplicationData.DataDirectory))
        {
            Directory.CreateDirectory(IGeneralApplicationData.DataDirectory);
        }
        if (!Directory.Exists(IGeneralApplicationData.BackupPath))
        {
            Directory.CreateDirectory(IGeneralApplicationData.BackupPath);
        }
        if (!Directory.Exists(IGeneralApplicationData.MessagesPath))
        {
            Directory.CreateDirectory(IGeneralApplicationData.MessagesPath);
            foreach (string item in Directory.GetFiles(IGeneralApplicationData.ConfigDirectoryEvo))
            {
                try
                {
                    var fileName = Path.GetFileName(item);
                    if (fileName.StartsWith("message_", StringComparison.Ordinal))
                    {
                        File.Move(item, Path.Combine(IGeneralApplicationData.MessagesPath, fileName));
                    }
                }
                catch (Exception ex)
                {
                    _simpleLogger.TrackError(ex, isCrash: false);
                }
            }
        }
        if (!Directory.Exists(IGeneralApplicationData.LogsPath))
        {
            Directory.CreateDirectory(IGeneralApplicationData.LogsPath);
        }

        var options = new JsonSerializerOptions
        {
            AllowTrailingCommas = true,
            IncludeFields = true,
        };
        MyJsonContextAppOptions context = new MyJsonContextAppOptions(options);
        if (File.Exists(IGeneralApplicationData.ConfigEvoFile))
        {
            try
            {
                // The source-generated deserializer drops unknown legacy keys, so the raw text is
                // captured first and LegacyConfigMigration maps EmbeddedFim*/ollama/lmstudio values.
                var rawConfig = _encryptionHelper.GetEncodedContentOfTextFile(IGeneralApplicationData.ConfigEvoFile);
                Config = JsonSerializer.Deserialize(rawConfig, context.AppOptions) ?? new AppOptions();
                if (Config is not null)
                {
                    LegacyConfigMigration.Migrate(Config, rawConfig);
                }
            }
            catch (Exception ex)
            {
                _simpleLogger.TrackError(ex, isCrash: false);
            }
        }
        Config ??= new AppOptions();
        Config.AddDefaultValues();


        if (File.Exists(IGeneralApplicationData.StartupPath))
        {
            try
            {
                OfflineDocumentContainer offlineDocumentContainer = JsonSerializer.Deserialize(_encryptionHelper.GetEncodedContentOfTextFile(IGeneralApplicationData.StartupPath), MyJsonContextOfflineDocumentContainer.Default.OfflineDocumentContainer) ?? new OfflineDocumentContainer();
                SelectedTabIdFromStart = offlineDocumentContainer.SelectedTabId ?? string.Empty;
                _dictionaryOfDocuments = offlineDocumentContainer.SqlOfflineDocumentDictionary;
            }
            catch (Exception ex)
            {
                _messageForUserTools.ShowSimpleMessageBoxInstance(ex);
            }
        }

        if (_dictionaryOfDocuments.Count == 0)
        {
            var id = IGeneralApplicationData.NewDocumentId;
            _dictionaryOfDocuments[id] = new OfflineTabData()
            {
                MyId = id,
                Title = "Document1",
                SqlFilePath = null,
                SqlText = null
            };
        }

        //register implementations
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.NetezzaSQL, options => new NetezzaDotnetPlugin.Netezza(options with { Port = string.IsNullOrWhiteSpace(options.Port) ? "5480" : options.Port }));
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.Sqlite, options => new JustyBase.SqliteDriver.Sqlite(options));
#if EXCEL_SQL
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.Excel, options => new ExcelPlugin.Excel(options));
#endif
#if ACCESS
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.Access, options => new AccessPlugin.Access(options));
#endif

#if ORACLE
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.Oracle, options => new OraclePlugin.Oracle(options with { Port = string.IsNullOrWhiteSpace(options.Port) ? "1521" : options.Port }));
#endif
#if POSTGRES
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.PostgreSql, options => new PostgresPlugin.Postgres(options));
#endif
#if MYSQL
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.MySql, options => new MySqlPlugin.MySql(options with { Port = string.IsNullOrWhiteSpace(options.Port) ? "3306" : options.Port }));
#endif
#if MSSQL
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.MsSqlTrusted, options => new MssqlPlugin.MsSql(options with { Port = string.IsNullOrWhiteSpace(options.Port) ? "1433" : options.Port }));
#endif
#if DB2
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.DB2, options => new DB2Plugin.DB2DatabaseService(options with { Port = string.IsNullOrWhiteSpace(options.Port) ? "50000" : options.Port }));
#endif
#if DUCKDB
        DatabaseServiceHelpers.AddDatabaseImplementation(DatabaseTypeEnum.DuckDB, options => new DuckDBPlugin.DuckDB(options));
#endif
    }

    public string AddNewDocument(string title, string? initText = null)
    {
        string id = IGeneralApplicationData.NewDocumentId;
        _dictionaryOfDocuments[id] = new OfflineTabData()
        {
            MyId = id,
            Title = title,
            SqlText = initText,
            SqlFilePath = null
        };
        return id;
    }
    public bool TryGetOpenedDocumentVmByFilePath(string path, out IHotDocumentVm? openedVm)
    {
        foreach (var (_, val) in _dictionaryOfDocuments)
        {
            if (val.HotDocumentViewModel?.FilePath == path)
            {
                openedVm = val.HotDocumentViewModel;
                return true;
            }
        }
        openedVm = null;
        return false;
    }

    public void SaveAppConfig()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            IncludeFields = true
        };
        MyJsonContextAppOptions context = new(options);
        string json = JsonSerializer.Serialize(Config, context.AppOptions);
        _encryptionHelper.SaveTextFileEncoded(IGeneralApplicationData.ConfigEvoFile, json);
    }

    public void SaveConfig()
    {
        SaveAppConfig();
        SaveCredentials();
    }

    public void SaveCredentials()
    {
        List<LoginDataModel> snapshot;
        bool loadFailed;
        lock (_credentialsLock)
        {
            if (_loginTmp is null)
            {
                GenerateLoginDicLocked();
            }

            snapshot = [.. _loginTmp.Values];
            loadFailed = _credentialsLoadFailed;
        }

        // Phase B: push passwords into the OS secret store first, then persist
        // stripped copies. Live in-memory entries keep their passwords for the
        // session; the file ends up metadata-only once migration succeeds.
        snapshot = StripSecretsForSave(snapshot);

        // Atomic durable write inside the store (temp file + replace; never
        // delete-then-write). A refused save (failed load + no explicit user
        // state) returns false and leaves the file untouched.
        if (_credentialsStore.TrySave(snapshot, loadFailed))
        {
            lock (_credentialsLock)
            {
                _credentialsLoadFailed = false;
            }
        }
    }

    /// <summary>
    /// Builds save copies with passwords moved to the OS secret store
    /// (see <see cref="CredentialsSecretMigrator"/>). One-time
    /// <c>.pre-keychain</c> backup of the current file is taken before the
    /// first stripped write, so a botched migration is recoverable without
    /// depending on backup rotation.
    /// </summary>
    private List<LoginDataModel> StripSecretsForSave(List<LoginDataModel> live)
    {
        List<LoginDataModel> save = CredentialsSecretMigrator.StripForSave(live, _secretStore, _simpleLogger, out bool strippedAny);
        if (strippedAny)
        {
            _credentialsStore.PreservePreKeychainCopy();
        }

        return save;
    }

    public string GetDataDir() => IGeneralApplicationData.DataDirectory;

    private readonly Dictionary<string, OfflineTabData> _dictionaryOfDocuments = [];
    public bool RemoveDocumentById(string id)
    {
        return _dictionaryOfDocuments.Remove(id);
    }

    public OfflineTabData GetDocumentVmById(string id)
    {
        return _dictionaryOfDocuments[id];
    }

    public IEnumerable<KeyValuePair<string, OfflineTabData>> GetDocumentsKeyValueCollection()
    {
        foreach (KeyValuePair<string, OfflineTabData> item in _dictionaryOfDocuments)
        {
            yield return item;
        }
    }

    public bool TryGetDocumentById(string? id, out OfflineTabData savedTabData)
    {
        if (id is null)
        {
            savedTabData = null!;
            return false;
        }
        return _dictionaryOfDocuments.TryGetValue(id, out savedTabData!);
    }

    public int GetDocumentIndexById(string id)
    {
        int num = 0;
        foreach (var item in _dictionaryOfDocuments.Keys)
        {
            if (item == id)
            {
                return num;
            }

            num++;
        }
        return -1;
    }

    public void AddProblemDocument(string id, IHotDocumentVm documentViewModel)
    {
        _dictionaryOfDocuments[id] = new OfflineTabData()
        {
            MyId = id,
            Title = "problem",
            SqlText = "problem",
            SqlFilePath = null,
            HotDocumentViewModel = documentViewModel
        };
    }

    public OfflineDocumentContainer GetOfflineDocumentContainer(string selectedTabId)
    {
        OfflineDocumentContainer mn = new()
        {
            SelectedTabId = selectedTabId
        };
        List<string> documentToRemove = [];
        foreach (var (_, value) in _dictionaryOfDocuments)
        {
            if (!value.RefreshDocumentColdState()) // seomething wrong with this document
            {
                documentToRemove.Add(value.MyId);
            }
        }
        foreach (var item in documentToRemove)
        {
            _dictionaryOfDocuments.Remove(item);
        }

        mn.SqlOfflineDocumentDictionary = _dictionaryOfDocuments;
        return mn;
    }


    public string GetFormatterSql(string txt)
    {
        return NzSqlDocumentFormatter.Format(txt);
    }
}
