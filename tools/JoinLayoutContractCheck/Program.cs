// JoinLayoutContractCheck — LIMITED LINKED-SOURCE DIAGNOSTIC EVIDENCE, NOT APP VALIDATION.
//
// Compiles real production files from src/TextureStudio.Core (which itself targets net11.0) into
// an isolated, package-free net10.0 console and drives them with tiny synthetic solid-colour
// fixtures. It does not run StudioState, the browser canvas (interop.js), any game plugin or any
// game art. Where the app's own composition is described, it is REPRODUCED from source reading
// (file:line cited) — never executed. See README.md for scope, pointers and how to run it.
//
// Tags:  PASS / FAIL  a documented contract held / did not hold for this fixture.
//        INFO         an observation, a current-source prediction, a four-edge verdict, a
//                     HYPOTHETICAL-manifest risk illustration, or a policy note. Never changes the
//                     exit code.
//        DERIV        the harness's own hand-derived arithmetic disagrees with the linked code,
//                     so the harness itself is suspect. Printed only when it happens.
// Exit:  0 all contracts held · 1 a contract FAILed · 2 a DERIV disagreement (overrides 1) ·
//        3 unhandled exception. Nothing is ever auto-fixed.

using TextureStudio.Core.Games;
using TextureStudio.Core.Imaging;

Console.WriteLine("JoinLayoutContractCheck: limited linked-source diagnostic evidence, NOT app validation.");
Console.WriteLine("  9 real files from src/TextureStudio.Core (production targets net11.0) compiled into an isolated");
Console.WriteLine("  net10.0 console. Synthetic solid-colour fixtures only; no StudioState, no browser, no game art.");

var report = new Report();
try
{
    JoinCases.Run(report);
    PackCase.Run(report);
}
catch (Exception ex)
{
    Console.WriteLine();
    Console.WriteLine($"[ERROR] unhandled exception; results above are incomplete.{Environment.NewLine}{ex}");
    return 3;
}
return report.Finish();

// ---------------------------------------------------------------------------------------------
// Cases 1 and 2: join layout (PlanLayoutRuns manifest) versus join composition (StitchRun /
// StitchGrid placed into the run's union box, as the app does).
// ---------------------------------------------------------------------------------------------

enum Edge { Bottom, Top }

/// <summary>One join member with every hand-derived number the fixture asserts about it.</summary>
/// <param name="PredictedCell">Current-source hand prediction of the manifest cell. Reported as
/// INFO only — it is the very geometry under dispute, so it is never asserted as correct.</param>
/// <param name="HandStitched">Where the member lands inside the stitched (native-size) image.</param>
/// <param name="HandComposed">Where the member's colour lands on the composed sheet.</param>
/// <param name="HandOwnInside">How many of its own colour pixels fall inside its manifest cell.</param>
sealed record Member(
    string Key, int UnitsX, int UnitsY, int ArtW, int ArtH, Rgb Colour,
    Box PredictedCell, Box HandStitched, Box HandComposed, int HandOwnInside);

sealed record JoinFixture(
    string Id, string Title, int UnitPx, int GutterPx, JoinRun Join, Member[] Members,
    int HandSide, int HandColumns, Box HandUnion, (int W, int H) HandStitchedSize,
    (int W, int H, int Dx, int Dy) HandFit, Edge AlignEdge, string PixelContractSource,
    string? ManifestContractText = null,
    Func<IReadOnlyList<(string Key, Box Cell)>, (bool Holds, string Observed)>? ManifestContract = null);

/// <summary>What one fixture observed: manifest cells, and each member's cell beside its composed
/// art box. <see cref="Placed"/> is empty when ComposeGroups did not yield exactly one run.</summary>
sealed record FixtureResult(
    IReadOnlyList<(string Key, Box Cell)> Cells, IReadOnlyList<(string Key, Box Cell, Box Art)> Placed);

/// <summary>Hand derivation of a HYPOTHETICAL planner-only bottom-align, built inside the harness from
/// the observed manifest (production code is never changed). Each consecutive group of
/// <paramref name="RowLength"/> members (join order) is moved down so its bottom meets the row's lowest.</summary>
sealed record NaiveBottomAlign(
    string Label, int RowLength, Box[] HandCells, int HandColumns, Box HandUnion,
    (int W, int H) HandStitchedSize, int[] HandOutsideUnion);

static class JoinCases
{
    public static void Run(Report r)
    {
        Case1(r);
        Case2(r);
        r.Info("DEFERRED",
            "owner decisions, no layout fix attempted or proposed here: (1) flat runs: the cross-axis cell uses Span() " +
            "and so includes gutters that whole-unit art does not cover (C1/C1-MIRROR dH -8, C1-VMIX dW -8): keep the " +
            "letterbox, or pad cell/art differently? (2) grids: column-aligned with holes (planner) or row-packed " +
            "(StitchGrid / SplitJoinedBake) for mixed widths (C2), and which in-row edge for mixed heights (C2-MIXH)? " +
            "(3) any planner alignment change must move together with the app's column inference and lead-origin " +
            "union (StudioState.cs:2865, 2880-2882), the union-box slicer (StudioState.cs:3208-3219) and platter " +
            "segments (PlannedLayout doc SheetComposer.cs:24-25; platter hazard from independent consumer review, " +
            "not modelled here). See the C1-MIRROR / C2-MIXH hypothetical-risk lines.");
    }

