using System.Text.Json;
using TextureStudio.App.Services;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace AppWorkflowTests.Fakes;

/// <summary>Tiny workspace seeds for <c>WorkspacePersistenceTests</c>. Each seeded
/// <c>project.json</c> is one group, one item and one tile key, written with
/// <see cref="JsonSerializer"/>'s default options. StudioState's own <c>JsonOptions</c> is
/// <c>new() { WriteIndented = false }</c> (StudioState.cs:22), which is the same thing. The
/// group carries a tile key so the load-time prune of empty ownerless groups
/// (<c>Project.Groups.RemoveAll</c> in <c>LoadFromWorkspaceCoreAsync</c>) keeps it. No archive, no images, no game data, no credentials.</summary>
internal static class WorkspaceFixtures
{
    public const string ProjectFile = "project.json";

    public const string FolderA = "ws-a";
    public const string GroupA = "ws-a-group";
    public const string ItemA = "ws-a-item";
    public const string TileA = "ws-a-tile-1";
    public const string JobLabelA = "ws-a-job";
    /// <summary>An item added in memory after A's last save. It is pending in the debounce.</summary>
    public const string PendingEditA = "ws-a-pending-edit";
    /// <summary>An item added while an earlier auto-save of A is mid-write.</summary>
    public const string NewestEditA = "ws-a-newest-edit";

    public const string FolderB = "ws-b";
    public const string GroupB = "ws-b-group";
    public const string ItemB = "ws-b-item";
    public const string TileB = "ws-b-tile-1";

    public static Dictionary<string, byte[]> ProjectFolderA() =>
        new(StringComparer.Ordinal) { [ProjectFile] = Seed(GroupA, ItemA, TileA) };

    public static Dictionary<string, byte[]> ProjectFolderB() =>
        new(StringComparer.Ordinal) { [ProjectFile] = Seed(GroupB, ItemB, TileB) };

    private static byte[] Seed(string group, string item, string tile)
    {
        var project = new Project
        {
            Items = [new TileItem { Id = item, Name = item, TileKeys = [tile] }],
            Groups = [new TileGroup { Name = group, TileKeys = [tile] }],
        };
        project.Ui.ActiveGroupName = group;
        return JsonSerializer.SerializeToUtf8Bytes(project);
    }

    public static SheetManifest Manifest() =>
        new(CanvasWidth: 1, CanvasHeight: 1, Columns: 1, Rows: 1, UnitPx: 1, GutterPx: 0,
            Reserved: ReservedCorner.None, Cells: []);

    /// <summary>A finished (Ready) job, so no token or countdown is live. It is built only
    /// through GenerationJob's public initialisers.</summary>
    public static GenerationJob ReadyJob(TileGroup group, string label) =>
        new()
        {
            Kind = "generate",
            Group = group,
            Manifest = Manifest(),
            State = JobState.Ready,
            VariantLabel = label,
        };

    public static bool SameBytes(byte[]? expected, byte[]? actual) =>
        expected is null ? actual is null : actual is not null && expected.AsSpan().SequenceEqual(actual);
}

/// <summary>What a stored <c>project.json</c> MEANS: the group, item, tile and job names in it.
/// It is read with the public model and the default serializer. Absent means no file.</summary>
internal sealed record WorkspaceProjectFacts(
    bool Present,
    int ByteCount,
    IReadOnlyList<string> Groups,
    IReadOnlyList<string> Items,
    IReadOnlyList<string> GroupTileKeys,
    IReadOnlyList<string> JobLabels)
{
    public static WorkspaceProjectFacts Of(byte[]? bytes)
    {
        if (bytes is null)
        {
            return new(false, 0, [], [], [], []);
        }
        var project = JsonSerializer.Deserialize<Project>(bytes) ?? new Project();
        return new(
            true,
            bytes.Length,
            project.Groups.Select(g => g.Name).ToArray(),
            project.Items.Select(i => i.Name).ToArray(),
            project.Groups.SelectMany(g => g.TileKeys).ToArray(),
            project.JobHistory.Select(j => j.VariantLabel ?? j.Id).ToArray());
    }

    public bool Mentions(string name) =>
        Groups.Contains(name) || Items.Contains(name) || JobLabels.Contains(name);

    public override string ToString() =>
        Present
            ? $"{ByteCount} bytes; groups [{string.Join(", ", Groups)}]; " +
              $"items [{string.Join(", ", Items)}]; jobs [{string.Join(", ", JobLabels)}]"
            : "absent";
}
