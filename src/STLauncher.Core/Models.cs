namespace STLauncher.Core;

public sealed class ProfileMeta
{
    public string DisplayName { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Color { get; set; } = "#38bdf8";
}

public sealed class LauncherConfig
{
    public string StDir { get; set; } = string.Empty;
    public string StMode { get; set; } = "reference"; // "reference" | "copy"
    public string ProfilesDir { get; set; } = string.Empty;
    public int PortRangeStart { get; set; } = 12346;
    public int PortRangeEnd { get; set; } = 12450;
    public string LaunchMode { get; set; } = "background"; // "background" | "terminal"
    public List<string> DefaultExtensions { get; set; } = ["JS-Slash-Runner", "ST-Prompt-Template"];
    public bool MinimizeToTray { get; set; } = true;
    public string Theme { get; set; } = "graphite"; // "slate" (浅色) | "graphite" (暗色)
    public bool OnboardingCompleted { get; set; }
    public bool HideSingleProfileTip { get; set; }
    public Dictionary<string, ProfileMeta> ProfileMeta { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ConsoleLogLine
{
    public DateTime Timestamp { get; set; }
    public string Stream { get; set; } = "out"; // "out" | "err" | "sys"
    public string Text { get; set; } = string.Empty;
}

public sealed class StRuntimeInfo
{
    public string StDir { get; set; } = string.Empty;
    public string ConfiguredStDir { get; set; } = string.Empty;
    public string StMode { get; set; } = "reference";
    public bool Valid { get; set; }
    public string? Version { get; set; }
    public int MainPort { get; set; } = 8000;
    public string? MainDataRoot { get; set; }
    public string ProfilesDir { get; set; } = string.Empty;
    public string ConfiguredProfilesDir { get; set; } = string.Empty;
    public bool HasNodeModules { get; set; }
}

public sealed class ProfileCounts
{
    public int Characters { get; set; }
    public int Worlds { get; set; }
    public int Presets { get; set; }
    public int UserExtensions { get; set; }
    public int Personas { get; set; }
    public int ApiKeys { get; set; }
}

public sealed class PortConflict
{
    public string Type { get; set; } = string.Empty; // "profile-duplicate" | "port-in-use"
    public string Message { get; set; } = string.Empty;
    public int? Pid { get; set; }
}

public sealed class ProfileRuntime
{
    public bool Running { get; set; }
    public int? Pid { get; set; }
    public int? ActivePort { get; set; }
    public List<int> Ports { get; set; } = [];
    public string Source { get; set; } = string.Empty; // "launcher" | "external" | ""
    public string Url { get; set; } = string.Empty;
    public List<PortConflict> Conflicts { get; set; } = [];
}

public sealed class ProfileInfo
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Color { get; set; } = "#38bdf8";
    public bool IsMain { get; set; }
    public string ProfileDir { get; set; } = string.Empty;
    public string ConfigPath { get; set; } = string.Empty;
    public string DataRoot { get; set; } = string.Empty;
    public string UserDir { get; set; } = string.Empty;
    public int Port { get; set; }
    public bool Listen { get; set; }
    public bool ExtensionsEnabled { get; set; } = true;
    public bool DisableCsrfProtection { get; set; }
    public ProfileCounts Counts { get; set; } = new();
    public ProfileRuntime Runtime { get; set; } = new();
}

public sealed class UnmanagedStProcess
{
    public int Pid { get; set; }
    public string CommandLine { get; set; } = string.Empty;
    public List<int> Ports { get; set; } = [];
}

public sealed class ExtensionAsset
{
    public string Id { get; set; } = string.Empty;
    public string Scope { get; set; } = "global"; // "global" | "user"
    public string DisableKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string FullPath { get; set; } = string.Empty;
    public bool IsOverridden { get; set; }
    public bool ShadowsGlobal { get; set; }
    public string GlobalVersion { get; set; } = string.Empty;
    public bool IsJunction { get; set; }
    public string? LinkTarget { get; set; }
    public override string ToString() => $"{DisplayName} [{(Scope == "global" ? "全局" : "独立")}]";
}

public sealed class CharacterAsset
{
    public string FileName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public long Size { get; set; }
    public bool HasAssetsDir { get; set; }
    public bool IsImage { get; set; }
}

public sealed class WorldAsset
{
    public string FileName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public int EntryCount { get; set; }
}

public sealed class JsonAsset
{
    public string FileName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
}

public sealed class PersonaAsset
{
    public string FileName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string FullAvatarPath { get; set; } = string.Empty;
    public int DescLength { get; set; }
    public bool HasAvatarFile { get; set; }
    public bool IsDefault { get; set; }
}

public sealed class ApiProviderSummary
{
    public string Provider { get; set; } = string.Empty;
    public int Count { get; set; }
    public List<string> Labels { get; set; } = [];
}

public sealed class ConnectionProfileSummary
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Api { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ApiUrl { get; set; } = string.Empty;
}

public sealed class ApiSummary
{
    public bool HasSecretsFile { get; set; }
    public DateTime? SecretsMtimeUtc { get; set; }
    public int TotalKeys { get; set; }
    public List<ApiProviderSummary> Providers { get; set; } = [];
    public string MainApi { get; set; } = string.Empty;
    public string ChatCompletionSource { get; set; } = string.Empty;
    public string CustomUrl { get; set; } = string.Empty;
    public string CustomModel { get; set; } = string.Empty;
    public List<ConnectionProfileSummary> ConnectionProfiles { get; set; } = [];
}

public sealed class ProfileAssets
{
    public ProfileInfo Profile { get; set; } = new();
    public List<ExtensionAsset> Extensions { get; set; } = [];
    public List<CharacterAsset> Characters { get; set; } = [];
    public List<WorldAsset> Worlds { get; set; } = [];
    public List<JsonAsset> Presets { get; set; } = [];
    public List<JsonAsset> QuickReplies { get; set; } = [];
    public List<JsonAsset> Themes { get; set; } = [];
    public List<PersonaAsset> Personas { get; set; } = [];
    public ApiSummary Api { get; set; } = new();
    public int RegexCount { get; set; }
    public bool HasTavernHelperSettings { get; set; }
    public bool HasGeneralSettings { get; set; }
    public List<ExtensionConfigKeySummary> ExtensionConfigKeys { get; set; } = [];
}

public sealed class ExtensionConfigKeySummary
{
    public string Key { get; set; } = string.Empty;
    public int SizeBytes { get; set; }
    public string DisplayHint { get; set; } = string.Empty;
}

public sealed class CreateProfileRequest
{
    public string Name { get; set; } = string.Empty;
    public int? Port { get; set; }
    public string Note { get; set; } = string.Empty;
    public string Color { get; set; } = "#38bdf8";
    public string SourceId { get; set; } = "main";
    public string PresetSourceId { get; set; } = "main";
    public List<string>? Extensions { get; set; }
    public bool SyncApi { get; set; } = true;
    public string ApiMode { get; set; } = "merge"; // "merge" | "overwrite"
    public bool SyncConnectionManager { get; set; } = true;
    public List<string> Presets { get; set; } = [];
    public List<string> QuickReplies { get; set; } = [];
    public List<string> Themes { get; set; } = [];
    public List<string> Worlds { get; set; } = [];
    public List<string> Personas { get; set; } = [];
    public List<string> Characters { get; set; } = [];
    public bool SyncGeneralSettings { get; set; }
    public bool SyncRegex { get; set; }
    public bool SyncTavernHelperSettings { get; set; }
    public bool DisableCsrfProtection { get; set; }
}

public sealed class CreateProfileResult
{
    public ProfileInfo Profile { get; set; } = new();
    public int ApiKeysAdded { get; set; }
    public int PresetsCopied { get; set; }
    public int WorldsCopied { get; set; }
    public int PersonasCopied { get; set; }
    public int CharactersCopied { get; set; }
    public int EnabledExtensionsCount { get; set; }
}

public sealed class BroadcastRequest
{
    public string SourceId { get; set; } = "main";
    public List<string> TargetIds { get; set; } = [];
    public bool SyncApi { get; set; }
    public string ApiMode { get; set; } = "merge";
    public bool SyncConnectionManager { get; set; } = true;
    public List<string> Presets { get; set; } = [];
    public List<string> QuickReplies { get; set; } = [];
    public List<string> Themes { get; set; } = [];
    public List<string> Worlds { get; set; } = [];
    public List<string> Personas { get; set; } = [];
    public List<string> Characters { get; set; } = [];
    public List<string> EnableExtensions { get; set; } = [];
    public List<string> DisableExtensions { get; set; } = [];
    public List<string> SyncExtensionCodeIds { get; set; } = [];
    public bool UseJunctionForExtensions { get; set; }
    public List<string> SyncExtensionConfigKeys { get; set; } = [];
    public bool SyncGeneralSettings { get; set; }
    public bool SyncRegex { get; set; }
    public bool SyncTavernHelperSettings { get; set; }
    public bool DisableCsrfProtection { get; set; }
}

public sealed class QuickApiPushRequest
{
    public List<string> TargetIds { get; set; } = [];
    public string Provider { get; set; } = "api_key_custom";
    public string Label { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public bool SetActive { get; set; }
    public string CustomUrl { get; set; } = string.Empty;
    public string CustomModel { get; set; } = string.Empty;
    public string ConnectionName { get; set; } = string.Empty;
}

public sealed class OperationItemResult
{
    public string TargetId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class FileDiffBucket
{
    public int BaseCount { get; set; }
    public int TargetCount { get; set; }
    public List<string> OnlyInBase { get; set; } = [];
    public List<string> OnlyInTarget { get; set; } = [];
    public List<string> SizeDiff { get; set; } = [];
}

public sealed class SecretProviderDiff
{
    public string Provider { get; set; } = string.Empty;
    public int BaseUnique { get; set; }
    public int TargetUnique { get; set; }
    public int MissingInTarget { get; set; }
    public int ExtraInTarget { get; set; }
}

public sealed class ExtensionDiffItem
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string BaseState { get; set; } = string.Empty;
    public string TargetState { get; set; } = string.Empty;
    public string BaseVersion { get; set; } = string.Empty;
    public string TargetVersion { get; set; } = string.Empty;
    public bool VersionDiff { get; set; }
    public bool VersionOutdated { get; set; }
    public bool BaseIsUser { get; set; }
    public bool TargetIsUser { get; set; }
    public bool TargetIsJunction { get; set; }
    public bool MissingInTarget { get; set; }
}

public sealed class ProfileDiff
{
    public string BaseId { get; set; } = string.Empty;
    public string BaseName { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string TargetName { get; set; } = string.Empty;
    public int MissingApiKeys { get; set; }
    public List<SecretProviderDiff> Secrets { get; set; } = [];
    public List<string> MissingConnectionProfiles { get; set; } = [];
    public string BaseModel { get; set; } = string.Empty;
    public string TargetModel { get; set; } = string.Empty;
    public FileDiffBucket Presets { get; set; } = new();
    public FileDiffBucket Worlds { get; set; } = new();
    public FileDiffBucket Characters { get; set; } = new();
    public FileDiffBucket Personas { get; set; } = new();
    public List<ExtensionDiffItem> Extensions { get; set; } = [];
}

public sealed class ProfileHealthRow
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsMain { get; set; }
    public int Port { get; set; }
    public bool Running { get; set; }
    public bool HasPortConflict { get; set; }
    public int UniqueApiKeys { get; set; }
    public DateTime? SecretsMtimeUtc { get; set; }
    public bool IsNewestSecrets { get; set; }
    public string CustomModel { get; set; } = string.Empty;
    public int EnabledExtensions { get; set; }
    public int PresetsCount { get; set; }
    public int WorldsCount { get; set; }
    public int CharactersCount { get; set; }
    public int PersonasCount { get; set; }
    public int BackupsCount { get; set; }
}

public sealed class ArchiveItem
{
    public string ArchiveName { get; set; } = string.Empty;
    public string OriginalId { get; set; } = string.Empty;
    public DateTime ArchivedAtUtc { get; set; }
    public int? Port { get; set; }
    public long SizeBytes { get; set; }
}

public sealed class BackupSnapshot
{
    public string Tag { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public List<string> Files { get; set; } = [];
    public long TotalBytes { get; set; }
}

public sealed class PortCheckResult
{
    public int Port { get; set; }
    public bool Valid { get; set; }
    public bool Available { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public enum DemoteExtensionMode
{
    MoveAndPreserveOthers,
    MoveOnlyToCurrent,
    CopyOverrideKeepGlobal,
}