    // ---- Case 1: horizontal join with mixed heights, plus legitimate-semantics controls ----
    //
    // Documented contract (SheetComposer.cs:149-151, StitchRun's own doc): "left to right on a
    // shared baseline, or top to bottom on a shared left edge ... Mixed footprints sit on the
    // bottom/left edge, matching how the layout places cells." So for a horizontal join the
    // manifest's member bottoms should be equal, and each member's composed art should sit on
    // its own cell up to one offset shared by the whole run.
    private static void Case1(Report r)
    {
        // C1 — a=1x2, b=1x1, unit 64, gutter 8. Native art 16px per unit (scales x4).
        //   PlanLayoutRuns: maxRun=1+1=2, area 3 -> SquareSide 2, widest 2 -> side 2; canvas 8+2*72=152.
        //   run w=2 h=max(2,1)=2 at (0,0). Horizontal seamless: x butts (w=X*64), h=Span(Y)=Y*64+(Y-1)*8.
        //   a: (8,8) 64x136 -> bottom 144.   b: (8+64,8) 64x64 -> bottom 72.   <- reported discrepancy
        //   App compose (StudioState.cs:2858-2883): cols = #cells with lead.Y = 2; union = (8,8) 128x136.
        //   StitchRun([16x32 red, 16x16 green]) = 32x32, b pasted at y = 32-16 = 16 (bottom-aligned).
        //   FitInto 32x32 -> 128x136: scale min(4, 4.25)=4, whole -> ScaleNearest(4) = 128x128,
        //   offset ((128-128)/2, (136-128)/2) = (0,4) -> art origin (8,12).
        //   red  -> (8,12) 64x128;  green -> (8+64, 12+64) = (72,76) 64x64 = rows 76..139.
        //   b's manifest cell is rows 8..71: 0 of b's 4096 pixels land in it. Centre (104,40) vs (104,108).
        //   Four edges, art minus cell: a L0 T+4 R0 B-4, size (0,-8) [-8 = the Span gutter]; b L0 T+68 R0 B+68.
        var c1 = new JoinFixture(
            Id: "C1",
            Title: "horizontal join, mixed heights a=1x2 + b=1x1, unit 64, gutter 8 (reported discrepancy)",
            UnitPx: 64, GutterPx: 8, Join: new JoinRun(["a", "b"]),
            Members:
            [
                new Member("a", 1, 2, 16, 32, Px.Red,
                    PredictedCell: new Box(8, 8, 64, 136), HandStitched: new Box(0, 0, 16, 32),
                    HandComposed: new Box(8, 12, 64, 128), HandOwnInside: 64 * 128),
                new Member("b", 1, 1, 16, 16, Px.Green,
                    PredictedCell: new Box(72, 8, 64, 64), HandStitched: new Box(16, 16, 16, 16),
                    HandComposed: new Box(72, 76, 64, 64), HandOwnInside: 0),
            ],
            HandSide: 2, HandColumns: 2, HandUnion: new Box(8, 8, 128, 136), HandStitchedSize: (32, 32),
            HandFit: (128, 128, 0, 4), AlignEdge: Edge.Bottom,
            PixelContractSource: "StitchRun doc SheetComposer.cs:149-151; PlannedLayout doc SheetComposer.cs:24-25",
            ManifestContractText: "horizontal join members share a bottom edge in the manifest " +
                                  "(SheetComposer.cs:149-151: 'Mixed footprints sit on the bottom/left edge, " +
                                  "matching how the layout places cells')",
            ManifestContract: SameBottom);
        var c1Result = RunFixture(r, c1);

        // C1-H control — equal heights a=1x1, b=1x1, horizontal.
        //   side: maxRun 2, area 2 -> 2. a (8,8) 64x64, b (72,8) 64x64. union (8,8) 128x64, cols 2.
        //   stitched 32x16 (a x0, b x16). FitInto x4 -> 128x64, offset (0,0). Art == cells exactly.
        RunFixture(r, new JoinFixture(
            Id: "C1-H",
            Title: "control: horizontal join, equal heights a=1x1 + b=1x1, unit 64, gutter 8",
            UnitPx: 64, GutterPx: 8, Join: new JoinRun(["a", "b"]),
            Members:
            [
                new Member("a", 1, 1, 16, 16, Px.Red, new Box(8, 8, 64, 64), new Box(0, 0, 16, 16),
                    new Box(8, 8, 64, 64), 64 * 64),
                new Member("b", 1, 1, 16, 16, Px.Green, new Box(72, 8, 64, 64), new Box(16, 0, 16, 16),
                    new Box(72, 8, 64, 64), 64 * 64),
            ],
            HandSide: 2, HandColumns: 2, HandUnion: new Box(8, 8, 128, 64), HandStitchedSize: (32, 16),
            HandFit: (128, 64, 0, 0), AlignEdge: Edge.Bottom,
            PixelContractSource: "SheetComposer.cs:149-151",
            ManifestContractText: "horizontal join members share a bottom edge in the manifest (SheetComposer.cs:149-151)",
            ManifestContract: SameBottom));

        // C1-V control — vertical a=1x1 over b=1x1.
        //   maxRun = max X = 1, area 2 -> side 2. Vertical seamless: y butts (h=Y*64), w=Span(X).
        //   a (8,8) 64x64, b (8,72) 64x64. union (8,8) 64x128; cols = 1 -> StitchGrid -> vertical.
        //   stitched 16x32 (b at y16). FitInto x4 -> 64x128, offset (0,0). Art == cells exactly.
        RunFixture(r, new JoinFixture(
            Id: "C1-V",
            Title: "control: vertical join, a=1x1 over b=1x1, unit 64, gutter 8",
            UnitPx: 64, GutterPx: 8, Join: new JoinRun(["a", "b"], Vertical: true),
            Members:
            [
                new Member("a", 1, 1, 16, 16, Px.Red, new Box(8, 8, 64, 64), new Box(0, 0, 16, 16),
                    new Box(8, 8, 64, 64), 64 * 64),
                new Member("b", 1, 1, 16, 16, Px.Green, new Box(8, 72, 64, 64), new Box(0, 16, 16, 16),
                    new Box(8, 72, 64, 64), 64 * 64),
            ],
            HandSide: 2, HandColumns: 1, HandUnion: new Box(8, 8, 64, 128), HandStitchedSize: (16, 32),
            HandFit: (64, 128, 0, 0), AlignEdge: Edge.Top,
            PixelContractSource: "SheetComposer.cs:149-151",
            ManifestContractText: "vertical join members share a left edge in the manifest (SheetComposer.cs:149-151)",
            ManifestContract: SameLeft));

        // C1-VMIX control — vertical, mixed widths a=2x1 over b=1x1 (the vertical analogue of C1).
        //   maxRun = max X = 2, area 3 -> 2, widest 2 -> side 2. a (8,8) Span(2)=136 x 64; b (8,72) 64x64.
        //   union (8,8) 136x128; cols 1. stitched 32x32: a (0,0) 32x16, b (0,16) 16x16 (left-aligned).
        //   FitInto -> scale min(4.25, 4)=4 -> 128x128, offset ((136-128)/2, 0) = (4,0) -> origin (12,8).
        //   red (12,8) 128x64; green (12,72) 64x64. Both members shift +4 in x: ONE shared offset.
        //   b's green: x 12..75 vs cell 8..71 -> 60*64 = 3840 of 4096 inside.
        //   Four edges: a L+4 T0 R-4 B0, size (-8,0) [Span gutter]; b L+4 T0 R+4 B0 (overhangs its cell's right
        //   edge by 4). Left/top agree -> C1-VMIX.pixels PASSes, yet the right edges differ: footprint/art size.
        RunFixture(r, new JoinFixture(
            Id: "C1-VMIX",
            Title: "control: vertical join, mixed widths a=2x1 over b=1x1, unit 64, gutter 8",
            UnitPx: 64, GutterPx: 8, Join: new JoinRun(["a", "b"], Vertical: true),
            Members:
            [
                new Member("a", 2, 1, 32, 16, Px.Red, new Box(8, 8, 136, 64), new Box(0, 0, 32, 16),
                    new Box(12, 8, 128, 64), 128 * 64),
                new Member("b", 1, 1, 16, 16, Px.Green, new Box(8, 72, 64, 64), new Box(0, 16, 16, 16),
                    new Box(12, 72, 64, 64), 60 * 64),
            ],
            HandSide: 2, HandColumns: 1, HandUnion: new Box(8, 8, 136, 128), HandStitchedSize: (32, 32),
            HandFit: (128, 128, 4, 0), AlignEdge: Edge.Top,
            PixelContractSource: "SheetComposer.cs:149-151",
            ManifestContractText: "vertical join members share a left edge in the manifest (SheetComposer.cs:149-151)",
            ManifestContract: SameLeft));

        r.Info("C1",
            "cross-axis note, not judged: a horizontal member's height and a vertical member's width use Span() " +
            "(gutters included, SheetComposer.cs:414-419) while art scales by whole units, so FitInto letterboxes " +
            "a 2-unit cross axis by gutter/2 = 4px (C1 dy +4, C1-VMIX dx +4). It is one offset for the whole run, " +
            "so it does not move members relative to each other.");
        r.Info("C1",
            "impact scope, source-traced only: the slicer cuts a joined run by its union box (StudioState.cs:3208-3219) " +
            "and splits bakes by StitchRun geometry (StudioState.cs:1027-1073); per-member cells feed what reads the " +
            "manifest directly (PlannedLayout doc SheetComposer.cs:24-25 says the platter renders from it). Real " +
            "round-trip impact is NOT exercised here.");

        Case1Mirror(r, c1, c1Result);
    }

