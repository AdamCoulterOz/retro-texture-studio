using System.Text;
using System.Text.Json;
using TextureStudio.App.Services;
using TextureStudio.Core.Generation;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace AppWorkflowTests.Fakes;

/// <summary>The one seeded workspace every revision-persistence test opens, and the pixel facts
/// the assertions rest on. Every accessor returns a FRESH array: RevisionTools.CompositeRegions
/// blends in place, so no fixture array may ever be shared with production.
///
/// Pixel arithmetic (RevisionTools.CompositeRegions, default featherPx = 4): the marked region
/// is the single middle pixel (1,0,1,1), so x0=1, x1=2, y0=0, y1=1, edge = 0 and
/// alpha = (0+1)/4 = 0.25. Middle = round(orig*0.75 + raw*0.25) per channel:
/// 40*.75+200*.25 = 80, 80*.75+160*.25 = 100, 120*.75+120*.25 = 120, 255. Outside pixels are
/// outside every region and stay exactly the original.</summary>
internal static class RevisionSeed
{
    /// <summary>The only credential text anywhere in these tests. Not a key. It reaches
    /// StudioState solely through the fake workspace's <c>gemini-api-key.txt</c> (wsRead).</summary>
    public const string FixtureKey = "offlinefixturekey";

    public const string GroupName = "fixture-sheet";
    public const string JobId = "fixjob01";
    public const string OriginalSheetPath = "generations/fixture-original.png";
    public const string BlockPrompt = "fixture: recolour the middle pixel";
    public const int Width = 3;
    public const int Height = 1;

    public static RevisionRegion MarkedRegion() => new(1, 0, 1, 1);

    public static byte[] OriginalRgba() =>
        RevisionFakeImage.Rgba((10, 20, 30, 255), (40, 80, 120, 255), (70, 80, 90, 255));

    public static byte[] RawProviderRgba() =>
        RevisionFakeImage.Rgba((200, 160, 120, 255), (200, 160, 120, 255), (200, 160, 120, 255));

    public static byte[] ExpectedCompositeRgba() =>
        RevisionFakeImage.Rgba((10, 20, 30, 255), (80, 100, 120, 255), (70, 80, 90, 255));

    public static byte[] OriginalBytes() => RevisionFakeImage.Encode(Width, Height, OriginalRgba());

    public static byte[] RawProviderBytes() => RevisionFakeImage.Encode(Width, Height, RawProviderRgba());

    public static byte[] ExpectedCompositeBytes() =>
        RevisionFakeImage.Encode(Width, Height, ExpectedCompositeRgba());

    public static SheetManifest Manifest() =>
        new(CanvasWidth: Width, CanvasHeight: Height, Columns: Width, Rows: Height, UnitPx: 1,
            GutterPx: 0, Reserved: ReservedCorner.None, Cells: []);

    /// <summary>A fresh store holding exactly three files:
    /// <list type="bullet">
    /// <item><c>project.json</c>: one group (kept by the loader because it has a tile key) and one
    /// Ready generate job whose SheetFile is the original sheet. No open tabs, so the loader's
    /// fire-and-forget SelectJobAsync (RestoreUiState) does not run; tests open the job
    /// themselves through the public SelectJobAsync.</item>
    /// <item><c>generations/fixture-original.png</c>: the FAKE 3x1 original.</item>
    /// <item><c>gemini-api-key.txt</c>: the fixture literal.</item>
    /// </list>
    /// Serialized with System.Text.Json defaults, which is what StudioState's own JsonOptions
    /// are apart from indentation.</summary>
    public static RevisionFakeStore NewStore()
    {
        var project = new Project
        {
            Groups = [new TileGroup { Name = GroupName, TileKeys = ["fixture-tile"] }],
            JobHistory =
            [
                new JobRecord
                {
                    Id = JobId,
                    Kind = "generate",
                    GroupName = GroupName,
                    Created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified),
                    State = nameof(JobState.Ready),
                    SheetFile = OriginalSheetPath,
                    Manifest = Manifest(),
                    Number = 1,
                    Prompts = ["fixture: original generate prompt"],
                },
            ],
            Ui = new UiState(),
        };
        var store = new RevisionFakeStore();
        store.Seed("project.json", JsonSerializer.SerializeToUtf8Bytes(project));
        store.Seed(OriginalSheetPath, OriginalBytes());
        store.Seed(StudioState.ApiKeyFileName, Encoding.UTF8.GetBytes(FixtureKey));
        return store;
    }

    /// <summary>What a user does in the review pane: one red block with one 1x1 region on the
    /// middle pixel and an instruction. Public GenerationJob/RevisionBlock API only.</summary>
    public static RevisionBlock MarkMiddle(GenerationJob job)
    {
        var block = new RevisionBlock(0) { Prompt = BlockPrompt };
        block.Regions.Add(MarkedRegion());
        job.Blocks.Add(block);
        return block;
    }

    /// <summary>The persisted project as production last wrote it (default STJ options).</summary>
    public static Project ReadProject(RevisionFakeStore store) =>
        JsonSerializer.Deserialize<Project>(store.Peek("project.json")
            ?? throw new InvalidOperationException("project.json is missing from the fake store."))
        ?? throw new InvalidOperationException("project.json deserialized to null.");
}
