using System.Text.Json;
using AppWorkflowTests.Fakes;
using TextureStudio.App.Services;
using TextureStudio.Core.Model;

namespace WizardInteractionTests.Fakes;

/// <summary>Tiny seeds for the wizard tests, on top of the linked <see cref="WorkspaceFixtures"/>
/// names (ws-a, ws-b, ws-a-group, ...).
///
/// <see cref="ProjectFolderAWithoutItems"/> is A with one group (one tile key, so the load-time
/// prune keeps it) and NO items. With no archive and no items the wizard opens such a workspace
/// on the Game step (WorkspaceWizard.razor:575-578, 681), so the core tests never render the
/// Data step and its <c>InputFile</c>. Only the Back-chain control uses the linked
/// <see cref="WorkspaceFixtures.ProjectFolderA"/> (which has an item, so it opens on Data).
///
/// The "pending edit" is a GROUP for the same reason: adding an item would send a later
/// AfterOpenAsync to the Data step.</summary>
internal static class WizardFixtures
{
    public const string PendingTileA = "ws-a-pending-tile";
    public const string RunningJobA = "ws-a-running-job";
    public const string RecentIdB = "recent-ws-b";

    public static Dictionary<string, byte[]> ProjectFolderAWithoutItems()
    {
        var project = new Project
        {
            Groups = [new TileGroup { Name = WorkspaceFixtures.GroupA, TileKeys = [WorkspaceFixtures.TileA] }],
        };
        project.Ui.ActiveGroupName = WorkspaceFixtures.GroupA;
        return new(StringComparer.Ordinal)
        {
            [WorkspaceFixtures.ProjectFile] = JsonSerializer.SerializeToUtf8Bytes(project),
        };
    }

    /// <summary>An edit made since A's last save: a new group, in memory only. No Notify, so no
    /// debounce is armed and nothing but a flush/close can put it on disk.</summary>
    public static TileGroup PendingGroupEdit() =>
        new() { Name = WorkspaceFixtures.PendingEditA, TileKeys = [PendingTileA] };

    /// <summary>An in-flight job with its own token source, built only through GenerationJob's
    /// public initialisers. Nothing runs it; the tests watch its token.</summary>
    public static GenerationJob RunningJob(TileGroup group) =>
        new()
        {
            Kind = "generate",
            Group = group,
            Manifest = WorkspaceFixtures.Manifest(),
            State = JobState.Running,
            VariantLabel = RunningJobA,
        };
}