    // ---- C1-MIRROR: C1's members in the opposite join order (short member leads) ----
    //
    // Today the order changes nothing relative: the same split appears. The mirror matters for the
    // naive-fix hazard: the app takes the union ORIGIN from the lead (StudioState.cs:2880-2882) and
    // infers columns from cells sharing lead.Y (StudioState.cs:2865), so which member leads decides
    // what a planner-only bottom-align would break.
    private static void Case1Mirror(Report r, JoinFixture c1, FixtureResult c1Result)
    {
        // C1-MIRROR — b=1x1 green (lead), then a=1x2 red; unit 64, gutter 8; Join ["b","a"].
        //   Planner, same rules as C1 (order only changes x): maxRun 2, area 3 -> side 2; canvas 152.
        //   Run 2x2 at (0,0), members top-aligned as in C1:
        //   b: (8,8) 64x64 -> bottom 72.   a: (8+64=72, 8) 64x136 -> bottom 144.
        //   App: lead b, cols = #cells with Y=8 = 2; union (8,8) (136-8)x(144-8) = 128x136.
        //   StitchRun([16x16 green, 16x32 red]) = 32x32: b at (0, 32-16=16), a at (16,0).
        //   FitInto 32x32 -> 128x136: x4 -> 128x128, offset (0,4) -> origin (8,12).
        //   green -> (8, 12+16*4=76) 64x64, rows 76..139;  red -> (8+16*4=72, 12) 64x128, rows 12..139.
        //   b's cell rows 8..71 -> 0 of 4096 inside; a's cell rows 8..143 -> 64*128 = 8192 inside.
        //   (dLeft,dBottom): b(0,+68) a(0,-4) -> not one offset. Four edges: b L0 T+68 R0 B+68;
        //   a L0 T+4 R0 B-4, size (0,-8).
        var mirror = new JoinFixture(
            Id: "C1-MIRROR",
            Title: "mirror of C1: short member leads, b=1x1 then a=1x2, unit 64, gutter 8",
            UnitPx: 64, GutterPx: 8, Join: new JoinRun(["b", "a"]),
            Members:
            [
                new Member("b", 1, 1, 16, 16, Px.Green,
                    PredictedCell: new Box(8, 8, 64, 64), HandStitched: new Box(0, 16, 16, 16),
                    HandComposed: new Box(8, 76, 64, 64), HandOwnInside: 0),
                new Member("a", 1, 2, 16, 32, Px.Red,
                    PredictedCell: new Box(72, 8, 64, 136), HandStitched: new Box(16, 0, 16, 32),
                    HandComposed: new Box(72, 12, 64, 128), HandOwnInside: 64 * 128),
            ],
            HandSide: 2, HandColumns: 2, HandUnion: new Box(8, 8, 128, 136), HandStitchedSize: (32, 32),
            HandFit: (128, 128, 0, 4), AlignEdge: Edge.Bottom,
            PixelContractSource: "StitchRun doc SheetComposer.cs:149-151; PlannedLayout doc SheetComposer.cs:24-25",
            ManifestContractText: "horizontal join members share a bottom edge in the manifest " +
                                  "(SheetComposer.cs:149-151), independent of join order",
            ManifestContract: SameBottom);
        var mirrorResult = RunFixture(r, mirror);

        // HYPOTHETICAL naive planner-only bottom-align (built in the harness from the observed cells):
        //   C1 order: a (8,8) 64x136 stays; b -> (72, 144-64=80) 64x64.
        //     cols = #cells with Y = lead a.Y 8 = 1 (today 2) -> StitchGrid stacks: 16 x (32+16) = 16x48.
        //     union (8,8) (136-8)x(144-8) = 128x136; nothing outside it.
        //   Mirror: b (lead) -> (8, 144-64=80) 64x64; a (72,8) 64x136 stays.
        //     cols = #cells with Y = lead b.Y 80 = 1 -> StitchGrid 16 x (16+32) = 16x48.
        //     union (lead.X 8, lead.Y 80) (136-8)x(144-80) = 128x64. a's cell rows 8..79 sit above it:
        //     72*64 = 4608 of a's 64*136 = 8704 cell px outside the union; b 0.
        //   Both would satisfy SameBottom, so a green C1.manifest alone would hide the breakage.
        NaiveBottomAlignRisk(r, "C1-MIRROR", c1, c1Result, new NaiveBottomAlign(
            Label: "C1 order (tall a leads)", RowLength: 2,
            HandCells: [new Box(8, 8, 64, 136), new Box(72, 80, 64, 64)],
            HandColumns: 1, HandUnion: new Box(8, 8, 128, 136), HandStitchedSize: (16, 48),
            HandOutsideUnion: [0, 0]));
        NaiveBottomAlignRisk(r, "C1-MIRROR", mirror, mirrorResult, new NaiveBottomAlign(
            Label: "mirror order (short b leads)", RowLength: 2,
            HandCells: [new Box(8, 80, 64, 64), new Box(72, 8, 64, 136)],
            HandColumns: 1, HandUnion: new Box(8, 80, 128, 64), HandStitchedSize: (16, 48),
            HandOutsideUnion: [0, 4608]));
    }

    /// <summary>Source-traced risk illustration. Applies a HYPOTHETICAL planner-only bottom-align to the
    /// observed manifest cells and feeds them through the app's transcribed column/union arithmetic
    /// (<see cref="AppCompose.LeadGeometry"/>) and the linked StitchGrid. No production code is changed;
    /// StudioState is not executed. Every derived number is DERIV-checked against the hand derivation.</summary>
    private static void NaiveBottomAlignRisk(Report r, string id, JoinFixture f, FixtureResult today, NaiveBottomAlign h)
    {
        if (today.Placed.Count == 0)
        {
            return; // grouping already disagreed with the hand derivation (DERIV printed above)
        }
        var cellOf = today.Cells.ToDictionary(c => c.Key, c => c.Cell);
        var current = f.Members.Select(m => cellOf[m.Key]).ToList();
        var hypo = new List<Box>();
        for (var i = 0; i < current.Count; i += h.RowLength)
        {
            var row = current.Skip(i).Take(h.RowLength).ToList();
            var bottom = row.Max(b => b.Bottom);
            hypo.AddRange(row.Select(b => b with { Y = bottom - b.H }));
        }
        r.Derive(id, $"{h.Label}: hypothetical bottom-aligned cells", string.Join(" ", hypo), string.Join(" ", h.HandCells));

        var (todayCols, _) = AppCompose.LeadGeometry(current);
        var (cols, union) = AppCompose.LeadGeometry(hypo);
        r.Derive(id, $"{h.Label}: hypothetical columns (StudioState.cs:2865 rule)", cols, h.HandColumns);
        r.Derive(id, $"{h.Label}: hypothetical union (StudioState.cs:2880-2882 rule)", union, h.HandUnion);
        var stitched = SheetComposer.StitchGrid(f.Members.Select(m => Px.Solid(m.ArtW, m.ArtH, m.Colour)).ToList(), cols);
        r.Derive(id, $"{h.Label}: linked StitchGrid size at hypothetical columns",
            (stitched.Width, stitched.Height), h.HandStitchedSize);
        var outside = hypo.Select(b => b.W * b.H - Box.Overlap(b, union)).ToArray();
        r.Derive(id, $"{h.Label}: hypothetical cell px outside the union",
            string.Join(",", outside), string.Join(",", h.HandOutsideUnion));

        var keyed = f.Members.Select((m, i) => (m.Key, Cell: hypo[i])).ToList();
        var cropped = f.Members.Select((m, i) => (m.Key, Out: outside[i], Area: hypo[i].W * hypo[i].H))
            .Where(x => x.Out > 0).ToList();
        var manifestNote = f.ManifestContract is { } contract
            ? $" {f.Id}.manifest's check would {(contract(keyed).Holds ? "PASS" : "FAIL")} on these cells, so a " +
              "green manifest contract alone would not reveal this."
            : "";
        r.Info(id,
            $"SOURCE-TRACED RISK on a HYPOTHETICAL manifest built in this harness (no production change; StudioState " +
            $"not executed; only the linked StitchGrid ran). {h.Label}: if the planner alone bottom-aligned each row " +
            $"({string.Join(" ", keyed.Select(k => $"{k.Key}{k.Cell}"))}), the app's column inference (cells sharing " +
            $"lead.Y, StudioState.cs:2865) gives {cols} instead of {todayCols}, so StitchGrid would build " +
            $"{stitched.Width}x{stitched.Height} instead of {f.HandStitchedSize.W}x{f.HandStitchedSize.H}" +
            (cols != todayCols ? " (wrong grid shape: app grouping breaks)" : "") +
            $". Union origin is the lead's (X,Y) (StudioState.cs:2880-2882): {union}; " +
            (cropped.Count > 0
                ? string.Join(", ", cropped.Select(c => $"{c.Key} has {c.Out}/{c.Area} cell px outside it")) +
                  ", which the union-box slicer (StudioState.cs:3208-3219) would cut away."
                : "every hypothetical cell lies inside it for this order.") +
            manifestNote);
    }

