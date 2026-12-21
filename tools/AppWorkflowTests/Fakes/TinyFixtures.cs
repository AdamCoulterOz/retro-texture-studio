using TextureStudio.App.Services;
using TextureStudio.Core.Generation;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace AppWorkflowTests.Fakes;

/// <summary>The smallest real objects the public job APIs accept. Nothing here is decoded:
/// the "PNG" bytes are the 8-byte PNG signature, passed through the real ImageCodec to the fake
/// runtime and back. No image data, no game data.</summary>
internal static class TinyFixtures
{
    /// <summary>A fresh 8-byte array per call (the PNG signature) so no two jobs share one.</summary>
    public static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static SheetManifest Manifest() =>
        new(CanvasWidth: 1, CanvasHeight: 1, Columns: 1, Rows: 1, UnitPx: 1, GutterPx: 0,
            Reserved: ReservedCorner.None, Cells: []);

    public static TileGroup Group(string name = "harness-group") => new() { Name = name };

    /// <summary>A job in the given state on the given token source, built through
    /// GenerationJob's public initialisers only.</summary>
    public static GenerationJob Job(
        TileGroup group, JobState state, CancellationTokenSource cts, string label) =>
        new()
        {
            Kind = "generate",
            Group = group,
            Manifest = Manifest(),
            State = state,
            Cts = cts,
            VariantLabel = label,
        };

    /// <summary>A Ready job ReviseJobAsync will accept: sheet bytes present and one colour
    /// block (index 0) with one 1×1 region and a non-blank instruction.</summary>
    public static GenerationJob ReadyWithMarkedRegion(
        TileGroup group, CancellationTokenSource cts, string label)
    {
        var job = Job(group, JobState.Ready, cts, label);
        job.RawPng = Png();
        var block = new RevisionBlock(0) { Prompt = "harness instruction" };
        block.Regions.Add(new RevisionRegion(0, 0, 1, 1));
        job.Blocks.Add(block);
        return job;
    }
}
