using MySqlConnector;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop;

internal sealed class DesktopWorkspaceSession : IDisposable
{
    private ServerDatabaseConnectionSession? _serverDatabaseConnection;
    private ServerRealmCatalog? _realmCatalog;
    private string? _realmRoot;
    public DesktopSettings Settings { get; }
    public ServerLifecycleService Lifecycle { get; } = new();
    public CrucibleWorkspaceLayout? WorkspaceLayout { get; private set; }
    public ServerWorkspace? Server { get; private set; }
    public DatabaseConnectionProfile? DatabaseProfile { get; private set; }
    public DatabaseCapabilities? DatabaseCapabilities { get; private set; }
    public bool DatabaseTested => DatabaseCapabilities is not null;
    public string DatabaseTransportDescription { get; private set; } = "Direct database connection";
    public string? LastError { get; private set; }
    public event EventHandler? Changed;
    public event EventHandler? ClientLinked;

    public void NotifyClientLinked()
    {
        if (!string.IsNullOrWhiteSpace(Settings.ClientDataPath)) ClientLinked?.Invoke(this, EventArgs.Empty);
    }

    public DesktopWorkspaceSession(DesktopSettings settings)
    {
        Settings = settings;
        CrucibleBackupService.Configure(settings.BackupRootPath, settings.BackupChoiceRemembered && settings.BackupsEnabled, Math.Clamp(settings.BackupRetentionPerSource, 1, 100), (long)Math.Clamp(settings.BackupStorageLimitGiB, 1, 1024) * 1024 * 1024 * 1024);
    }