    // ---- Case 2: two-row grid with unequal per-row widths ----
    //
    // Two documented geometries meet here. The planner sizes a grid by per-COLUMN maximum widths
    // (SheetComposer.cs:221-225, 333-349, 379-380). StitchGrid butts each ROW separately
    // (SheetComposer.cs:177-193) and SplitJoinedBake claims to invert StitchGrid
    // (StudioState.cs:1027-1031). The app composes the stitch into the manifest's union box.
    private static void Case2(Report r)
    {
        // C2 — p=1x1 red, q=2x1 green / r=2x1 blue, s=1x1 yellow; Columns 2; unit 16, gutter 8.
        //   maxRun = colmax(p,r)=2 + colmax(q,s)=2 = 4; area 6 -> SquareSide 3; side = 4; canvas 8+4*24 = 104.
        //   colWidths [2,2], rowHeights [1,1]; block 4x2 at (0,0); origin (8,8); no gutters inside.
        //   p (8,8) 16x16 · q (8+2*16=40, 8) 32x16 · r (8, 24) 32x16 · s (40, 24) 16x16.
        //   union (8,8) 64x32; cols = #cells with Y=8 = 2.
        //   StitchGrid: band0 = [p|q] 48x16 (q at x16), band1 = [r|s] 48x16 (s at x32) -> 48x32.
        //   FitInto 48x32 -> 64x32: scale min(1.33, 1)=1 -> 48x32, offset ((64-48)/2, 0) = (8,0) -> origin (16,8).
        //   p (16,8) · q (32,8) · r (16,24) · s (48,24). dLeft: p +8, q -8, r +8, s +8 -> not one offset.
        //   Own pixels inside own cell: p 8*16=128, q 24*16=384, r 24*16=384, s 8*16=128.
        var grid = RunFixture(r, new JoinFixture(
            Id: "C2",
            Title: "grid join, rows [p=1x1, q=2x1] / [r=2x1, s=1x1], Columns 2, unit 16, gutter 8",
            UnitPx: 16, GutterPx: 8, Join: new JoinRun(["p", "q", "r", "s"], Columns: 2),
            Members:
            [
                new Member("p", 1, 1, 16, 16, Px.Red, new Box(8, 8, 16, 16), new Box(0, 0, 16, 16),
                    new Box(16, 8, 16, 16), 8 * 16),
                new Member("q", 2, 1, 32, 16, Px.Green, new Box(40, 8, 32, 16), new Box(16, 0, 32, 16),
                    new Box(32, 8, 32, 16), 24 * 16),
                new Member("r", 2, 1, 32, 16, Px.Blue, new Box(8, 24, 32, 16), new Box(0, 16, 32, 16),
                    new Box(16, 24, 32, 16), 24 * 16),
                new Member("s", 1, 1, 16, 16, Px.Yellow, new Box(40, 24, 16, 16), new Box(32, 16, 16, 16),
                    new Box(48, 24, 16, 16), 8 * 16),
            ],
            HandSide: 4, HandColumns: 2, HandUnion: new Box(8, 8, 64, 32), HandStitchedSize: (48, 32),
            HandFit: (48, 32, 8, 0), AlignEdge: Edge.Bottom,
            PixelContractSource: "planner grid SheetComposer.cs:333-349,379-394 vs StitchGrid SheetComposer.cs:177-193; " +
                                 "PlannedLayout doc SheetComposer.cs:24-25"));

        var cell = grid.Cells.ToDictionary(c => c.Key, c => c.Cell);
        if (cell.Count == 4)
        {
            var blockRight = grid.Cells.Max(c => c.Cell.Right);
            r.Info("C2",
                $"precise mismatch: the manifest block is {blockRight - cell["p"].X}px wide (per-column maxima) while each " +
                $"stitched row is 48px (per-row sums, see DERIV-checked stitch size). Row 0: p ends x={cell["p"].Right}, q " +
                $"starts x={cell["q"].X} ({cell["q"].X - cell["p"].Right}px hole inside a Seamless run); row 1: r ends " +
                $"x={cell["r"].Right}, s starts x={cell["s"].X} (butted) and the row stops {blockRight - cell["s"].Right}px " +
                "short of the block. Relative to the lead, q sits at +32px in the manifest but +16px in the stitch; after " +
                "FitInto centres 48px in 64px (+8), p/r/s land +8px and q -8px from their cells.");
            r.Info("C2",
                "grouping unaffected: ComposeGroups uses RunLead (SheetComposer.cs:124-130), so the hole does not split the " +
                "run, although its doc (SheetComposer.cs:103-104) describes runs as butted cells.");
        }
        r.Info("C2",
            "POLICY, not decided here: whether a grid with unequal per-row widths should be column-aligned with holes " +
            "(planner) or row-packed (StitchGrid / SplitJoinedBake) is a product decision. This harness only shows the two " +
            "paths disagree for this fixture and agree for the uniform control below.");

        // C2-U control — 2x2 grid of 1x1 tiles, unit 16, gutter 8.
        //   maxRun 1+1 = 2, area 4 -> side 2; canvas 56. p (8,8) q (24,8) r (8,24) s (24,24), all 16x16.
        //   union (8,8) 32x32; stitched 32x32; FitInto same size -> (0,0). Art == cells exactly.
        RunFixture(r, new JoinFixture(
            Id: "C2-U",
            Title: "control: uniform 2x2 grid of 1x1 tiles, Columns 2, unit 16, gutter 8",
            UnitPx: 16, GutterPx: 8, Join: new JoinRun(["p", "q", "r", "s"], Columns: 2),
            Members:
            [
                new Member("p", 1, 1, 16, 16, Px.Red, new Box(8, 8, 16, 16), new Box(0, 0, 16, 16),
                    new Box(8, 8, 16, 16), 256),
                new Member("q", 1, 1, 16, 16, Px.Green, new Box(24, 8, 16, 16), new Box(16, 0, 16, 16),
                    new Box(24, 8, 16, 16), 256),
                new Member("r", 1, 1, 16, 16, Px.Blue, new Box(8, 24, 16, 16), new Box(0, 16, 16, 16),
                    new Box(8, 24, 16, 16), 256),
                new Member("s", 1, 1, 16, 16, Px.Yellow, new Box(24, 24, 16, 16), new Box(16, 16, 16, 16),
                    new Box(24, 24, 16, 16), 256),
            ],
            HandSide: 2, HandColumns: 2, HandUnion: new Box(8, 8, 32, 32), HandStitchedSize: (32, 32),
            HandFit: (32, 32, 0, 0), AlignEdge: Edge.Bottom,
            PixelContractSource: "SheetComposer.cs:177-193, 379-394"));

        Case2MixedHeights(r);
    }

