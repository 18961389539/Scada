namespace Scada.Server.Manual;

public sealed record ManualGenerateRequest(string? Role, string? Title);

public sealed record ManualSectionUpdateRequest(string? HumanText);

public sealed record ManualConflictResolveRequest(bool AcceptAuto);

public sealed record ManualSectionSource(
    string Key,
    string Title,
    int Order,
    string RequiredPermission,
    string AutoText,
    string AutoHash,
    IReadOnlyList<string> VisibleObjects);

public sealed record ManualSimulatedValueView(
    string Name,
    string TagRef,
    string DisplayValue,
    bool Simulated);

public sealed record ManualScreenshotView(
    string Key,
    string Title,
    string Area,
    int Width,
    int Height,
    string Svg,
    IReadOnlyList<ManualSimulatedValueView> SimulatedValues,
    string Note);

public sealed record ManualSourceSnapshot(
    string Role,
    string RoleLabel,
    string SiteName,
    string ConfigVersion,
    string ConfigContentHash,
    IReadOnlyList<ManualSectionSource> Sections,
    IReadOnlyList<ManualScreenshotView> Screenshots);

public sealed record ManualSectionView(
    string Key,
    string Title,
    int Order,
    string RequiredPermission,
    string AutoText,
    string AutoHash,
    string HumanText,
    string BaseAutoHash,
    bool HasHumanEdit,
    bool Conflict,
    string? ConflictReason,
    IReadOnlyList<string> VisibleObjects);

public sealed record ManualConflictView(
    string SectionKey,
    string Title,
    string Reason,
    string BaseAutoHash,
    string NewAutoHash);

public sealed record ManualDocumentView(
    int Id,
    string Role,
    string RoleLabel,
    string Title,
    string Status,
    int Version,
    string ProductVersion,
    string ConfigVersion,
    string ConfigContentHash,
    string SourceHash,
    string CreatedBy,
    long CreatedTs,
    string UpdatedBy,
    long UpdatedTs,
    string? PublishedBy,
    long? PublishedTs,
    IReadOnlyList<ManualSectionView> Sections,
    IReadOnlyList<ManualConflictView> Conflicts,
    IReadOnlyList<ManualScreenshotView> Screenshots);

public sealed record ManualDocumentSummary(
    int Id,
    string Role,
    string RoleLabel,
    string Title,
    string Status,
    int Version,
    string ProductVersion,
    string ConfigVersion,
    string UpdatedBy,
    long UpdatedTs,
    string? PublishedBy,
    long? PublishedTs,
    int ConflictCount,
    int SectionCount);

public sealed class ManualHumanEdit
{
    public string Text { get; set; } = "";
    public string BaseAutoHash { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public long UpdatedTs { get; set; }
}