    public async Task ConfigureWorkspaceAsync(CrucibleWorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        CrucibleWorkspaceLayoutService.Save(layout);
        WorkspaceLayout = layout;
        Settings.WorkspaceRootPath = layout.RootPath;
        Settings.WorkspaceName = layout.Name;
        Settings.ServerRootPath = layout.ServerRootPath;
        Settings.CoreSourcePath = layout.CoreSourcePath;
        Settings.ClientDataPath = layout.ClientDataPath;
        Settings.ClientExecutablePath = layout.ClientExecutablePath;
        Settings.CoreDbcPath = layout.CoreDbcPath;
        Settings.SchemaDefinitionPath = layout.SchemaDefinitionPath;
        Settings.DbdDefinitionsPath = layout.DbdDefinitionsPath;
        Settings.ProcessedAssetLibraryPath = layout.ProcessedAssetLibraryPath;
        Settings.WorkspaceProjectsPath = layout.ProjectsPath;
        Settings.WorkspaceStagingPath = layout.StagingPath;
        Settings.ToolsPath = layout.ToolsPath;
        Settings.NoggitExecutablePath = layout.NoggitExecutablePath;
        Settings.MapSourcePath = layout.MapSourcePath;
        Settings.SavedWorkspaceRoots ??= [];
        Settings.SavedWorkspaces ??= [];
        Settings.SavedWorkspaceRoots = Settings.SavedWorkspaceRoots.Append(Path.GetFullPath(layout.RootPath)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        Settings.SavedWorkspaces.RemoveAll(profile => profile.RootPath.Equals(layout.RootPath, StringComparison.OrdinalIgnoreCase) && profile.Name.Equals(layout.Name, StringComparison.OrdinalIgnoreCase));
        Settings.SavedWorkspaces.Add(layout);
        Settings.SavedWorkspaces = Settings.SavedWorkspaces.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ThenBy(profile => profile.RootPath, StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(Settings.ActiveProjectPath) && !Path.GetFullPath(Settings.ActiveProjectPath).StartsWith(Path.GetFullPath(layout.RootPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) Settings.ActiveProjectPath = string.Empty;
        Settings.Save();
        NotifyClientLinked();

        if (!string.IsNullOrWhiteSpace(layout.ServerRootPath) && Directory.Exists(layout.ServerRootPath))
            await DetectServerAndConnectAsync(layout.ServerRootPath, cancellationToken);
        else
        {
            DisposeDatabaseTransport(); Server = null; DatabaseProfile = null; DatabaseCapabilities = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task<ServerRealmCatalog> GetRealmsAsync(CancellationToken cancellationToken = default)
    {
        if (_realmCatalog is null || _realmRoot != Settings.ServerRootPath)
        {
            var root = Settings.ServerRootPath;
            _realmCatalog = await ServerRealmCatalog.ReadAsync(root, cancellationToken);
            _realmRoot = root;
        }
        return _realmCatalog;
    }

    public async Task SelectRealmAsync(uint id, CancellationToken cancellationToken = default)
    {
        var catalog = await GetRealmsAsync(cancellationToken);
        if (!catalog.Realms.Any(r => r.Id == id)) throw new InvalidOperationException("That realm is not configured in this workspace.");
        Settings.ActiveRealmId = id;
        await DetectServerAndConnectAsync(Settings.ServerRootPath, cancellationToken);
    }

    public async Task DetectServerAndConnectAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        LastError = null;
        try
        {
            var catalog = await ServerRealmCatalog.ReadAsync(rootPath, cancellationToken);
            _realmCatalog = catalog; _realmRoot = rootPath;
            var selected = catalog.Realms.FirstOrDefault(r => r.Id == Settings.ActiveRealmId)
                ?? catalog.Realms.FirstOrDefault(r => r.Server.WorldDatabase.Database == Settings.WorldDatabase);
            var server = selected?.Server ?? await ServerWorkspaceDetector.DetectAsync(rootPath, cancellationToken);
            DisposeDatabaseTransport();
            Server = server; DatabaseProfile = server.WorldDatabase; DatabaseCapabilities = null;
            Settings.ServerRootPath = rootPath; Settings.ActiveRealmId = selected?.Id; Settings.CoreDbcPath = server.DbcPath;
            Settings.DatabaseHost = server.WorldDatabase.Host; Settings.DatabasePort = server.WorldDatabase.Port; Settings.DatabaseUser = server.WorldDatabase.User; Settings.WorldDatabase = server.WorldDatabase.Database; Settings.DatabaseSslMode = server.WorldDatabase.SslMode.ToString();
            Settings.Save();
            Changed?.Invoke(this, EventArgs.Empty);
            _serverDatabaseConnection = await ServerDatabaseConnectionSession.ConnectAsync(server, cancellationToken); var capabilities = _serverDatabaseConnection.Capabilities; DatabaseTransportDescription = _serverDatabaseConnection.TransportDescription;
            if (_serverDatabaseConnection.DirectFailure is { } directFailure) DesktopCrashLogger.Debug("SERVER", "wsl-database-bridge-ready", ("distribution", server.WslDistribution), ("transport", DatabaseTransportDescription), ("configured_host", server.WorldDatabase.Host), ("configured_port", server.WorldDatabase.Port), ("direct_error", directFailure));
            DatabaseCapabilities = capabilities;
            DesktopCrashLogger.Debug("SERVER", "workspace-connected", ("root", server.RootPath), ("core", server.CoreFamily), ("wsl", server.UsesWsl), ("database", capabilities.Database), ("tables", capabilities.Tables.Count));
        }
        catch (Exception exception)
        {
            LastError = exception.Message; DatabaseCapabilities = null;
            DesktopCrashLogger.Log($"Server workspace connection failed: {rootPath}", exception);
            throw;
        }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }

    public async Task TestManualDatabaseAsync(DatabaseConnectionProfile profile, CancellationToken cancellationToken = default)
    {
        LastError = null;
        try
        {
            if (_serverDatabaseConnection is not null && (Server is null || !SameDatabaseEndpoint(profile, Server.WorldDatabase))) DisposeDatabaseTransport();
            var capabilities = await new DatabaseCapabilityService().InspectAsync(profile, cancellationToken);
            DatabaseProfile = profile; DatabaseCapabilities = capabilities;
            Settings.DatabaseHost = profile.Host; Settings.DatabasePort = profile.Port; Settings.DatabaseUser = profile.User; Settings.WorldDatabase = profile.Database; Settings.DatabaseSslMode = profile.SslMode.ToString(); Settings.Save();
            DesktopCrashLogger.Debug("SQL", "manual-connection-tested", ("host", profile.Host), ("port", profile.Port), ("database", profile.Database), ("version", capabilities.ServerVersion), ("tables", capabilities.Tables.Count));
        }
        catch (Exception exception)
        {
            LastError = exception.Message; DatabaseCapabilities = null;
            DesktopCrashLogger.Log($"Manual SQL connection failed: {profile.Host}:{profile.Port}/{profile.Database}", exception);
            throw;
        }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }

    public async Task RefreshDatabaseAsync(CancellationToken cancellationToken = default)
    {
        if (DatabaseProfile is null) throw new InvalidOperationException("No database profile is connected.");
        LastError = null;
        try
        {
            DatabaseCapabilities = await new DatabaseCapabilityService().InspectAsync(DatabaseProfile, cancellationToken);
            DesktopCrashLogger.Debug("SQL", "database-capabilities-refreshed", ("database", DatabaseCapabilities.Database), ("tables", DatabaseCapabilities.Tables.Count));
        }
        catch (Exception exception)
        {
            LastError = exception.Message;
            DesktopCrashLogger.Log($"Database capability refresh failed: {DatabaseProfile.Database}", exception);
            throw;
        }
        finally { Changed?.Invoke(this, EventArgs.Empty); }
    }

    public DatabaseConnectionProfile SuggestedProfile(string password = "") => DatabaseProfile is { } active
        ? active with { Password = string.IsNullOrEmpty(password) ? active.Password : password }
        : new(Settings.DatabaseHost, Settings.DatabasePort, Settings.DatabaseUser, password, Settings.WorldDatabase,
            Enum.TryParse<MySqlSslMode>(Settings.DatabaseSslMode, true, out var ssl) ? ssl : MySqlSslMode.Preferred);

    public void Dispose() { DisposeDatabaseTransport(); Lifecycle.Dispose(); }

    private void DisposeDatabaseTransport()
    {
        _serverDatabaseConnection?.Dispose(); _serverDatabaseConnection = null;
        DatabaseTransportDescription = "Direct database connection";
    }

    private static bool SameDatabaseEndpoint(DatabaseConnectionProfile left, DatabaseConnectionProfile right)
        => left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) && left.Port == right.Port;

}