    // ---- C2-MIXH: 2x2 grid with mixed heights inside one row ----
    //
    // Equal column widths, so C2's width question does not arise; the only difference is a 1x2 and
    // a 1x1 sharing row 0. Checks the manifest against the bottom-aligned StitchGrid positions.
    private static void Case2MixedHeights(Report r)
    {
        // C2-MIXH — rows [p=1x2 red, q=1x1 green] / [r=1x1 blue, s=1x1 yellow], Columns 2, unit 16, gutter 8.
        //   Carried from C2/C1 (rules not re-read for this case): grid cells butt on both axes (C2's 2x1 q is
        //   32 wide, not Span 40) and a short member sits at the TOP of its band, like C1's b. If either is
        //   wrong, the columns/union/own-px DERIV lines below fire.
        //   colWidths [max(1,1), max(1,1)] = [1,1]; rowHeights [max(2,1), max(1,1)] = [2,1].
        //   maxRun 1+1 = 2; area 2+1+1+1 = 5 -> SquareSide 3; side 3; canvas 8+3*24 = 80. Block 2x3 at (0,0).
        //   p (8,8) 16x32 · q (8+16=24, 8) 16x16 · r (8, 8+2*16=40) 16x16 · s (24,40) 16x16.
        //   union (8,8) (40-8)x(56-8) = 32x48; cols = #cells with Y=8 = 2 (p, q).
        //   StitchGrid: band0 [p|q] 32x32, q bottom-aligned at (16, 32-16=16); band1 [r|s] 32x16 at y=32:
        //   r (0,32), s (16,32). Stitched 32x48. FitInto 32x48 -> 32x48: scale 1, offset (0,0).
        //   Sheet: p (8,8) 16x32 · q (24,24) 16x16 · r (8,40) 16x16 · s (24,40) 16x16.
        //   Own px inside own cell: p 512, q 0 (art rows 24..39, cell rows 8..23), r 256, s 256.
        //   (dLeft,dBottom): p(0,0) q(0,+16) r(0,0) s(0,0) -> not one offset. Four edges: q L0 T+16 R0 B+16,
        //   everyone else 0; no size differences (no Span gutter inside a grid).
        var mixedFixture = new JoinFixture(
            Id: "C2-MIXH",
            Title: "grid join, mixed heights in one row: [p=1x2, q=1x1] / [r=1x1, s=1x1], Columns 2, unit 16, gutter 8",
            UnitPx: 16, GutterPx: 8, Join: new JoinRun(["p", "q", "r", "s"], Columns: 2),
            Members:
            [
                new Member("p", 1, 2, 16, 32, Px.Red, new Box(8, 8, 16, 32), new Box(0, 0, 16, 32),
                    new Box(8, 8, 16, 32), 16 * 32),
                new Member("q", 1, 1, 16, 16, Px.Green, new Box(24, 8, 16, 16), new Box(16, 16, 16, 16),
                    new Box(24, 24, 16, 16), 0),
                new Member("r", 1, 1, 16, 16, Px.Blue, new Box(8, 40, 16, 16), new Box(0, 32, 16, 16),
                    new Box(8, 40, 16, 16), 256),
                new Member("s", 1, 1, 16, 16, Px.Yellow, new Box(24, 40, 16, 16), new Box(16, 32, 16, 16),
                    new Box(24, 40, 16, 16), 256),
            ],
            HandSide: 3, HandColumns: 2, HandUnion: new Box(8, 8, 32, 48), HandStitchedSize: (32, 48),
            HandFit: (32, 48, 0, 0), AlignEdge: Edge.Bottom,
            PixelContractSource: "StitchGrid rows SheetComposer.cs:177-193 with StitchRun doc :149-151; " +
                                 "PlannedLayout doc SheetComposer.cs:24-25");
        var mixed = RunFixture(r, mixedFixture);

        var g = mixed.Placed.ToDictionary(p => p.Key);
        if (g.Count == 4)
        {
            var qArt = g["q"].Art;
            var qInAnyCell = mixed.Cells.Sum(c => Box.Overlap(qArt, c.Cell));
            r.Info("C2-MIXH",
                $"row 0 (p 1x2, q 1x1): manifest tops p={g["p"].Cell.Y} q={g["q"].Cell.Y}, bottoms p={g["p"].Cell.Bottom} " +
                $"q={g["q"].Cell.Bottom}; composed art tops p={g["p"].Art.Y} q={qArt.Y}, bottoms p={g["p"].Art.Bottom} " +
                $"q={qArt.Bottom}. The manifest top-aligns q in its 2-unit band while StitchGrid bottom-aligns it, so q's " +
                $"art {qArt} overlaps {qInAnyCell} px of ANY manifest cell. Row 1: " +
                $"{EdgeDelta.Of("r", g["r"].Cell, g["r"].Art)} {EdgeDelta.Of("s", g["s"].Cell, g["s"].Art)}. No manifest " +
                "contract is asserted for in-row grid alignment: no document read states the grid planner's rule " +
                "(deferred owner decision).");
        }

        // HYPOTHETICAL naive bottom-align: row 0 bottom 40 -> q (24, 40-16=24); row 1 already level.
        //   cols = #cells with Y = lead p.Y 8 = 1 (today 2) -> StitchGrid stacks 16 x (32+16+16+16) = 16x80.
        //   union unchanged (8,8) 32x48; nothing outside it.
        NaiveBottomAlignRisk(r, "C2-MIXH", mixedFixture, mixed, new NaiveBottomAlign(
                Label: "C2-MIXH row 0 bottom-aligned", RowLength: 2,
                HandCells: [new Box(8, 8, 16, 32), new Box(24, 24, 16, 16), new Box(8, 40, 16, 16), new Box(24, 40, 16, 16)],
                HandColumns: 1, HandUnion: new Box(8, 8, 32, 48), HandStitchedSize: (16, 80),
                HandOutsideUnion: [0, 0, 0, 0]));
    }

    private static (bool Holds, string Observed) SameBottom(IReadOnlyList<(string Key, Box Cell)> cells) =>
        (cells.Select(c => c.Cell.Bottom).Distinct().Count() == 1,
         string.Join(", ", cells.Select(c => $"{c.Key}.bottom={c.Cell.Bottom}")));

    private static (bool Holds, string Observed) SameLeft(IReadOnlyList<(string Key, Box Cell)> cells) =>
        (cells.Select(c => c.Cell.X).Distinct().Count() == 1,
         string.Join(", ", cells.Select(c => $"{c.Key}.left={c.Cell.X}")));

    private static FixtureResult RunFixture(Report r, JoinFixture f)
    {
        var id = f.Id;
        r.Section(id, f.Title);

        var units = f.Members.ToDictionary(m => m.Key, m => new TileUnits(m.UnitsX, m.UnitsY));
        var keys = f.Members.Select(m => m.Key).ToList();
        var plan = SheetComposer.PlanLayoutRuns(keys, f.UnitPx, f.GutterPx, [f.Join], key => units[key]);
        var manifest = plan.Manifest;
        var cells = manifest.Cells.Select(c => (Key: c.TileKey, Cell: Box.Of(c))).ToList();
        var cellOf = cells.ToDictionary(c => c.Key, c => c.Cell);

        // The manifest is the geometry under dispute: reported against the current-source hand
        // prediction as INFO, never asserted as correct.
        r.Predict(id, "manifest",
            $"side {plan.Side}, canvas {manifest.CanvasWidth}, " +
            string.Join(" ", keys.Select(k => $"{k}{cellOf.GetValueOrDefault(k)}")),
            $"side {f.HandSide}, canvas {f.GutterPx + f.HandSide * (f.UnitPx + f.GutterPx)}, " +
            string.Join(" ", f.Members.Select(m => $"{m.Key}{m.PredictedCell}")));

        if (f.ManifestContract is { } contract)
        {
            var (holds, observed) = contract(cells);
            r.Contract($"{id}.manifest", holds, $"{f.ManifestContractText}. Hand: holds. Observed: {observed}");
        }

        var art = f.Members.ToDictionary(m => m.Key, m => Px.Solid(m.ArtW, m.ArtH, m.Colour));
        var before = art.ToDictionary(p => p.Key, p => Px.Snapshot(p.Value));

        var runs = SheetComposer.ComposeGroups(manifest.Cells).Where(g => g.Count > 1).ToList();
        r.Derive(id, "ComposeGroups joined-group count", runs.Count, 1);
        if (runs.Count != 1)
        {
            return new FixtureResult(cells, []);
        }
        var run = runs[0];
        r.Derive(id, "ComposeGroups run order", string.Join(",", run.Select(c => c.TileKey)), string.Join(",", keys));

        var comp = AppCompose.Run(manifest, run, key => art[key]);
        r.Derive(id, "columns read from geometry (StudioState.cs:2865)", comp.Columns, f.HandColumns);
        r.Derive(id, "union box (StudioState.cs:2880-2882)", comp.Union, f.HandUnion);
        r.Derive(id, "stitched size", (comp.Stitched.Width, comp.Stitched.Height), f.HandStitchedSize);
        r.Derive(id, "FitInto (w,h,dx,dy)", (comp.Scaled.Width, comp.Scaled.Height, comp.Dx, comp.Dy), f.HandFit);
        var js = AppCompose.BrowserPlacement(comp.Union, comp.Stitched.Width, comp.Stitched.Height);
        r.Derive(id, "interop.js:770-773 placement arithmetic (w,h,dx,dy)", (js.W, js.H, js.Dx, js.Dy), f.HandFit);

        var factor = comp.Stitched.Width == 0 ? 0 : comp.Scaled.Width / comp.Stitched.Width;
        var lead = cellOf[keys[0]];
        var palette = f.Members.Select(m => m.Colour).ToList();
        var placed = new List<(string Key, Box Cell, Box Art)>();
        foreach (var m in f.Members)
        {
            var inStitched = Px.Find(comp.Stitched, m.Colour);
            r.Derive(id, $"{m.Key} in stitched image (box, px)", inStitched,
                (m.HandStitched, m.HandStitched.W * m.HandStitched.H));
            var onSheet = Px.Find(comp.Sheet, m.Colour);
            r.Derive(id, $"{m.Key} on composed sheet (box, px)", onSheet,
                (m.HandComposed, m.HandComposed.W * m.HandComposed.H));
            var c = cellOf[m.Key];
            var inside = Px.CountIn(comp.Sheet, m.Colour, c);
            r.Derive(id, $"{m.Key} own px inside its manifest cell", inside, m.HandOwnInside);
            placed.Add((m.Key, c, onSheet.Box));

            var centrePx = Px.Name(Px.At(comp.Sheet, c.X + c.W / 2, c.Y + c.H / 2), palette);
            r.Info(id,
                $"{m.Key} ({m.Colour.Name}): cell {c} centre {c.Centre} shows {centrePx} | art {onSheet.Box} centre " +
                $"{onSheet.Box.Centre} | {inside}/{onSheet.Count} art px inside cell | cell holds " +
                $"{Px.Histogram(comp.Sheet, c, palette)} | origin rel. lead: manifest ({c.X - lead.X},{c.Y - lead.Y}) " +
                $"vs stitch x{factor} ({inStitched.Box.X * factor},{inStitched.Box.Y * factor}) | all edges, art " +
                $"minus cell: {EdgeDelta.Of(m.Key, c, onSheet.Box)}");
        }

        var edge = f.AlignEdge.ToString().ToLowerInvariant();
        var disp = placed.Select(p => (p.Key,
            Dx: p.Art.X - p.Cell.X,
            De: f.AlignEdge == Edge.Bottom ? p.Art.Bottom - p.Cell.Bottom : p.Art.Y - p.Cell.Y)).ToList();
        var uniform = disp.All(d => d.Dx == disp[0].Dx && d.De == disp[0].De);
        r.Contract($"{id}.pixels", uniform,
            $"each member's composed art sits on its own manifest cell up to ONE run-wide offset, measured at left & " +
            $"{edge} edges ({f.PixelContractSource}). Hand: one shared offset. Observed (dLeft,d{f.AlignEdge}): " +
            string.Join(" ", disp.Select(d => $"{d.Key}({d.Dx:+0;-0;0},{d.De:+0;-0;0})")));
        r.Info(id, EdgeVerdict(f, placed, uniform));

        r.Contract($"{id}.inputs",
            f.Members.All(m => art[m.Key].Pixels.AsSpan().SequenceEqual(before[m.Key])),
            "input member images byte-identical after StitchGrid/FitInto/compose");
        return new FixtureResult(cells, placed);
    }

