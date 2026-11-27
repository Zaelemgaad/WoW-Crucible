using System.Text.Json;
using WoWCrucible.Core;

namespace WoWCrucible.Desktop;

internal sealed record ModelBrowserDefaults(int[] GeosetIds, Dictionary<int, string> Textures);

internal sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized);

internal sealed class DesktopSettings
{
    public bool DevbugMode { get; set; }
    /// <summary>"System", "Dark" or "Light".</summary>
    public string Theme { get; set; } = "Dark";
    /// <summary>Scale of everything in the window; 1.1 by default so text and controls are comfortably readable.</summary>
    public double UiScale { get; set; } = UiTheme.DefaultScale;
    public WindowPlacement? Window { get; set; }
    public EditorLayoutSettings EditorLayout { get; set; } = new();
    public bool DbcRowEditorOpen { get; set; } = true;
    public string LastDbcDirectory { get; set; } = string.Empty;
    public Dictionary<string, Dictionary<int, double>> DbcColumnWidths { get; set; } = [];
    public string WorkspaceRootPath { get; set; } = string.Empty;
    public string WorkspaceName { get; set; } = string.Empty;
    public List<string> SavedWorkspaceRoots { get; set; } = [];
    public List<CrucibleWorkspaceLayout> SavedWorkspaces { get; set; } = [];
    public bool BackupsEnabled { get; set; }
    public bool BackupChoiceRemembered { get; set; }
    public int BackupRetentionPerSource { get; set; } = 3;
    public int BackupStorageLimitGiB { get; set; } = 10;
    public string BackupRootPath { get; set; } = string.Empty;
    public string WorkspaceStagingPath { get; set; } = string.Empty;
    public string WorkspaceProjectsPath { get; set; } = string.Empty;
    public string ToolsPath { get; set; } = string.Empty;
    public string NoggitExecutablePath { get; set; } = string.Empty;
    public string MapSourcePath { get; set; } = string.Empty;
    public string ActiveProjectPath { get; set; } = string.Empty;
    public uint? ActiveRealmId { get; set; }
    public string SelectedTargetProfileId { get; set; } = string.Empty;
    public string ServerRootPath { get; set; } = string.Empty;
    public string CoreDbcPath { get; set; } = string.Empty;
    public string ClientDataPath { get; set; } = string.Empty;
    public string ClientExecutablePath { get; set; } = string.Empty;
    public string ClientIndexPath { get; set; } = string.Empty;
    public string ProcessedAssetLibraryPath { get; set; } = string.Empty;
    public string ItemPreviewCharacterModelPath { get; set; } = string.Empty;
    public string ItemPreviewCharacterSkinPath { get; set; } = string.Empty;
    public string CoreSourcePath { get; set; } = string.Empty;
    public string BaseDbcPath { get; set; } = string.Empty;
    public string OverrideDbcPath { get; set; } = string.Empty;
    public string SchemaDefinitionPath { get; set; } = string.Empty;
    public string DbdDefinitionsPath { get; set; } = string.Empty;
    public string ModernFileDataIdListfilePath { get; set; } = string.Empty;
    public string ModelBrowserRootPath { get; set; } = string.Empty;
    public Dictionary<string, string> ModelBrowserReviews { get; set; } = [];
    public Dictionary<string, ModelBrowserDefaults> ModelBrowserPresets { get; set; } = [];
    public string CompatibilityLabRequestPath { get; set; } = string.Empty;
    public string ClientHardLinkRequestPath { get; set; } = string.Empty;
    public string ClientHardLinkPlanPath { get; set; } = string.Empty;
    public string DatabaseHost { get; set; } = "127.0.0.1";
    public uint DatabasePort { get; set; } = 3306;
    public string DatabaseUser { get; set; } = string.Empty;
    public string WorldDatabase { get; set; } = "acore_world";
    public string DatabaseSslMode { get; set; } = "Preferred";

    public static DesktopSettings Load()
    {
        try
        {
            var desktopSettingsReadPath = File.Exists(CruciblePaths.DesktopSettingsFile) ? CruciblePaths.DesktopSettingsFile : CruciblePaths.LegacyPortableDesktopSettingsFile;
            var desktopSettingsExist = File.Exists(desktopSettingsReadPath);
            var settings = desktopSettingsExist
                ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(desktopSettingsReadPath)) ?? new()
                : new();
            if (File.Exists(CruciblePaths.SettingsFileForRead))
            {
                using var legacy = JsonDocument.Parse(File.ReadAllText(CruciblePaths.SettingsFileForRead)); var root = legacy.RootElement;
                settings.ActiveProjectPath = Fill(settings.ActiveProjectPath, root, "ActiveProjectPath"); settings.ServerRootPath = Fill(settings.ServerRootPath, root, "ServerRootPath"); settings.CoreDbcPath = Fill(settings.CoreDbcPath, root, "CoreDbcPath"); settings.ClientDataPath = Fill(settings.ClientDataPath, root, "ClientDataPath");
                settings.ClientExecutablePath = Fill(settings.ClientExecutablePath, root, "ClientExecutablePath"); settings.ClientIndexPath = Fill(settings.ClientIndexPath, root, "ClientIndexPath"); settings.CoreSourcePath = Fill(settings.CoreSourcePath, root, "CoreSourcePath"); settings.SchemaDefinitionPath = Fill(settings.SchemaDefinitionPath, root, "SchemaDefinitionPath"); settings.DbdDefinitionsPath = Fill(settings.DbdDefinitionsPath, root, "DbdDefinitionsPath");
                settings.ProcessedAssetLibraryPath = Fill(settings.ProcessedAssetLibraryPath, root, "ProcessedAssetLibraryPath");
                settings.SelectedTargetProfileId = Fill(settings.SelectedTargetProfileId, root, "SelectedTargetProfileId");
                settings.BaseDbcPath = Fill(settings.BaseDbcPath, root, "BaseDbcPath"); settings.OverrideDbcPath = Fill(settings.OverrideDbcPath, root, "OverrideDbcPath");
                if (!desktopSettingsExist)
                {
                    settings.DatabaseHost = Text(root, "DatabaseHost", settings.DatabaseHost); settings.DatabaseUser = Text(root, "DatabaseUser"); settings.WorldDatabase = Text(root, "WorldDatabase", settings.WorldDatabase); settings.DatabaseSslMode = Text(root, "DatabaseSslMode", settings.DatabaseSslMode);
                    if (root.TryGetProperty("DatabasePort", out var port) && port.TryGetUInt32(out var value)) settings.DatabasePort = value;
                }
            }
            // Old skip decisions were not deletion requests.
            foreach (var key in settings.ModelBrowserReviews.Where(pair => pair.Value == "Skip").Select(pair => pair.Key).ToArray())
                settings.ModelBrowserReviews.Remove(key);
            return settings;
        }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(CruciblePaths.SettingsDirectory);
        var temporary = CruciblePaths.DesktopSettingsFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, CruciblePaths.DesktopSettingsFile, true);
    }

    private static string Text(JsonElement root, string name, string fallback = "") => root.TryGetProperty(name, out var value) ? value.GetString() ?? fallback : fallback;
    private static string Fill(string target, JsonElement root, string name) => string.IsNullOrWhiteSpace(target) ? Text(root, name) : target;
}