    /// <summary>INFO-only four-edge verdict for a run. It never changes the selected-edge
    /// <c>.pixels</c> contract. Because R = L + dW and B = T + dH, an axis on which at least one edge
    /// shares one run-wide delta has no per-member displacement; any difference on its other edge is
    /// exactly a footprint/art-size difference. An axis on which NEITHER edge is shared is a
    /// per-member mismatch.</summary>
    private static string EdgeVerdict(JoinFixture f, IReadOnlyList<(string Key, Box Cell, Box Art)> placed, bool selectedHolds)
    {
        var d = placed.Select(p => EdgeDelta.Of(p.Key, p.Cell, p.Art)).ToList();
        bool Shared(Func<EdgeDelta, int> pick) => d.Select(pick).Distinct().Count() == 1;
        bool left = Shared(x => x.L), top = Shared(x => x.T), right = Shared(x => x.R), bottom = Shared(x => x.B);
        var differing = new[] { ("left", left), ("top", top), ("right", right), ("bottom", bottom) }
            .Where(e => !e.Item2).Select(e => e.Item1).ToList();
        var xAnchor = left ? "left" : right ? "right" : null;
        var yAnchor = top ? "top" : bottom ? "bottom" : null;
        var exact = d.All(x => x.IsZero);

        var member = f.Members.ToDictionary(m => m.Key);
        var sized = d.Where(x => x.W != 0 || x.H != 0).Select(x =>
        {
            var m = member[x.Key];
            var note = (x.W != 0 && m.UnitsX > 1 && x.W == -(m.UnitsX - 1) * f.GutterPx) ||
                       (x.H != 0 && m.UnitsY > 1 && x.H == -(m.UnitsY - 1) * f.GutterPx)
                ? " = the Span() gutters whole-unit art does not cover"
                : "";
            return $"{x.Key} size {EdgeDelta.S(x.W)},{EdgeDelta.S(x.H)}{note}";
        }).ToList();

        string verdict;
        if (exact)
        {
            verdict = "EXACT: every member's art box equals its own cell on all four edges.";
        }
        else if (differing.Count == 0)
        {
            verdict = $"UNIFORM RUN-WIDE PADDING: every member differs from its cell by the same edge deltas " +
                      $"(L{EdgeDelta.S(d[0].L)} T{EdgeDelta.S(d[0].T)} R{EdgeDelta.S(d[0].R)} B{EdgeDelta.S(d[0].B)}); " +
                      "a run-level inset/offset, not a per-member mismatch.";
        }
        else if (xAnchor is null || yAnchor is null)
        {
            var axes = string.Join(" and ",
                new[] { xAnchor is null ? "x (left & right)" : null, yAnchor is null ? "y (top & bottom)" : null }
                    .OfType<string>());
            verdict = $"PER-MEMBER MISMATCH on {axes}: neither edge on that axis shares one run-wide delta, so members " +
                      "are displaced differently from their own cells.";
        }
        else
        {
            verdict = $"FOOTPRINT/ART-SIZE DIFFERENCE, no per-member displacement: one run-wide delta holds at the " +
                      $"{xAnchor} and {yAnchor} edges, but {string.Join(" & ", differing)} differ because art size != " +
                      "cell size.";
        }

        var edge = f.AlignEdge.ToString().ToLowerInvariant();
        return $"four-edge verdict (INFO; art minus cell) {string.Join(" ", d)}. {verdict} Footprint/art-size " +
               $"differences: {(sized.Count == 0 ? "none" : string.Join("; ", sized))}. {f.Id}.pixels compared only " +
               $"left & {edge} and {(selectedHolds ? "PASSED" : "FAILED")} there; this verdict does not change it." +
               (selectedHolds && !exact ? " A matching selected-edge check alone does NOT show the whole cell matches art." : "") +
               (sized.Count > 0 ? " Footprint letterboxing is reported, not judged: gutter-vs-padding is a deferred owner decision." : "");
    }
}

/// <summary>Reproduces — without executing it — how StudioState.ComposeActiveGroupPngAsync composes
/// one joined run (StudioState.cs:2858-2883): group from ComposeGroups, column count from the lead
/// band's geometry, StitchGrid, then the art drawn into the run's union box. The browser draw
/// (interop.js:770-773, aspect-true, centred, smoothing off) is stood in for by SheetComposer.FitInto;
/// <see cref="BrowserPlacement"/> transcribes the JS arithmetic so each fixture checks the two agree.
/// Cutout matte and InsetIntoMatte are not modelled: these fixtures are TileKind.Full.</summary>
static class AppCompose
{
    public sealed record Result(RgbaImage Stitched, int Columns, Box Union, RgbaImage Scaled, int Dx, int Dy, RgbaImage Sheet);

    public static Result Run(SheetManifest manifest, IReadOnlyList<SheetCell> run, Func<string, RgbaImage> art)
    {
        var (cols, union) = LeadGeometry(run.Select(Box.Of).ToList());
        var stitched = SheetComposer.StitchGrid(run.Select(c => art(c.TileKey)).ToList(), cols);
        var (scaled, dx, dy) = SheetComposer.FitInto(stitched, union.W, union.H);
        var sheet = Px.Solid(manifest.CanvasWidth, manifest.CanvasHeight, Px.Bg);
        // RgbaImage.Paste copies bytes (no alpha blend): stitched padding arrives as alpha 0,
        // where the browser would show whatever is under it. Geometry is unaffected.
        sheet.Paste(scaled, union.X + dx, union.Y + dy);
        return new Result(stitched, cols, union, scaled, dx, dy, sheet);
    }

    /// <summary>StudioState.cs:2865 and :2880-2882 as arithmetic on boxes (lead first): columns = members
    /// sharing the lead's Y; union origin = the lead's (X,Y), extent to the furthest right/bottom. One
    /// transcription shared by <see cref="Run"/> and the hypothetical naive-bottom-align risk check.</summary>
    public static (int Columns, Box Union) LeadGeometry(IReadOnlyList<Box> run)
    {
        var lead = run[0];
        return (run.Count(b => b.Y == lead.Y),
                new Box(lead.X, lead.Y, run.Max(b => b.Right) - lead.X, run.Max(b => b.Bottom) - lead.Y));
    }

    /// <summary>interop.js:770-773 as arithmetic. JS Math.round rounds halves up, which
    /// Math.Floor(v + 0.5) matches for the non-negative values here.</summary>
    public static (int Dx, int Dy, int W, int H) BrowserPlacement(Box cell, int srcW, int srcH)
    {
        var scale = Math.Min((double)cell.W / srcW, (double)cell.H / srcH);
        var dw = Math.Max(1, (int)Math.Floor(srcW * scale + 0.5));
        var dh = Math.Max(1, (int)Math.Floor(srcH * scale + 0.5));
        return ((cell.W - dw) >> 1, (cell.H - dh) >> 1, dw, dh);
    }
}

// ---------------------------------------------------------------------------------------------
// Case 3: PackComposer lookup contract (not app end-to-end).
// ---------------------------------------------------------------------------------------------

static class PackCase
{
    private const int Scale = 2;

    // Fixture: SheetLayout 8x4 of two 4x4 cells, packed at scale 2 -> 16x8 canvas.
    //   TargetOf(0,2) = (0,0,8,8); TargetOf(1,2) = (1*4*2, 0, 8, 8) = (8,0,8,8).
    //   cell0: redraw, 8x8, pixel (x,y) = (250, 5+20x, 5+20y, 255) -> exact size, copied as-is.
    //   cell1: original, 4x4, pixel (x,y) = (10+40x, 10+40y, 200, 255) -> 8%4==0 both ways, factor 2
    //   both ways -> ScaleNearest(2) (PackComposer.cs:65-69): sheet (8+X, Y) = original(X/2, Y/2).
    //   Placements mirror StardewGame.PlanPack (StardewGame.cs:196-209): Redraw if redrawn, else Original.
    public static void Run(Report r)
    {
        const string id = "C3";
        r.Section(id, "PackComposer lookup contract: synthetic 2-cell sheet (cell0 redraw, cell1 original), scale 2. " +
                      "Reproduces the app's lookup PATTERN; StudioState is NOT executed.");

        var layout = new SheetLayout("Synthetic/TwoCell", Width: 8, Height: 4, CellWidth: 4, CellHeight: 4, Columns: 2);
        r.Derive(id, "layout cell count", layout.CellCount, 2);
        var target0 = layout.TargetOf(0, Scale);
        var target1 = layout.TargetOf(1, Scale);
        r.Derive(id, "TargetOf(0, 2)", target0, new PackRect(0, 0, 8, 8));
        r.Derive(id, "TargetOf(1, 2)", target1, new PackRect(8, 0, 8, 8));
        var entry = new PackEntry("Synthetic/TwoCell.png",
        [
            new PackPlacement("cell0", PackTransform.None, target0, PackSource.Redraw),
            new PackPlacement("cell1", PackTransform.None, target1, PackSource.Original),
        ], new PackSize(layout.Width * Scale, layout.Height * Scale));

        var redraw = Px.Pattern(8, 8, (x, y) => (250, (byte)(5 + 20 * x), (byte)(5 + 20 * y)));
        var original = Px.Pattern(4, 4, (x, y) => ((byte)(10 + 40 * x), (byte)(10 + 40 * y), 200));
        var redrawBefore = Px.Snapshot(redraw);
        var originalBefore = Px.Snapshot(original);
        var redraws = new Dictionary<string, RgbaImage> { ["cell0"] = redraw };
        var archive = new Dictionary<string, RgbaImage> { ["cell1"] = original };

        // (a) A correct, decoding lookup: same semantics as StudioState.GetOriginal
        // (StudioState.cs:1702-1711) — cache hit, else decode a fresh image and cache it.
        var lazyCache = new Dictionary<string, RgbaImage>();
        var decodes = 0;
        RgbaImage? Decoding(string key, PackSource source)
        {
            if (source != PackSource.Original)
            {
                return redraws.GetValueOrDefault(key);
            }
            if (lazyCache.TryGetValue(key, out var hit))
            {
                return hit;
            }
            if (!archive.TryGetValue(key, out var stored))
            {
                return null;
            }
            decodes++;
            var fresh = Px.Clone(stored);
            lazyCache[key] = fresh;
            return fresh;
        }
        var good = PackComposer.Compose(entry, Decoding, DarkParams.Default);
        var goodScore = Score(good, originalAvailable: true);
        r.Derive(id, "decoding lookup: decode calls", decodes, 1);
        r.Contract($"{id}.decode", goodScore == (128, 64, 64, 0),
            "a PackSource.Original placement is filled with the original, nearest-neighbour x2, beside the exact " +
            "redraw (PackPlan.cs:66-71, PackComposer.cs:51-71). Hand: 128/128 px exact (64 redraw + 64 NN), 0 " +
            $"transparent. Observed: {goodScore.Match}/128 ({goodScore.Left} redraw, {goodScore.Right} NN), " +
            $"{goodScore.RightTransparent} transparent{(good is null ? ", result null" : "")}");

        // (b) Cache-only lookup — the shape at StudioState.cs:246-249 — over the cache a restored
        // complete workspace leaves: StudioState.cs:1626-1636 returns before the decode loop at
        // :1662-1667, so originals decode lazily and only for keys something has displayed.
        var coldCache = new Dictionary<string, RgbaImage>();
        RgbaImage? CacheOnlyCold(string key, PackSource source) =>
            source == PackSource.Original ? coldCache.GetValueOrDefault(key) : redraws.GetValueOrDefault(key);
        var cold = PackComposer.Compose(entry, CacheOnlyCold, DarkParams.Default);
        var coldScore = Score(cold, originalAvailable: false);
        r.Derive(id, "cache-only cold lookup vs hand (left redraw, right 64 transparent)", coldScore, (128, 64, 64, 64));
        r.Info(id,
            "INTEGRATION RISK, source-traced; pattern reproduced, StudioState NOT executed, NOT browser-tested: a " +
            $"cache-only Original lookup on a cold cache gives a {(cold is null ? "null result" : "non-null 16x8 sheet")} " +
            $"whose right half is {coldScore.RightTransparent}/64 px transparent (0,0,0,0) and left half " +
            $"{coldScore.Left}/64 redraw. PackAsync writes any non-null result (StudioState.cs:251-258), so the packed " +
            "sheet would carry a transparent hole where PackPlan.cs:66-70 promises the upscaled original. Unknown: " +
            "any UI path that already called GetOriginal for that key warms the cache, so how many keys are cold at " +
            "pack time in a real restored session is not observed here. Separately, a guarded local source fix to " +
            "StudioState's cold-original Pack lookup exists in the working tree; it is NOT compiled, NOT browser-tested " +
            "and NOT executed here. This case still reproduces the pre-fix pattern; StudioState line numbers cited " +
            "may not match the edited file.");

        // (c) Control: the same cache-only lookup once the cache is warm (as after the decode loop).
        var warmCache = new Dictionary<string, RgbaImage> { ["cell1"] = Px.Clone(original) };
        RgbaImage? CacheOnlyWarm(string key, PackSource source) =>
            source == PackSource.Original ? warmCache.GetValueOrDefault(key) : redraws.GetValueOrDefault(key);
        var warm = PackComposer.Compose(entry, CacheOnlyWarm, DarkParams.Default);
        r.Contract($"{id}.warm",
            warm is not null && good is not null && warm.Pixels.AsSpan().SequenceEqual(good.Pixels),
            "control: the cache-only lookup with the original already cached is byte-identical to the decoding lookup");

        // (d) Control: no art at all -> null, i.e. not written (PackComposer.cs:35-37, StudioState.cs:251-253).
        var none = PackComposer.Compose(entry, (_, _) => null, DarkParams.Default);
        r.Contract($"{id}.empty", none is null, "a sheet whose every placement lacks art stays null (PackComposer.cs:35-37)");

        r.Contract($"{id}.inputs",
            redraw.Pixels.AsSpan().SequenceEqual(redrawBefore) &&
            original.Pixels.AsSpan().SequenceEqual(originalBefore) &&
            lazyCache.TryGetValue("cell1", out var decodedCopy) && decodedCopy.Pixels.AsSpan().SequenceEqual(originalBefore) &&
            warmCache["cell1"].Pixels.AsSpan().SequenceEqual(originalBefore),
            "input images (redraw, archive original, decoded and warm-cached copies) byte-identical after composing");

        r.Info(id,
            "for contrast, source reading only: the Pack CLI's lookup reads originals/ from disk on every call " +
            "(src/TextureStudio.Pack/Program.cs:52-54, 75-78), so the cold-cache pattern is specific to the app path.");
    }

    /// <summary>Pixel-by-pixel comparison against the closed-form hand expectation — independent
    /// of RgbaImage.ScaleNearest. Returns -1s when the sheet is missing or the wrong size.</summary>
    private static (int Match, int Left, int Right, int RightTransparent) Score(RgbaImage? sheet, bool originalAvailable)
    {
        if (sheet is null || sheet.Width != 16 || sheet.Height != 8)
        {
            return (-1, -1, -1, -1);
        }
        int left = 0, right = 0, transparent = 0;
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var actual = Px.At(sheet, x, y);
                var hand = Hand(x, y, originalAvailable);
                if (actual == hand)
                {
                    if (x < 8) { left++; } else { right++; }
                }
                if (x >= 8 && actual.A == 0)
                {
                    transparent++;
                }
            }
        }
        return (left + right, left, right, transparent);

        static (byte R, byte G, byte B, byte A) Hand(int x, int y, bool originalAvailable) =>
            x < 8 ? ((byte)250, (byte)(5 + 20 * x), (byte)(5 + 20 * y), (byte)255)
            : originalAvailable ? ((byte)(10 + 40 * ((x - 8) / 2)), (byte)(10 + 40 * (y / 2)), (byte)200, (byte)255)
            : ((byte)0, (byte)0, (byte)0, (byte)0);
    }
}

// ---------------------------------------------------------------------------------------------
// Small helpers.
// ---------------------------------------------------------------------------------------------

readonly record struct Rgb(byte R, byte G, byte B, string Name);

/// <summary>A half-open pixel rectangle: x in [X, Right), y in [Y, Bottom).</summary>
readonly record struct Box(int X, int Y, int W, int H)
{
    public static readonly Box None = new(0, 0, 0, 0);
    public int Right => X + W;
    public int Bottom => Y + H;
    public string Centre => $"({X + W / 2.0:0.#},{Y + H / 2.0:0.#})";
    public static Box Of(SheetCell c) => new(c.X, c.Y, c.W, c.H);
    public static int Overlap(Box a, Box b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) *
        Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));
    public override string ToString() => $"({X},{Y} {W}x{H})";
}

/// <summary>All four edge differences and the size difference, art box minus cell box.</summary>
readonly record struct EdgeDelta(string Key, int L, int T, int R, int B, int W, int H)
{
    public static EdgeDelta Of(string key, Box cell, Box art) =>
        new(key, art.X - cell.X, art.Y - cell.Y, art.Right - cell.Right, art.Bottom - cell.Bottom,
            art.W - cell.W, art.H - cell.H);
    public bool IsZero => L == 0 && T == 0 && R == 0 && B == 0 && W == 0 && H == 0;
    public static string S(int v) => v.ToString("+0;-0;0");
    public override string ToString() => $"{Key}(L{S(L)} T{S(T)} R{S(R)} B{S(B)}; size {S(W)},{S(H)})";
}

static class Px
{
    public static readonly Rgb Red = new(200, 0, 0, "red");
    public static readonly Rgb Green = new(0, 200, 0, "green");
    public static readonly Rgb Blue = new(0, 0, 200, "blue");
    public static readonly Rgb Yellow = new(200, 200, 0, "yellow");
    public static readonly Rgb Bg = new(SheetComposer.BgLevel, SheetComposer.BgLevel, SheetComposer.BgLevel, "bg");

    public static RgbaImage Solid(int w, int h, Rgb c)
    {
        var img = new RgbaImage(w, h);
        img.Fill(c.R, c.G, c.B);
        return img;
    }

    public static RgbaImage Pattern(int w, int h, Func<int, int, (byte R, byte G, byte B)> at)
    {
        var img = new RgbaImage(w, h);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (rr, gg, bb) = at(x, y);
                var o = img.Offset(x, y);
                img.Pixels[o] = rr; img.Pixels[o + 1] = gg; img.Pixels[o + 2] = bb; img.Pixels[o + 3] = 255;
            }
        }
        return img;
    }

    public static RgbaImage Clone(RgbaImage img) => new(img.Width, img.Height, (byte[])img.Pixels.Clone());

    public static byte[] Snapshot(RgbaImage img) => (byte[])img.Pixels.Clone();

    public static (byte R, byte G, byte B, byte A) At(RgbaImage img, int x, int y)
    {
        var o = img.Offset(x, y);
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2], img.Pixels[o + 3]);
    }

    private static bool Is((byte R, byte G, byte B, byte A) p, Rgb c) =>
        p.A == 255 && p.R == c.R && p.G == c.G && p.B == c.B;

    /// <summary>Bounding box of every opaque pixel of <paramref name="c"/> and how many there are,
    /// so a solid rectangle (count == W*H) is distinguishable from scattered pixels.</summary>
    public static (Box Box, int Count) Find(RgbaImage img, Rgb c)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, n = 0;
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (!Is(At(img, x, y), c))
                {
                    continue;
                }
                n++;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        }
        return n == 0 ? (Box.None, 0) : (new Box(minX, minY, maxX - minX + 1, maxY - minY + 1), n);
    }

    public static int CountIn(RgbaImage img, Rgb c, Box region)
    {
        var n = 0;
        for (var y = Math.Max(0, region.Y); y < Math.Min(img.Height, region.Bottom); y++)
        {
            for (var x = Math.Max(0, region.X); x < Math.Min(img.Width, region.Right); x++)
            {
                if (Is(At(img, x, y), c))
                {
                    n++;
                }
            }
        }
        return n;
    }

    public static string Name((byte R, byte G, byte B, byte A) p, IReadOnlyList<Rgb> palette)
    {
        if (p.A == 0)
        {
            return "transparent";
        }
        foreach (var c in palette.Append(Bg))
        {
            if (Is(p, c))
            {
                return c.Name;
            }
        }
        return "other";
    }

    public static string Histogram(RgbaImage img, Box region, IReadOnlyList<Rgb> palette)
    {
        var counts = new Dictionary<string, int>();
        for (var y = Math.Max(0, region.Y); y < Math.Min(img.Height, region.Bottom); y++)
        {
            for (var x = Math.Max(0, region.X); x < Math.Min(img.Width, region.Right); x++)
            {
                var name = Name(At(img, x, y), palette);
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
        }
        return string.Join(" + ", counts.Select(kv => $"{kv.Value} {kv.Key}"));
    }
}

sealed class Report
{
    private int _pass, _fail, _info, _derivChecked, _deriv;
    private readonly List<string> _failed = [];

    public void Section(string id, string title)
    {
        Console.WriteLine();
        Console.WriteLine($"== {id}: {title}");
    }

    public void Contract(string id, bool holds, string text)
    {
        if (holds)
        {
            _pass++;
            Line("PASS", id, text);
        }
        else
        {
            _fail++;
            _failed.Add(id);
            Line("FAIL", id, text);
        }
    }

    public void Info(string id, string text)
    {
        _info++;
        Line("INFO", id, text);
    }

    /// <summary>A current-source prediction about disputed geometry: reported, never asserted.</summary>
    public void Predict<T>(string id, string what, T observed, T predicted) =>
        Info(id, EqualityComparer<T>.Default.Equals(observed, predicted)
            ? $"{what} observed (matches current-source hand prediction): {observed}"
            : $"{what}: hand prediction {predicted}; OBSERVED {observed}. Source changed since derivation: " +
              "re-derive this case before trusting it.");

    /// <summary>A hand-derived intermediate the illustration depends on. Silent when it agrees.</summary>
    public void Derive<T>(string id, string what, T observed, T hand)
    {
        _derivChecked++;
        if (!EqualityComparer<T>.Default.Equals(observed, hand))
        {
            _deriv++;
            Line("DERIV", id, $"{what}: hand-derived {hand}, linked code gave {observed}");
        }
    }

    public int Finish()
    {
        Console.WriteLine();
        Console.WriteLine($"Summary: PASS {_pass}, FAIL {_fail}, INFO {_info}; hand-derived intermediates checked " +
                          $"{_derivChecked}, disagreeing {_deriv}.");
        if (_deriv > 0)
        {
            Console.WriteLine("Exit 2: the harness's own hand arithmetic disagrees with the linked code. Treat every " +
                              "PASS/FAIL above as unconfirmed until the derivation is re-checked.");
            return 2;
        }
        if (_fail > 0)
        {
            Console.WriteLine($"Exit 1: documented-contract mismatch in {string.Join(", ", _failed)}. Diagnostic only; " +
                              "nothing was fixed. Limited linked-source evidence, not app validation.");
            return 1;
        }
        Console.WriteLine("Exit 0: every documented contract checked held for these synthetic fixtures " +
                          "(limited linked-source evidence, not app validation).");
        return 0;
    }

    private static void Line(string tag, string id, string text) => Console.WriteLine($"[{tag}] {id}: {text}");
}
