// PlacementContractCheck: a bounded, deterministic, synthetic contract harness for
// SpriteFootprint.ApplyPlacement, compiled against LINKED copies of SpriteFootprint.cs and
// RgbaImage.cs. Evidence scope and limits are in README.md.
//
// The expected images are derived here by FORWARD-mapping every source pixel through the
// documented transform (translate by whole pixels, then rotate by quarter turns about the
// placed rect's centre, CSS-clockwise) in doubled-integer coordinates. Production uses an
// INVERSE map with floating-point trig and bilinear sampling. No production routine is
// used as an oracle, and every case also carries hand-written marker landings and a
// hand-written covered rectangle that the oracle must reproduce before production is
// consulted at all.
//
// Regression role: the same Program.cs is meant to exit 0 against the repaired
// SpriteFootprint.cs (exact 0/±1 coefficients for whole multiples of 90°) and non-zero
// against the baseline source (I02 is now a strict byte expectation; the lattice rotations
// still report one-below pixels as FINDINGs). See README.md.
//
// Scaled cases (D01-D09, U01-U10) and the O01 oracle cross-check were added later. They use
// a separate exact rational BACK-map (no doubles, no trig, no production code) and claim
// only what that scale's arithmetic makes exact or bounded. They were measured natively in
// the 73-check run of 2026-11-08 UTC (README).
//
// U11 and D10 were added AFTER that run. They pin interior bilinear bytes on a single-pixel
// opaque fixture (Q4x4) with hand-derived integer weights: (9a+3b+3c+d)/16 on the x2
// translation path, and four-source-pixel averages on the x1/2 rotated path. Measured natively
// in the 75-check run (repaired source: PASS 73, INFO 2, exit 0) and in two disposable
// sampling mutations (README "75-check native run").

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using TextureStudio.Core.Imaging;

namespace PlacementContractCheck;

/// <summary>One straight-alpha RGBA8 pixel, used only by the harness's own oracle.</summary>
internal readonly record struct Rgba(byte R, byte G, byte B, byte A)
{
    public bool IsClear => R == 0 && G == 0 && B == 0 && A == 0;

    /// <summary>Every channel within one unit of the other.</summary>
    public static bool Close(Rgba a, Rgba b) =>
        Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 &&
        Math.Abs(a.B - b.B) <= 1 && Math.Abs(a.A - b.A) <= 1;

    public override string ToString() => $"({R},{G},{B},{A})";
}

internal sealed record Marker(string Name, int X, int Y, Rgba Color);

/// <summary>A synthetic canvas: an opaque background with single-pixel coloured markers.
/// The background is opaque on purpose, so "covered by the moved image" and "uncovered,
/// must be transparent" are distinguishable in the output.</summary>
internal sealed class Fixture
{
    public Fixture(string name, int width, int height, Rgba background, params Marker[] markers)
    {
        Name = name;
        W = width;
        H = height;
        Background = background;
        Markers = markers;

        var colours = new List<(string Name, Rgba Color)> { ("background", background) };
        foreach (var m in markers)
        {
            if (m.Name.Length != 1 || !char.IsUpper(m.Name[0]))
            {
                throw new ArgumentException($"{name}: marker names are single capitals (grid legend)");
            }
            if (m.X < 0 || m.Y < 0 || m.X >= width || m.Y >= height)
            {
                throw new ArgumentException($"{name}: marker {m.Name} lies outside the canvas");
            }
            if (markers.Count(o => o.X == m.X && o.Y == m.Y) != 1)
            {
                throw new ArgumentException($"{name}: two markers share ({m.X},{m.Y})");
            }
            if (markers.Count(o => o.Name == m.Name) != 1)
            {
                throw new ArgumentException($"{name}: duplicate marker name {m.Name}");
            }
            colours.Add((m.Name, m.Color));
        }
        // Colours must be pairwise more than one unit apart, so a one-unit truncation can
        // never make one marker read as another.
        for (var i = 0; i < colours.Count; i++)
        {
            for (var j = i + 1; j < colours.Count; j++)
            {
                if (Rgba.Close(colours[i].Color, colours[j].Color))
                {
                    throw new ArgumentException(
                        $"{name}: colours of {colours[i].Name} and {colours[j].Name} are too close");
                }
            }
        }
    }

    public string Name { get; }
    public int W { get; }
    public int H { get; }
    public Rgba Background { get; }
    public IReadOnlyList<Marker> Markers { get; }

    public Rgba ColorAt(int x, int y)
    {
        foreach (var m in Markers)
        {
            if (m.X == x && m.Y == y)
            {
                return m.Color;
            }
        }
        return Background;
    }

    public Marker? MarkerAt(int x, int y) => Markers.FirstOrDefault(m => m.X == x && m.Y == y);

    /// <summary>A fresh production image holding this fixture. Bytes are written directly,
    /// not through RgbaImage helpers.</summary>
    public RgbaImage Build()
    {
        var img = new RgbaImage(W, H);
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var c = ColorAt(x, y);
                var o = (y * W + x) * 4;
                img.Pixels[o] = c.R;
                img.Pixels[o + 1] = c.G;
                img.Pixels[o + 2] = c.B;
                img.Pixels[o + 3] = c.A;
            }
        }
        return img;
    }
}

/// <summary>Inclusive pixel rectangle.</summary>
internal readonly record struct Rect(int X0, int Y0, int X1, int Y1)
{
    public bool Contains(int x, int y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;

    public override string ToString() => $"x {X0}..{X1}, y {Y0}..{Y1}";
}

/// <summary>One lattice-exact case: integer pixel offsets and a whole number of quarter
/// turns. <paramref name="Covered"/> and <paramref name="Lands"/> are written by hand.</summary>
internal sealed record Case(
    string Id,
    string Title,
    Fixture Fixture,
    int Dx,
    int Dy,
    double Degrees,
    Rect? Covered,
    IReadOnlyDictionary<string, (int X, int Y)?> Lands,
    bool UseIdentityConstant = false)
{
    public bool IsRotation => Degrees != 0;
}

/// <summary>The forward-mapped expectation for one case.</summary>
internal sealed class Oracle
{
    public Oracle(int w, int h)
    {
        Expected = new Rgba[w * h];
        Covered = new bool[w * h];
        Source = new Nullable<(int X, int Y)>[w * h];
    }

    public Rgba[] Expected { get; }
    public bool[] Covered { get; }
    public (int X, int Y)?[] Source { get; }
    public Dictionary<string, (int X, int Y)?> Lands { get; } = new(StringComparer.Ordinal);
    public bool Lattice { get; set; } = true;
}

internal enum Verdict
{
    Pass,
    Finding,
    Fail,
    Info,
}

internal sealed class Report
{
    private readonly Dictionary<Verdict, int> _counts = new()
    {
        [Verdict.Pass] = 0,
        [Verdict.Finding] = 0,
        [Verdict.Fail] = 0,
        [Verdict.Info] = 0,
    };

    public int this[Verdict v] => _counts[v];

    public int Total => _counts.Values.Sum();

    public void Emit(Verdict verdict, string id, string title, IEnumerable<string> lines)
    {
        _counts[verdict]++;
        Console.WriteLine($"[{verdict.ToString().ToUpperInvariant()}] {id} {title}");
        foreach (var line in lines)
        {
            Console.WriteLine("    " + line);
        }
        Console.WriteLine();
    }
}

/// <summary>A source for the scaled cases: a grid of logical cells, each drawn as a
/// Block x Block square of one colour, so a scaled image still has whole-colour regions to
/// assert. Cells use a shared legend: capitals are colours, 'g' is grey filler, '.' is clear.
/// The second constructor is a read-only view of an existing single-pixel fixture (Block 1).</summary>
internal sealed class BlockFixture
{
    private readonly Func<int, int, Rgba> _colorAt;

    public BlockFixture(string name, int block, IReadOnlyDictionary<char, Rgba> legend, params string[] rows)
    {
        var cells = rows.Select(r => r.Replace(" ", "", StringComparison.Ordinal)).ToArray();
        if (block < 1 || cells.Length == 0 || cells[0].Length == 0 || cells.Any(r => r.Length != cells[0].Length))
        {
            throw new ArgumentException($"{name}: rows must be non-empty and equally long");
        }
        var used = cells.SelectMany(r => r).Distinct().ToList();
        foreach (var ch in used)
        {
            if (!(char.IsUpper(ch) || ch == 'g' || ch == '.') || !legend.ContainsKey(ch))
            {
                throw new ArgumentException($"{name}: cell '{ch}' is not a legend colour");
            }
        }
        // Same separation rule as Fixture: no two colours within one unit on every channel.
        for (var i = 0; i < used.Count; i++)
        {
            for (var j = i + 1; j < used.Count; j++)
            {
                if (Rgba.Close(legend[used[i]], legend[used[j]]))
                {
                    throw new ArgumentException($"{name}: colours of {used[i]} and {used[j]} are too close");
                }
            }
        }
        Name = name;
        Block = block;
        W = cells[0].Length * block;
        H = cells.Length * block;
        Legend = legend;
        _colorAt = (x, y) => legend[cells[y / block][x / block]];
    }

    public BlockFixture(Fixture f)
    {
        Name = f.Name;
        Block = 1;
        W = f.W;
        H = f.H;
        Legend = new Dictionary<char, Rgba>();
        _colorAt = f.ColorAt;
    }

    public string Name { get; }
    public int Block { get; }
    public int W { get; }
    public int H { get; }
    public IReadOnlyDictionary<char, Rgba> Legend { get; }

    public Rgba ColorAt(int x, int y) => _colorAt(x, y);

    public bool HasClearPixel =>
        Enumerable.Range(0, H).Any(y => Enumerable.Range(0, W).Any(x => ColorAt(x, y).A == 0));

    /// <summary>A fresh production image; bytes written directly, as in Fixture.Build.</summary>
    public RgbaImage Build()
    {
        var img = new RgbaImage(W, H);
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var c = ColorAt(x, y);
                var o = (y * W + x) * 4;
                img.Pixels[o] = c.R;
                img.Pixels[o + 1] = c.G;
                img.Pixels[o + 2] = c.B;
                img.Pixels[o + 3] = c.A;
            }
        }
        return img;
    }
}

/// <summary>Which pixel values a scaled case may claim, by how exact production's arithmetic
/// is known to be for that scale and path.</summary>
internal enum ValuePolicy
{
    /// <summary>k a power of two: exact on uniform supports, bounded on mixed ones.</summary>
    Dyadic,
    /// <summary>k = 1/3 on the translation path: box ratio exactly 3, uniform supports exact.</summary>
    ThirdBox,
    /// <summary>k = 3 on the rotated path: exact only where s is a source pixel centre.</summary>
    CentreHits,
    /// <summary>No value claims: coverage, alpha &gt; 0 and clear only.</summary>
    GeometryOnly,
}

/// <summary>What one canvas pixel is held to in a scaled case.</summary>
internal enum Expect
{
    Clear,     // uncovered: exactly (0,0,0,0)
    Exact,     // uniform support, exact arithmetic: that colour byte-for-byte
    Bounded,   // mixed support, dyadic k: alpha (and RGB if alphas agree) within the support's range
    Edge,      // support pokes outside the source: alpha > 0 only
    Positive,  // covered, value not claimed (inexact arithmetic): alpha > 0 only
    Unchecked, // edge or mixed pixel on a fixture with clear pixels: not asserted
}

internal readonly record struct Tally(int Exact, int Bounded, int Edge, int Positive, int Unchecked, int Clear);

/// <summary>One scaled case: scale k = Kn/Kd, whole-pixel offset, whole quarter turns.
/// <paramref name="Covered"/>, <paramref name="Exact"/> and <paramref name="Hand"/> are written
/// by hand and must match the back-map oracle before production is called.</summary>
internal sealed record ScaledCase(
    string Id,
    BlockFixture Fixture,
    int Kn,
    int Kd,
    double Degrees,
    int Dx,
    int Dy,
    ValuePolicy Values,
    Rect Covered,
    (char Cell, Rect Area)[] Exact,
    Tally Hand)
{
    public bool IsRotation => Degrees != 0;

    public string ScaleText => Kd == 1 ? $"x{Kn}" : $"x{Kn}/{Kd}";
}

/// <summary>The back-map expectation for one scaled case.</summary>
internal sealed class ScaledOracle
{
    public ScaledOracle(int n)
    {
        Kind = new Expect[n];
        Value = new Rgba[n];
        Support = new List<Rgba>?[n];
    }

    public Expect[] Kind { get; }
    public Rgba[] Value { get; }
    public List<Rgba>?[] Support { get; }
    public List<string> Problems { get; } = new();
}

internal static class Program
{
    private const int DetailLimit = 12;

    private static readonly (int X, int Y)? Off = null;

    private static (int X, int Y)? At(int x, int y) => (x, y);

    private static IReadOnlyDictionary<string, (int X, int Y)?> Lands(
        params (string Name, (int X, int Y)? Spot)[] items)
    {
        var d = new Dictionary<string, (int X, int Y)?>(StringComparer.Ordinal);
        foreach (var (name, spot) in items)
        {
            d.Add(name, spot);
        }
        return d;
    }

    public static int Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        var red = new Rgba(220, 30, 40, 255);
        var green = new Rgba(30, 200, 60, 255);
        var blue = new Rgba(40, 60, 230, 255);
        var yellow = new Rgba(240, 220, 30, 255);
        var orange = new Rgba(250, 140, 20, 255);
        var white = new Rgba(250, 250, 250, 255);
        var halfMagenta = new Rgba(200, 40, 200, 128); // translucent: alpha must survive verbatim
        var faintCyan = new Rgba(30, 200, 210, 100);   // translucent: alpha must survive verbatim

        // A: 7x5, odd x odd. Centre pixel (3,2) holds the translucent marker, so it is the
        // fixed point of every quarter turn about an unshifted rect.
        var a = new Fixture("A7x5", 7, 5, new Rgba(90, 90, 90, 255),
            new Marker("R", 0, 0, red),
            new Marker("G", 5, 1, green),
            new Marker("M", 3, 2, halfMagenta),
            new Marker("B", 2, 3, blue),
            new Marker("Y", 4, 4, yellow));

        // B: 9x7, odd x odd, markers on every edge and the translucent one at centre (4,3).
        var b = new Fixture("B9x7", 9, 7, new Rgba(70, 80, 100, 255),
            new Marker("R", 1, 0, red),
            new Marker("G", 8, 1, green),
            new Marker("O", 2, 2, orange),
            new Marker("C", 4, 3, faintCyan),
            new Marker("B", 0, 5, blue),
            new Marker("W", 6, 6, white));

        // C: 8x5, even x odd. 180 degrees stays on the pixel lattice; 90 degrees does not.
        // Rows 0 and 4 are plain background so the 90-degree fringe probe (I02) samples
        // only background against the transparent outside.
        var c = new Fixture("C8x5", 8, 5, new Rgba(90, 90, 90, 255),
            new Marker("R", 1, 1, red),
            new Marker("G", 6, 2, green),
            new Marker("B", 3, 3, blue));

        // D: 6x4, even x even and non-square. Quarter turns stay on the lattice because
        // W - H is even; two translucent markers ride through every turn.
        var d = new Fixture("D6x4", 6, 4, new Rgba(110, 90, 70, 255),
            new Marker("R", 0, 0, red),
            new Marker("G", 5, 0, green),
            new Marker("M", 3, 1, halfMagenta),
            new Marker("Y", 2, 2, yellow),
            new Marker("C", 4, 2, faintCyan),
            new Marker("B", 1, 3, blue));

        // E: 5x3, odd x odd, on a TRANSPARENT background (a sprite on clear, the real use).
        // H is fully transparent but carries RGB, T is alpha 1: an exact turn must move
        // straight-alpha bytes verbatim, hidden RGB included.
        var hidden = new Rgba(200, 100, 50, 0);
        var trace = new Rgba(60, 120, 180, 1);
        var e = new Fixture("E5x3", 5, 3, new Rgba(0, 0, 0, 0),
            new Marker("R", 0, 0, red),
            new Marker("H", 4, 0, hidden),
            new Marker("M", 2, 1, halfMagenta),
            new Marker("T", 1, 2, trace),
            new Marker("O", 3, 2, orange));

        var allOffA = Lands(("R", Off), ("G", Off), ("M", Off), ("B", Off), ("Y", Off));
        var allOffB = Lands(("R", Off), ("G", Off), ("O", Off), ("C", Off), ("B", Off), ("W", Off));

        var cases = new List<Case>
        {
            // ---- Integer translation, scale 1, rotation 0: must be byte-exact ----
            new("T01", "A7x5 identity (SpritePlacement.Identity)", a, 0, 0, 0, new Rect(0, 0, 6, 4),
                Lands(("R", At(0, 0)), ("G", At(5, 1)), ("M", At(3, 2)), ("B", At(2, 3)), ("Y", At(4, 4))),
                UseIdentityConstant: true),
            new("T02", "A7x5 translate +2,+1", a, 2, 1, 0, new Rect(2, 1, 6, 4),
                Lands(("R", At(2, 1)), ("G", Off), ("M", At(5, 3)), ("B", At(4, 4)), ("Y", Off))),
            new("T03", "A7x5 translate -3,-2", a, -3, -2, 0, new Rect(0, 0, 3, 2),
                Lands(("R", Off), ("G", Off), ("M", At(0, 0)), ("B", Off), ("Y", At(1, 2)))),
            new("T04", "A7x5 clip at left edge (-4,0)", a, -4, 0, 0, new Rect(0, 0, 2, 4),
                Lands(("R", Off), ("G", At(1, 1)), ("M", Off), ("B", Off), ("Y", At(0, 4)))),
            new("T05", "A7x5 clip at right edge (+5,0)", a, 5, 0, 0, new Rect(5, 0, 6, 4),
                Lands(("R", At(5, 0)), ("G", Off), ("M", Off), ("B", Off), ("Y", Off))),
            new("T06", "A7x5 clip at top edge (0,-3)", a, 0, -3, 0, new Rect(0, 0, 6, 1),
                Lands(("R", Off), ("G", Off), ("M", Off), ("B", At(2, 0)), ("Y", At(4, 1)))),
            new("T07", "A7x5 clip at bottom edge (0,+3)", a, 0, 3, 0, new Rect(0, 3, 6, 4),
                Lands(("R", At(0, 3)), ("G", At(5, 4)), ("M", Off), ("B", Off), ("Y", Off))),
            new("T08", "A7x5 one-column sliver (+6,0)", a, 6, 0, 0, new Rect(6, 0, 6, 4),
                Lands(("R", At(6, 0)), ("G", Off), ("M", Off), ("B", Off), ("Y", Off))),
            new("T09", "A7x5 fully off-canvas, exactly one width right (+7,0)", a, 7, 0, 0, null, allOffA),
            new("T10", "A7x5 fully off-canvas, exactly one height up (0,-5)", a, 0, -5, 0, null, allOffA),

            new("T11", "B9x7 translate +1,+3", b, 1, 3, 0, new Rect(1, 3, 8, 6),
                Lands(("R", At(2, 3)), ("G", Off), ("O", At(3, 5)), ("C", At(5, 6)), ("B", Off), ("W", Off))),
            new("T12", "B9x7 translate -2,-1", b, -2, -1, 0, new Rect(0, 0, 6, 5),
                Lands(("R", Off), ("G", At(6, 0)), ("O", At(0, 1)), ("C", At(2, 2)), ("B", Off), ("W", At(4, 5)))),
            new("T13", "B9x7 translate mixed signs +3,-2", b, 3, -2, 0, new Rect(3, 0, 8, 4),
                Lands(("R", Off), ("G", Off), ("O", At(5, 0)), ("C", At(7, 1)), ("B", At(3, 3)), ("W", Off))),
            new("T14", "B9x7 clip at left edge (-6,0)", b, -6, 0, 0, new Rect(0, 0, 2, 6),
                Lands(("R", Off), ("G", At(2, 1)), ("O", Off), ("C", Off), ("B", Off), ("W", At(0, 6)))),
            new("T15", "B9x7 clip at right edge (+7,0)", b, 7, 0, 0, new Rect(7, 0, 8, 6),
                Lands(("R", At(8, 0)), ("G", Off), ("O", Off), ("C", Off), ("B", At(7, 5)), ("W", Off))),
            new("T16", "B9x7 clip at top edge (0,-5)", b, 0, -5, 0, new Rect(0, 0, 8, 1),
                Lands(("R", Off), ("G", Off), ("O", Off), ("C", Off), ("B", At(0, 0)), ("W", At(6, 1)))),
            new("T17", "B9x7 clip at bottom edge (0,+6)", b, 0, 6, 0, new Rect(0, 6, 8, 6),
                Lands(("R", At(1, 6)), ("G", Off), ("O", Off), ("C", Off), ("B", Off), ("W", Off))),
            new("T18", "B9x7 fully off-canvas diagonally (-9,+7)", b, -9, 7, 0, null, allOffB),
            new("T19", "B9x7 fully off-canvas far (+20,-20)", b, 20, -20, 0, null, allOffB),

            // ---- Quarter turns about the placed rect's centre (lattice-exact geometry) ----
            new("R01", "A7x5 rotate +90 (CSS clockwise)", a, 0, 0, 90, new Rect(1, 0, 5, 4),
                Lands(("R", Off), ("G", At(4, 4)), ("M", At(3, 2)), ("B", At(2, 1)), ("Y", At(1, 3)))),
            new("R02", "A7x5 rotate -90 (counter-clockwise)", a, 0, 0, -90, new Rect(1, 0, 5, 4),
                Lands(("R", Off), ("G", At(2, 0)), ("M", At(3, 2)), ("B", At(4, 3)), ("Y", At(5, 1)))),
            new("R03", "A7x5 rotate 180", a, 0, 0, 180, new Rect(0, 0, 6, 4),
                Lands(("R", At(6, 4)), ("G", At(1, 3)), ("M", At(3, 2)), ("B", At(4, 1)), ("Y", At(2, 0)))),
            new("R04", "A7x5 translate -2,+1 then rotate 180 about the placed centre", a, -2, 1, 180,
                new Rect(0, 1, 4, 4),
                Lands(("R", Off), ("G", Off), ("M", At(1, 3)), ("B", At(2, 2)), ("Y", At(0, 1)))),
            new("R05", "A7x5 rotate 360 (rotated code path; geometry is identity)", a, 0, 0, 360,
                new Rect(0, 0, 6, 4),
                Lands(("R", At(0, 0)), ("G", At(5, 1)), ("M", At(3, 2)), ("B", At(2, 3)), ("Y", At(4, 4)))),
            new("R06", "B9x7 rotate +90", b, 0, 0, 90, new Rect(1, 0, 7, 6),
                Lands(("R", At(7, 0)), ("G", Off), ("O", At(5, 1)), ("C", At(4, 3)), ("B", Off), ("W", At(1, 5)))),
            new("R07", "B9x7 translate +1,-1 then rotate +90 about the placed centre", b, 1, -1, 90,
                new Rect(2, 0, 8, 6),
                Lands(("R", Off), ("G", At(7, 6)), ("O", At(6, 0)), ("C", At(5, 2)), ("B", Off), ("W", At(2, 4)))),
            new("R08", "B9x7 rotate 180", b, 0, 0, 180, new Rect(0, 0, 8, 6),
                Lands(("R", At(7, 6)), ("G", At(0, 5)), ("O", At(6, 4)), ("C", At(4, 3)), ("B", At(8, 1)), ("W", At(2, 0)))),
            new("R09", "C8x5 rotate 180 (even width: half-turn still lattice-exact)", c, 0, 0, 180,
                new Rect(0, 0, 7, 4),
                Lands(("R", At(6, 3)), ("G", At(1, 2)), ("B", At(4, 1)))),
            new("R10", "B9x7 translate -1,+2 then rotate -90 about the placed centre", b, -1, 2, -90,
                new Rect(0, 1, 6, 6),
                Lands(("R", Off), ("G", At(1, 1)), ("O", Off), ("C", At(3, 5)), ("B", Off), ("W", At(6, 3)))),

            // ---- Added with the whole-quarter-turn repair: non-square, negative and multi-turn
            // angles, translucent and transparent bytes. Same oracle, same classification. ----
            // Offsets are restricted to fractions that round-trip exactly (power-of-two sizes,
            // or the very fractions R04/R07 already showed to be exact), so any deviation is
            // the rotation's, not the offset's.
            new("N01", "D6x4 rotate +90 (even x even, non-square)", d, 0, 0, 90, new Rect(1, 0, 4, 3),
                Lands(("R", Off), ("G", Off), ("M", At(3, 2)), ("Y", At(2, 1)), ("C", At(2, 3)), ("B", At(1, 0)))),
            new("N02", "D6x4 rotate -270 (same geometry as +90)", d, 0, 0, -270, new Rect(1, 0, 4, 3),
                Lands(("R", Off), ("G", Off), ("M", At(3, 2)), ("Y", At(2, 1)), ("C", At(2, 3)), ("B", At(1, 0)))),
            new("N03", "D6x4 rotate +450 (one turn and a quarter)", d, 0, 0, 450, new Rect(1, 0, 4, 3),
                Lands(("R", Off), ("G", Off), ("M", At(3, 2)), ("Y", At(2, 1)), ("C", At(2, 3)), ("B", At(1, 0)))),
            new("N04", "D6x4 rotate -90", d, 0, 0, -90, new Rect(1, 0, 4, 3),
                Lands(("R", Off), ("G", Off), ("M", At(2, 1)), ("Y", At(3, 2)), ("C", At(3, 0)), ("B", At(4, 3)))),
            new("N05", "D6x4 rotate 180", d, 0, 0, 180, new Rect(0, 0, 5, 3),
                Lands(("R", At(5, 3)), ("G", At(0, 3)), ("M", At(2, 2)), ("Y", At(3, 1)), ("C", At(1, 1)), ("B", At(4, 0)))),
            new("N06", "D6x4 rotate -720 (two full turns; rotated path, identity geometry)", d, 0, 0, -720,
                new Rect(0, 0, 5, 3),
                Lands(("R", At(0, 0)), ("G", At(5, 0)), ("M", At(3, 1)), ("Y", At(2, 2)), ("C", At(4, 2)), ("B", At(1, 3)))),
            new("N07", "D6x4 translate 0,+1 then rotate -90 about the placed centre", d, 0, 1, -90,
                new Rect(1, 0, 4, 3),
                Lands(("R", Off), ("G", At(1, 0)), ("M", At(2, 2)), ("Y", At(3, 3)), ("C", At(3, 1)), ("B", Off))),
            new("N08", "C8x5 translate +2,-1 then rotate -180 (even x odd half turn)", c, 2, -1, -180,
                new Rect(2, 0, 7, 3),
                Lands(("R", Off), ("G", At(3, 1)), ("B", At(6, 0)))),
            new("N09", "C8x5 rotate 540 (same geometry as 180)", c, 0, 0, 540, new Rect(0, 0, 7, 4),
                Lands(("R", At(6, 3)), ("G", At(1, 2)), ("B", At(4, 1)))),
            new("N10", "A7x5 translate -2,+1 then rotate -540 (same geometry as R04)", a, -2, 1, -540,
                new Rect(0, 1, 4, 4),
                Lands(("R", Off), ("G", Off), ("M", At(1, 3)), ("B", At(2, 2)), ("Y", At(0, 1)))),
            new("N11", "A7x5 rotate -360 (negative full turn)", a, 0, 0, -360, new Rect(0, 0, 6, 4),
                Lands(("R", At(0, 0)), ("G", At(5, 1)), ("M", At(3, 2)), ("B", At(2, 3)), ("Y", At(4, 4)))),
            new("N12", "A7x5 rotate 1080 (three full turns)", a, 0, 0, 1080, new Rect(0, 0, 6, 4),
                Lands(("R", At(0, 0)), ("G", At(5, 1)), ("M", At(3, 2)), ("B", At(2, 3)), ("Y", At(4, 4)))),
            new("N13", "B9x7 translate +1,-1 then rotate -270 (same geometry as R07)", b, 1, -1, -270,
                new Rect(2, 0, 8, 6),
                Lands(("R", Off), ("G", At(7, 6)), ("O", At(6, 0)), ("C", At(5, 2)), ("B", Off), ("W", At(2, 4)))),
            new("N14", "E5x3 transparent background, rotate +90", e, 0, 0, 90, new Rect(1, 0, 3, 2),
                Lands(("R", Off), ("H", Off), ("M", At(2, 1)), ("T", At(1, 0)), ("O", At(1, 2)))),
            new("N15", "E5x3 transparent background, rotate -90", e, 0, 0, -90, new Rect(1, 0, 3, 2),
                Lands(("R", Off), ("H", Off), ("M", At(2, 1)), ("T", At(3, 2)), ("O", At(3, 0)))),
            new("N16", "E5x3 transparent background, rotate 180 (hidden-RGB alpha-0 pixel lands)", e, 0, 0, 180,
                new Rect(0, 0, 4, 2),
                Lands(("R", At(4, 2)), ("H", At(0, 2)), ("M", At(2, 1)), ("T", At(3, 0)), ("O", At(1, 0)))),
            new("N17", "E5x3 transparent background, rotate 360", e, 0, 0, 360, new Rect(0, 0, 4, 2),
                Lands(("R", At(0, 0)), ("H", At(4, 0)), ("M", At(2, 1)), ("T", At(1, 2)), ("O", At(3, 2)))),
        };

        PrintHeader();

        var report = new Report();
        foreach (var k in cases)
        {
            RunCase(k, report);
        }
        RunHalfPixelTranslation(a, report);
        RunOffLatticeQuarterTurn(c, report);

        // ---- Guards: the exact path must catch whole quarter turns and nothing else ----
        RunGeneralAngleCentre(a, report);
        // C8x5 fringe rows at 90 -/+ 0.01 degrees: the tilt moves the fringe centres by
        // |relY|*sin(0.01 deg) >= 1.7e-4 px (rows 0,1,3,4), far above any 1e-16 residue. Rows are
        // derived by hand in README.md; row 2 sits 3.8e-8 px from the edge and is not asserted.
        RunNearQuarterTurn("G02", c, 89.99,
            covered: new[] { (1, 0), (1, 1), (6, 3), (6, 4) },
            clear: new[] { (1, 3), (1, 4), (6, 0), (6, 1) },
            report);
        RunNearQuarterTurn("G03", c, 90.01,
            covered: new[] { (1, 3), (1, 4), (6, 0), (6, 1) },
            clear: new[] { (1, 0), (1, 1), (6, 3), (6, 4) },
            report);
        RunFullTurnHalfPixel(a, report);

        // ---- Scaled cases: k in {1/2, 1/3, 2, 3}, whole-pixel offsets, whole quarter turns ----
        // Every value below is hand-derived (README "Scaled cases"); the back-map oracle must
        // reproduce coverage, every exact pixel and every class count before production runs.
        RunBackMapCrossCheck(cases, report);

        var legend = new Dictionary<char, Rgba>
        {
            ['g'] = new Rgba(90, 90, 90, 255),
            ['.'] = new Rgba(0, 0, 0, 0),
            ['R'] = red,
            ['G'] = green,
            ['B'] = blue,
            ['Y'] = yellow,
            ['O'] = orange,
            ['W'] = white,
            ['M'] = halfMagenta,
            ['C'] = faintCyan,
            ['P'] = new Rgba(120, 40, 160, 255),
            ['K'] = new Rgba(20, 90, 100, 255),
        };
        var fF = new BlockFixture("F8x4", 2, legend, "R g G M", "Y C g B");
        var fJ = new BlockFixture("J9x6", 3, legend, "R g M", "Y C B");
        var fU = new BlockFixture("U12x8", 2, legend,
            "R g M g g g", "g Y W g g g", "g O P G g g", "g g C g K B");
        var fUt = new BlockFixture("Ut12x8", 2, legend,
            "R . M . . .", ". Y W . . .", ". O P G . .", ". . C . K B");
        var fD = new BlockFixture(d);

        static (char, Rect) Ex(char cell, int x0, int y0, int x1, int y1) => (cell, new Rect(x0, y0, x1, y1));
        static (char, Rect) Ex1(char cell, int x, int y) => (cell, new Rect(x, y, x, y));
        var f01Exact = new[]
        {
            Ex1('R', 0, 0), Ex1('g', 1, 0), Ex1('G', 2, 0), Ex1('M', 3, 0),
            Ex1('Y', 0, 1), Ex1('C', 1, 1), Ex1('g', 2, 1), Ex1('B', 3, 1),
        };
        var f04Exact = new[]
        {
            Ex1('C', 1, 0), Ex1('g', 1, 1), Ex1('B', 1, 2), Ex1('g', 2, 0), Ex1('G', 2, 1), Ex1('M', 2, 2),
        };
        // U exact areas include seam pixels whose support straddles two cells of the SAME colour
        // (e.g. two 'g' cells): a uniform support is exact whether or not it crosses a seam.
        var u01Exact = new[]
        {
            Ex('R', 1, 1, 2, 2), Ex('g', 5, 1, 6, 2), Ex('M', 9, 1, 10, 2),
            Ex('g', 1, 5, 2, 7), Ex('Y', 5, 5, 6, 6), Ex('W', 9, 5, 10, 6),
        };
        var u04Exact = new[] { Ex('g', 5, 0, 6, 2), Ex('C', 5, 5, 6, 6), Ex('O', 9, 1, 10, 2), Ex('P', 9, 5, 10, 6) };
        var u06Exact = new[]
        {
            Ex('W', 1, 1, 2, 2), Ex('Y', 5, 1, 6, 2), Ex('g', 9, 0, 10, 2),
            Ex('M', 1, 5, 2, 6), Ex('g', 5, 5, 6, 6), Ex('R', 9, 5, 10, 6),
        };
        var uAll = new Rect(0, 0, 11, 7);
        var u01Tally = new Tally(Exact: 26, Bounded: 51, Edge: 19, Positive: 0, Unchecked: 0, Clear: 0);
        var u04Tally = new Tally(Exact: 18, Bounded: 38, Edge: 8, Positive: 0, Unchecked: 0, Clear: 32);
        static Tally ExactOnly(int exact, int clear) => new(exact, 0, 0, 0, 0, clear);

        var scaledCases = new List<ScaledCase>
        {
            // F8x4 at 1/2: every covered pixel is one whole 2x2 block, so every value is exact.
            new("D01", fF, 1, 2, 0, 0, 0, ValuePolicy.Dyadic, new Rect(0, 0, 3, 1), f01Exact, ExactOnly(8, 24)),
            new("D02", fF, 1, 2, 0, 5, 3, ValuePolicy.Dyadic, new Rect(5, 3, 7, 3),
                new[] { Ex1('R', 5, 3), Ex1('g', 6, 3), Ex1('G', 7, 3) }, ExactOnly(3, 29)),
            new("D03", fF, 1, 2, -360, 0, 0, ValuePolicy.Dyadic, new Rect(0, 0, 3, 1), f01Exact, ExactOnly(8, 24)),
            // +90: s = (2y+3, 5-2x).
            new("D04", fF, 1, 2, 90, 0, 0, ValuePolicy.Dyadic, new Rect(1, 0, 2, 2), f04Exact, ExactOnly(6, 26)),
            new("D05", fF, 1, 2, 450, 0, 0, ValuePolicy.Dyadic, new Rect(1, 0, 2, 2), f04Exact, ExactOnly(6, 26)),
            // 180 at +2,+1: s = (11-2x, 5-2y).
            new("D06", fF, 1, 2, 180, 2, 1, ValuePolicy.Dyadic, new Rect(2, 1, 5, 2),
                new[]
                {
                    Ex1('B', 2, 1), Ex1('g', 3, 1), Ex1('C', 4, 1), Ex1('Y', 5, 1),
                    Ex1('M', 2, 2), Ex1('G', 3, 2), Ex1('g', 4, 2), Ex1('R', 5, 2),
                },
                ExactOnly(8, 24)),
            // -90 at +4,0: s = (5-2y, 2x-9).
            new("D07", fF, 1, 2, -90, 4, 0, ValuePolicy.Dyadic, new Rect(5, 0, 6, 2),
                new[]
                {
                    Ex1('G', 5, 0), Ex1('g', 5, 1), Ex1('R', 5, 2), Ex1('g', 6, 0), Ex1('C', 6, 1), Ex1('Y', 6, 2),
                },
                ExactOnly(6, 26)),
            // J9x6 at 1/3 (translation path, box ratio exactly 3): s = (3x+1.5, 3y+1.5) - offset.
            new("D08", fJ, 1, 3, 0, 0, 0, ValuePolicy.ThirdBox, new Rect(0, 0, 2, 1),
                new[]
                {
                    Ex1('R', 0, 0), Ex1('g', 1, 0), Ex1('M', 2, 0), Ex1('Y', 0, 1), Ex1('C', 1, 1), Ex1('B', 2, 1),
                },
                ExactOnly(6, 48)),
            new("D09", fJ, 1, 3, 0, 7, -1, ValuePolicy.ThirdBox, new Rect(7, 0, 8, 0),
                new[] { Ex1('Y', 7, 0), Ex1('C', 8, 0) }, ExactOnly(2, 52)),

            // U12x8 at 2: one-colour supports are exact, mixed supports are bounded, rows/columns
            // whose support pokes outside the source are edge (alpha > 0 only).
            new("U01", fU, 2, 1, 0, 0, 0, ValuePolicy.Dyadic, uAll, u01Exact, u01Tally),
            new("U02", fU, 2, 1, 0, -12, -8, ValuePolicy.Dyadic, uAll,
                new[]
                {
                    Ex('G', 1, 1, 2, 2), Ex('g', 5, 0, 10, 2),
                    Ex('g', 1, 5, 2, 6), Ex('K', 5, 5, 6, 6), Ex('B', 9, 5, 10, 6),
                },
                new Tally(Exact: 34, Bounded: 43, Edge: 19, Positive: 0, Unchecked: 0, Clear: 0)),
            // Same claims as U01; its x=0 / y=0 edge pixels are held to alpha > 0 only, not to U01's bytes.
            new("U03", fU, 2, 1, 360, 0, 0, ValuePolicy.Dyadic, uAll, u01Exact, u01Tally),
            // +90: s = ((2y+9)/4, (39-2x)/4).
            new("U04", fU, 2, 1, 90, 0, 0, ValuePolicy.Dyadic, new Rect(4, 0, 11, 7), u04Exact, u04Tally),
            new("U05", fU, 2, 1, -270, 0, 0, ValuePolicy.Dyadic, new Rect(4, 0, 11, 7), u04Exact, u04Tally),
            // 180 at -12,-8: s = ((23-2x)/4, (15-2y)/4).
            new("U06", fU, 2, 1, 180, -12, -8, ValuePolicy.Dyadic, uAll, u06Exact, u01Tally),
            new("U07", fU, 2, 1, -540, -12, -8, ValuePolicy.Dyadic, uAll, u06Exact, u01Tally),
            // x3, +90 at -12,-8: s = ((2y+29)/6, (35-2x)/6); centre hits at y in {2,5}, x in {1,4,7,10}.
            new("U08", fU, 3, 1, 90, -12, -8, ValuePolicy.CentreHits, uAll,
                new[]
                {
                    Ex1('P', 1, 2), Ex1('P', 4, 2), Ex1('W', 7, 2), Ex1('W', 10, 2),
                    Ex1('G', 1, 5), Ex1('G', 4, 5), Ex1('g', 7, 5), Ex1('g', 10, 5),
                },
                new Tally(Exact: 8, Bounded: 0, Edge: 0, Positive: 88, Unchecked: 0, Clear: 0)),
            // x3 translation on the existing D6x4: geometry only (the 1/3 resample ratio is inexact).
            new("U09", fD, 3, 1, 0, 4, 2, ValuePolicy.GeometryOnly, new Rect(4, 2, 5, 3),
                Array.Empty<(char, Rect)>(), new Tally(Exact: 0, Bounded: 0, Edge: 0, Positive: 4, Unchecked: 0, Clear: 20)),
            // U04's geometry on a clear background: one-colour supports exact (clear included), rest unchecked.
            new("U10", fUt, 2, 1, 90, 0, 0, ValuePolicy.Dyadic, new Rect(4, 0, 11, 7),
                new[] { Ex('.', 5, 0, 6, 2), Ex('C', 5, 5, 6, 6), Ex('O', 9, 1, 10, 2), Ex('P', 9, 5, 10, 6) },
                new Tally(Exact: 18, Bounded: 0, Edge: 0, Positive: 0, Unchecked: 46, Clear: 32)),
        };
        foreach (var k in scaledCases)
        {
            RunScaledCase(k, report);
        }

        // ---- Sampling regressions (added after the 73-check run; measured in the 75-check run) ----
        // Q4x4: opaque grey with seven opaque single-pixel markers and no mirror or transpose
        // symmetry. Every pixel has alpha 255, so straight vs premultiplied alpha cannot matter.
        //   y\x  0 1 2 3
        //    0   R G g g
        //    1   B Y O g
        //    2   g K g g
        //    3   g g g W
        var fQ = new Fixture("Q4x4", 4, 4, new Rgba(90, 90, 90, 255),
            new Marker("R", 0, 0, red),
            new Marker("G", 1, 0, green),
            new Marker("B", 0, 1, blue),
            new Marker("Y", 1, 1, yellow),
            new Marker("O", 2, 1, orange),
            new Marker("K", 1, 2, new Rgba(20, 90, 100, 255)),
            new Marker("W", 3, 3, white));
        RunUpscaleInteriorWeights(fQ, report);
        RunHalfScaleQuarterTurnAverages(fQ, report);

        Console.WriteLine(
            $"SUMMARY: {report.Total} checks — PASS {report[Verdict.Pass]}, FINDING {report[Verdict.Finding]}, " +
            $"FAIL {report[Verdict.Fail]}, INFO {report[Verdict.Info]}");
        var exit = report[Verdict.Fail] > 0 ? 1 : report[Verdict.Finding] > 0 ? 2 : 0;
        Console.WriteLine(exit switch
        {
            0 => "EXIT 0: every lattice case byte-exact, I02, the guards, O01 and every scaled case (D, U) met; " +
                 "no findings (INFO lines are observations).",
            2 => "EXIT 2: no contract failures, but FINDINGs need a human decision (see README).",
            _ => "EXIT 1: at least one contract failure or harness inconsistency.",
        });
        return exit;
    }

    private static void PrintHeader()
    {
        Console.WriteLine("PlacementContractCheck — synthetic contract harness for SpriteFootprint.ApplyPlacement");
        Console.WriteLine("SCOPE: linked copies of SpriteFootprint.cs + RgbaImage.cs compiled for net10.0. This is NOT");
        Console.WriteLine("       the net11 production build, NOT the Core test suite, and NOT asset/game/UI validation.");
        Console.WriteLine($"runtime: {RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription} | " +
                          $"{RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine("oracle: forward map in doubled-integer coordinates (no trig, no production code);");
        Console.WriteLine("        G01-G03 use hand-derived literals, G04 a half-pixel average computed in integers;");
        Console.WriteLine("        D/U scaled cases use an exact rational back-map, cross-checked against the forward map by O01;");
        Console.WriteLine("        U11/D10 use hand-derived integer bilinear weights ((9a+3b+3c+d)/16, four-pixel averages).");
        Console.WriteLine("grid legend: '.' clear  '#' background  CAPITAL exact marker  ':' background within 1");
        Console.WriteLine("             lowercase marker within 1  '~' other translucent  '+' other opaque");
        Console.WriteLine();
    }

    // ------------------------------------------------------------------------------------
    // Oracle
    // ------------------------------------------------------------------------------------

    private static int QuarterTurnsCw(double degrees)
    {
        var q = degrees / 90.0;
        if (q != Math.Floor(q))
        {
            throw new ArgumentException($"{degrees} is not a whole number of quarter turns");
        }
        return (((int)q % 4) + 4) % 4;
    }

    /// <summary>Forward map: placed pixel (sx+ox, sy+oy), rotated q quarter turns clockwise
    /// (screen space, y down) about the placed rect's centre (ox + w/2, oy + h/2). Doubled
    /// coordinates keep every centre an integer; a destination centre is on the pixel
    /// lattice exactly when both doubled coordinates are odd.</summary>
    private static Oracle Forward(Fixture f, int ox, int oy, int quarterTurnsCw)
    {
        var w = f.W;
        var h = f.H;
        var o = new Oracle(w, h);
        foreach (var m in f.Markers)
        {
            o.Lands[m.Name] = null;
        }
        for (var sy = 0; sy < h; sy++)
        {
            for (var sx = 0; sx < w; sx++)
            {
                long rx = 2L * sx + 1 - w;
                long ry = 2L * sy + 1 - h;
                for (var i = 0; i < quarterTurnsCw; i++)
                {
                    (rx, ry) = (-ry, rx); // clockwise on screen: right -> down, up -> right
                }
                var dx2 = 2L * ox + w + rx;
                var dy2 = 2L * oy + h + ry;
                if ((dx2 & 1) == 0 || (dy2 & 1) == 0)
                {
                    o.Lattice = false;
                    continue;
                }
                var tx = (dx2 - 1) / 2;
                var ty = (dy2 - 1) / 2;
                if (tx < 0 || ty < 0 || tx >= w || ty >= h)
                {
                    continue;
                }
                var idx = (int)(ty * w + tx);
                if (o.Covered[idx])
                {
                    throw new InvalidOperationException("oracle: two source pixels landed on one destination");
                }
                o.Covered[idx] = true;
                o.Expected[idx] = f.ColorAt(sx, sy);
                o.Source[idx] = (sx, sy);
                if (f.MarkerAt(sx, sy) is { } marker)
                {
                    o.Lands[marker.Name] = ((int)tx, (int)ty);
                }
            }
        }
        return o;
    }

    private static List<string> SelfCheck(Case k, Oracle o)
    {
        var f = k.Fixture;
        var problems = new List<string>();
        if (!o.Lattice)
        {
            problems.Add("oracle reports a non-lattice mapping for a case declared lattice-exact");
        }
        foreach (var m in f.Markers)
        {
            if (!k.Lands.TryGetValue(m.Name, out var literal))
            {
                problems.Add($"no hand-written landing for marker {m.Name}");
                continue;
            }
            var derived = o.Lands.TryGetValue(m.Name, out var d) ? d : null;
            if (!Equals(literal, derived))
            {
                problems.Add($"marker {m.Name}: hand-written {Fmt(literal)} vs oracle {Fmt(derived)}");
            }
        }
        foreach (var name in k.Lands.Keys)
        {
            if (f.Markers.All(m => m.Name != name))
            {
                problems.Add($"landing given for unknown marker {name}");
            }
        }
        var disagreements = 0;
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var literal = k.Covered is { } r && r.Contains(x, y);
                if (literal != o.Covered[y * f.W + x])
                {
                    disagreements++;
                }
            }
        }
        if (disagreements > 0)
        {
            problems.Add($"hand-written covered region ({k.Covered?.ToString() ?? "none"}) disagrees with the " +
                         $"oracle at {disagreements} pixel(s)");
        }
        return problems;
    }

    // ------------------------------------------------------------------------------------
    // Lattice cases
    // ------------------------------------------------------------------------------------

    private enum PixelClass
    {
        Exact,
        TruncOne,
        Mismatch,
    }

    /// <summary>TruncOne: every channel equal or exactly one BELOW the expected value, on a
    /// pixel expected to be non-clear — the signature of a (byte) cast truncating a
    /// bilinear sum that should have been an exact integer.</summary>
    private static PixelClass Classify(Rgba expected, Rgba actual)
    {
        if (expected == actual)
        {
            return PixelClass.Exact;
        }
        if (expected.IsClear)
        {
            return PixelClass.Mismatch;
        }
        static bool OneBelow(byte e, byte g) => g == e || g + 1 == e;
        return OneBelow(expected.R, actual.R) && OneBelow(expected.G, actual.G) &&
               OneBelow(expected.B, actual.B) && OneBelow(expected.A, actual.A)
            ? PixelClass.TruncOne
            : PixelClass.Mismatch;
    }

    private static string Label(PixelClass c) => c switch
    {
        PixelClass.Exact => "exact",
        PixelClass.TruncOne => "ONE-BELOW",
        _ => "MISMATCH",
    };

    private static string LowChannels(Rgba e, Rgba g)
    {
        var parts = new List<string>();
        if (g.R != e.R) parts.Add("R");
        if (g.G != e.G) parts.Add("G");
        if (g.B != e.B) parts.Add("B");
        if (g.A != e.A) parts.Add("A");
        return string.Join(",", parts);
    }

    private static void RunCase(Case k, Report report)
    {
        var f = k.Fixture;
        var oracle = Forward(f, k.Dx, k.Dy, QuarterTurnsCw(k.Degrees));
        var harness = SelfCheck(k, oracle);
        if (harness.Count > 0)
        {
            report.Emit(Verdict.Fail, k.Id, k.Title, harness.Select(h => "HARNESS: " + h));
            return;
        }

        var lines = new List<string>();
        var hard = new List<string>();
        var src = f.Build();
        var before = (byte[])src.Pixels.Clone();
        var placement = k.UseIdentityConstant
            ? SpritePlacement.Identity
            : new SpritePlacement(1.0, (double)k.Dx / f.W, (double)k.Dy / f.H, k.Degrees);
        lines.Add($"placement: Scale={placement.Scale:R} OffsetX={placement.OffsetX:R} " +
                  $"OffsetY={placement.OffsetY:R} Rotation={placement.Rotation:R}  (intended {k.Dx:+0;-0;0}px, {k.Dy:+0;-0;0}px)");
        if (k.IsRotation)
        {
            // Diagnostic only (never an oracle): the library trig residue at this angle. The
            // baseline rotated path used these values; the repaired path uses exact 0/±1 for
            // whole quarter turns, so a byte-exact result here means the residue is bypassed.
            var rad = placement.Rotation * Math.PI / 180.0;
            lines.Add($"library trig at this angle (baseline coefficients): cos(-rad)={Math.Cos(-rad):R} sin(-rad)={Math.Sin(-rad):R}");
            lines.Add($"offset residue: OffsetX*W-dx={placement.OffsetX * f.W - k.Dx:R} OffsetY*H-dy={placement.OffsetY * f.H - k.Dy:R}");
        }

        if (!TryApplyTwice(src, placement, out var first, out var second, out var error))
        {
            hard.Add(error);
            report.Emit(Verdict.Fail, k.Id, k.Title, lines.Concat(hard.Select(h => "FAIL: " + h)));
            return;
        }
        if (!CheckCommon(f, src, before, first, second, k.UseIdentityConstant, hard, lines))
        {
            report.Emit(Verdict.Fail, k.Id, k.Title, lines.Concat(hard.Select(h => "FAIL: " + h)));
            return;
        }

        int exact = 0, trunc = 0, mismatch = 0, uncovered = 0, uncoveredDirty = 0;
        var truncDetails = new List<string>();
        var mismatchDetails = new List<string>();
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var i = y * f.W + x;
                var e = oracle.Expected[i];
                var g = Read(first, x, y);
                if (!oracle.Covered[i])
                {
                    uncovered++;
                    if (!g.IsClear)
                    {
                        uncoveredDirty++;
                    }
                }
                string origin;
                if (oracle.Source[i] is { } s)
                {
                    var tag = f.MarkerAt(s.X, s.Y) is { } mk ? " [" + mk.Name + "]" : "";
                    origin = $" <- src ({s.X},{s.Y}){tag}";
                }
                else
                {
                    origin = " (uncovered: must be clear)";
                }
                switch (Classify(e, g))
                {
                    case PixelClass.Exact:
                        exact++;
                        break;
                    case PixelClass.TruncOne:
                        trunc++;
                        truncDetails.Add($"({x},{y}){origin}: expected {e} got {g}, -1 on {LowChannels(e, g)}");
                        break;
                    default:
                        mismatch++;
                        mismatchDetails.Add($"({x},{y}){origin}: expected {e} got {g}");
                        break;
                }
            }
        }

        lines.Add($"pixels: {exact} exact, {trunc} one-below, {mismatch} mismatched (of {f.W * f.H})");
        lines.Add($"covered region {k.Covered?.ToString() ?? "none"}; {uncovered} uncovered pixel(s), " +
                  $"{uncoveredDirty} of them not fully clear");
        if (uncoveredDirty > 0)
        {
            hard.Add($"{uncoveredDirty} uncovered pixel(s) are not transparent (0,0,0,0)");
        }

        foreach (var m in f.Markers)
        {
            if (k.Lands[m.Name] is { } p)
            {
                var g = Read(first, p.X, p.Y);
                lines.Add($"marker {m.Name}{m.Color} ({m.X},{m.Y}) -> ({p.X},{p.Y}): got {g} [{Label(Classify(m.Color, g))}]");
            }
            else
            {
                var found = FindExact(first, m.Color);
                if (found.Count == 0)
                {
                    lines.Add($"marker {m.Name} ({m.X},{m.Y}) -> clipped: absent from output [ok]");
                }
                else
                {
                    var spots = string.Join(" ", found.Select(q => $"({q.X},{q.Y})"));
                    lines.Add($"marker {m.Name} ({m.X},{m.Y}) -> clipped, but found at {spots} [MISMATCH]");
                    hard.Add($"clipped marker {m.Name} is present in the output");
                }
            }
        }

        foreach (var d in mismatchDetails.Take(DetailLimit))
        {
            lines.Add("mismatch " + d);
        }
        if (mismatchDetails.Count > DetailLimit)
        {
            lines.Add($"... {mismatchDetails.Count - DetailLimit} more mismatch(es)");
        }
        foreach (var d in truncDetails.Take(DetailLimit))
        {
            lines.Add("one-below " + d);
        }
        if (truncDetails.Count > DetailLimit)
        {
            lines.Add($"... {truncDetails.Count - DetailLimit} more one-below pixel(s)");
        }

        Verdict verdict;
        if (hard.Count > 0 || mismatch > 0)
        {
            verdict = Verdict.Fail;
        }
        else if (trunc > 0 && k.IsRotation)
        {
            verdict = Verdict.Finding;
            lines.Add($"FINDING: geometry is exact but {trunc} pixel(s) read one unit low in >=1 channel. On this " +
                      "lattice every destination centre maps to an exact source centre, so the bilinear sum should " +
                      "be an integer; ~1e-16 trig/offset residue plus the (byte) truncating cast turns e.g. 255 into 254.");
        }
        else if (trunc > 0)
        {
            verdict = Verdict.Fail;
            hard.Add("integer translation must be byte-exact; one-below pixels found");
        }
        else
        {
            verdict = Verdict.Pass;
        }

        lines.AddRange(LetterGrid("actual:", f, (x, y) => Read(first, x, y)));
        if (verdict != Verdict.Pass)
        {
            lines.AddRange(LetterGrid("expected (oracle):", f, (x, y) => oracle.Expected[y * f.W + x]));
            lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
        }
        report.Emit(verdict, k.Id, k.Title, lines.Concat(hard.Select(h => "FAIL: " + h)));
    }

    /// <summary>Dimensions, input immutability, aliasing and determinism. Returns false
    /// when the result's shape is wrong and no pixel comparison is meaningful.</summary>
    private static bool CheckCommon(
        Fixture f, RgbaImage src, byte[] before, RgbaImage first, RgbaImage second,
        bool identityExpected, List<string> hard, List<string> notes) =>
        CheckCommon(f.W, f.H, src, before, first, second, identityExpected, hard, notes);

    /// <summary>The same checks for any W x H source (used by the scaled cases).</summary>
    private static bool CheckCommon(
        int w, int h, RgbaImage src, byte[] before, RgbaImage first, RgbaImage second,
        bool identityExpected, List<string> hard, List<string> notes)
    {
        if (src.Width != w || src.Height != h)
        {
            hard.Add("input dimensions changed");
        }
        var mutated = CountDifferences(before, src.Pixels);
        if (mutated > 0)
        {
            hard.Add($"input mutated: {mutated} byte(s) differ from the pre-call snapshot");
        }
        else
        {
            notes.Add("input bytes unchanged after two calls");
        }

        if (ReferenceEquals(first, src))
        {
            if (identityExpected)
            {
                notes.Add("INFO: identity returns the INPUT instance (no copy); a caller that mutates the bake " +
                          "mutates the source");
            }
            else
            {
                hard.Add("returned the input instance for a non-identity placement");
            }
        }
        else if (ReferenceEquals(first.Pixels, src.Pixels))
        {
            hard.Add("result shares the input pixel buffer");
        }

        var dimsOk = first.Width == w && first.Height == h && first.Pixels.Length == w * h * 4;
        if (!dimsOk)
        {
            hard.Add($"result is {first.Width}x{first.Height} ({first.Pixels.Length} bytes), expected {w}x{h}");
        }
        else
        {
            notes.Add($"dimensions {first.Width}x{first.Height} as expected");
        }
        if (CountDifferences(first.Pixels, second.Pixels) > 0)
        {
            hard.Add("two identical calls produced different bytes");
        }
        return dimsOk;
    }

    private static bool TryApplyTwice(
        RgbaImage src, SpritePlacement placement, out RgbaImage first, out RgbaImage second, out string error)
    {
        try
        {
            first = SpriteFootprint.ApplyPlacement(src, placement);
            second = SpriteFootprint.ApplyPlacement(src, placement);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            first = null!;
            second = null!;
            error = $"ApplyPlacement threw {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    // ------------------------------------------------------------------------------------
    // I01: half-pixel translation snapping (reported, not assumed)
    // ------------------------------------------------------------------------------------

    private static void RunHalfPixelTranslation(Fixture f, Report report)
    {
        var lines = new List<string>
        {
            "contract: a fractional pixel offset snaps to ONE of its two integer neighbours, byte-exact;",
            "which neighbour is observed and reported, not assumed (the doc comment does not say).",
        };
        var hard = new List<string>();
        var observed = new List<(double Px, int K)>();
        foreach (var px in new[] { 0.5, 1.5, 2.5, -0.5, -1.5 })
        {
            var src = f.Build();
            var before = (byte[])src.Pixels.Clone();
            var placement = new SpritePlacement(1.0, px / f.W, 0.0, 0.0);
            if (!TryApplyTwice(src, placement, out var first, out var second, out var error))
            {
                hard.Add($"{px:+0.0;-0.0}px: {error}");
                continue;
            }
            var sub = new List<string>();
            if (!CheckCommon(f, src, before, first, second, false, hard, sub))
            {
                continue;
            }
            int? chosen = null;
            foreach (var k in new[] { (int)Math.Floor(px), (int)Math.Ceiling(px) })
            {
                if (Matches(Forward(f, k, 0, 0), first))
                {
                    chosen = k;
                    break;
                }
            }
            var product = placement.OffsetX * f.W;
            if (chosen is { } snapped)
            {
                observed.Add((px, snapped));
                lines.Add($"{px:+0.0;-0.0}px (OffsetX*W = {product:R}) -> snapped to {snapped:+0;-0;0}px, byte-exact");
            }
            else
            {
                hard.Add($"{px:+0.0;-0.0}px: output matches neither integer neighbour byte-exactly");
            }
        }
        if (observed.Count == 5)
        {
            bool All(MidpointRounding mode) => observed.All(o => (int)Math.Round(o.Px, mode) == o.K);
            var pattern =
                All(MidpointRounding.ToEven)
                    ? "ties-to-even (banker's): +0.5->0, +1.5->+2, +2.5->+2, -0.5->0, -1.5->-2. Half-pixel " +
                      "nudges snap in alternating directions, and a CSS preview showing a half-pixel shift is baked " +
                      "differently depending on parity."
                    : All(MidpointRounding.AwayFromZero) ? "ties-away-from-zero (symmetric)"
                    : All(MidpointRounding.ToNegativeInfinity) ? "floor"
                    : All(MidpointRounding.ToPositiveInfinity) ? "ceiling"
                    : "no single rounding rule (depends on how px/W*W rounds in binary)";
            lines.Add("observed snapping pattern: " + pattern);
        }
        report.Emit(hard.Count > 0 ? Verdict.Fail : Verdict.Info, "I01",
            $"{f.Name} half-pixel translation snapping", lines.Concat(hard.Select(h => "FAIL: " + h)));
    }

    // ------------------------------------------------------------------------------------
    // I02: quarter turn on an even x odd canvas, strict (I03 reports the alpha policy)
    // ------------------------------------------------------------------------------------

    /// <summary>Forward map onto the doubled grid without requiring the lattice: every source
    /// centre's doubled destination coordinate, keyed to the source pixel. Same rotation as
    /// <see cref="Forward"/>; nothing is clipped here.</summary>
    private static Dictionary<(long X, long Y), (int SX, int SY)> ForwardDoubled(
        Fixture f, int ox, int oy, int quarterTurnsCw)
    {
        var landed = new Dictionary<(long X, long Y), (int SX, int SY)>();
        for (var sy = 0; sy < f.H; sy++)
        {
            for (var sx = 0; sx < f.W; sx++)
            {
                long rx = 2L * sx + 1 - f.W;
                long ry = 2L * sy + 1 - f.H;
                for (var i = 0; i < quarterTurnsCw; i++)
                {
                    (rx, ry) = (-ry, rx);
                }
                if (!landed.TryAdd((2L * ox + f.W + rx, 2L * oy + f.H + ry), (sx, sy)))
                {
                    throw new InvalidOperationException("oracle: two source centres landed on one point");
                }
            }
        }
        return landed;
    }

    private static void RunOffLatticeQuarterTurn(Fixture f, Report report)
    {
        const string id = "I02";
        var title = $"{f.Name} rotate +90 about the centre: even x odd canvas, half-pixel sample grid (strict)";
        const string policyId = "I03";
        var policyTitle = $"{f.Name} rotate +90: fringe colour policy (observation)";
        var lines = new List<string>();
        var hard = new List<string>();
        var policy = new List<string>();

        // Half-pixel oracle. Every source centre lands on a pixel CORNER (both doubled
        // coordinates even), so every destination centre sits at the middle of four corner
        // points and the current sampling policy — alpha-weighted bilinear colour, outside reads
        // as (0,0,0,0), closed edge test, truncating cast — gives alpha floor(sum(a) / 4) and
        // each colour floor(sum(a * c) / sum(a)). No trig, no production code.
        if (Forward(f, 0, 0, 1).Lattice)
        {
            hard.Add("HARNESS: oracle reports a lattice mapping; this probe expects half-pixel destinations");
        }
        var landed = ForwardDoubled(f, 0, 0, 1);
        if (landed.Keys.Any(k => (k.X & 1) != 0 || (k.Y & 1) != 0))
        {
            hard.Add("HARNESS: a source centre did not land on a pixel corner; the four-corner oracle does not apply");
        }
        var expected = new Rgba[f.W * f.H];
        var covered = new bool[f.W * f.H];
        for (var ty = 0; ty < f.H; ty++)
        {
            for (var tx = 0; tx < f.W; tx++)
            {
                int sr = 0, sg = 0, sb = 0, sa = 0, n = 0;
                foreach (var (ddx, ddy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                {
                    if (landed.TryGetValue((2L * tx + 1 + ddx, 2L * ty + 1 + ddy), out var s))
                    {
                        var col = f.ColorAt(s.SX, s.SY);
                        sr += col.A * col.R;
                        sg += col.A * col.G;
                        sb += col.A * col.B;
                        sa += col.A;
                        n++;
                    }
                }
                covered[ty * f.W + tx] = n > 0;
                expected[ty * f.W + tx] = sa == 0
                    ? new Rgba(0, 0, 0, 0)
                    : new Rgba((byte)(sr / sa), (byte)(sg / sa), (byte)(sb / sa), (byte)(sa / 4));
            }
        }

        // Hand-written cross-checks for this fixture (C8x5, background (90,90,90,255), rows 0
        // and 4 plain): the rotated rect spans x 1.5..6.5, so columns 1..6 are covered in every
        // row and columns 0 and 7 are clear. Each fringe pixel sees two background corners and
        // two outside corners: colour stays 90 (outside has no weight) and (255+255)/4 = 127.5 -> 127. Both fringe
        // columns, all five rows, by mirror symmetry.
        var handCovered = new Rect(1, 0, 6, 4);
        var handFringe = new Rgba(90, 90, 90, 127);
        var fringeCols = new[] { 1, 6 };
        var disagree = 0;
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                if (handCovered.Contains(x, y) != covered[y * f.W + x])
                {
                    disagree++;
                }
            }
            foreach (var x in fringeCols)
            {
                if (expected[y * f.W + x] != handFringe)
                {
                    hard.Add($"HARNESS: oracle fringe ({x},{y}) = {expected[y * f.W + x]}, hand-written {handFringe}");
                }
            }
        }
        if (disagree > 0)
        {
            hard.Add($"HARNESS: hand-written covered region ({handCovered}) disagrees with the oracle at {disagree} pixel(s)");
        }
        if (hard.Count > 0)
        {
            report.Emit(Verdict.Fail, id, title, hard.Select(h => "FAIL: " + h));
            report.Emit(Verdict.Info, policyId, policyTitle, new[] { "not observed: harness inconsistency (see I02)" });
            return;
        }
        lines.Add($"oracle: every source centre lands on a pixel corner; covered {handCovered}, fringe columns 1 and 6 " +
                  $"expected {handFringe} in all {f.H} rows (hand-written and oracle agree)");

        var src = f.Build();
        var before = (byte[])src.Pixels.Clone();
        var placement = new SpritePlacement(1.0, 0.0, 0.0, 90.0);
        if (!TryApplyTwice(src, placement, out var first, out var second, out var error))
        {
            hard.Add(error);
            report.Emit(Verdict.Fail, id, title, lines.Concat(hard.Select(h => "FAIL: " + h)));
            report.Emit(Verdict.Info, policyId, policyTitle, new[] { "not observed: production call failed (see I02)" });
            return;
        }
        if (!CheckCommon(f, src, before, first, second, false, hard, lines))
        {
            report.Emit(Verdict.Fail, id, title, lines.Concat(hard.Select(h => "FAIL: " + h)));
            report.Emit(Verdict.Info, policyId, policyTitle, new[] { "not observed: wrong result shape (see I02)" });
            return;
        }

        // The rotated rect spans x in [W/2 - H/2, W/2 + H/2]. A column lying wholly outside
        // that interval must be clear under any sampling rule.
        var left = f.W / 2.0 - f.H / 2.0;
        var right = f.W / 2.0 + f.H / 2.0;
        lines.Add($"rotated rect spans x {left:R}..{right:R}; columns wholly outside it must be clear");
        for (var x = 0; x < f.W; x++)
        {
            if (x + 1 <= left || x >= right)
            {
                for (var y = 0; y < f.H; y++)
                {
                    var g = Read(first, x, y);
                    if (!g.IsClear)
                    {
                        hard.Add($"({x},{y}) lies wholly outside the rotated rect but is {g}");
                    }
                }
            }
        }

        // Fringe columns are half inside the rect; given this fixture they sample only
        // background (source rows 0 and H-1) against the transparent outside.
        var bg = f.Background;
        static bool Near(int a, int b) => Math.Abs(a - b) <= 1;
        if (fringeCols[0] != (int)Math.Floor(left) || fringeCols[1] != (int)Math.Floor(right))
        {
            hard.Add("HARNESS: hand-written fringe columns disagree with the rotated rect's span");
        }
        var clearPerCol = new Dictionary<int, int>();
        var darkened = 0;
        foreach (var x in fringeCols)
        {
            clearPerCol[x] = 0;
            for (var y = 0; y < f.H; y++)
            {
                var g = Read(first, x, y);
                string kind;
                if (g.IsClear)
                {
                    clearPerCol[x]++;
                    kind = "clear";
                }
                else if (g.A is > 0 and < 255 &&
                         Near(g.R, bg.R * g.A / 255) && Near(g.G, bg.G * g.A / 255) && Near(g.B, bg.B * g.A / 255))
                {
                    darkened++;
                    kind = "RGB scaled down by alpha (straight-alpha blend with transparent black)";
                }
                else if (g.A is > 0 and < 255 && Near(g.R, bg.R) && Near(g.G, bg.G) && Near(g.B, bg.B))
                {
                    kind = "background colour kept at partial alpha (premultiplied-style)";
                }
                else
                {
                    kind = "other";
                }
                policy.Add($"fringe ({x},{y}) = {g}: {kind}");
            }
        }
        policy.Add($"{darkened} fringe pixel(s) carry background RGB scaled down by their alpha. The current policy is " +
                   $"alpha-weighted colour, so this should be 0; I02 pins the bytes ({handFringe}). Whether a " +
                   "browser's CSS rotate matches it was not measured.");

        // Strict geometry: mirror-symmetric coverage of the two fringe columns. Before the
        // repair this was decided by ~1e-16 trig residue in the half-pixel edge test.
        var c0 = clearPerCol[fringeCols[0]];
        var c1 = clearPerCol[fringeCols[1]];
        lines.Add($"fringe coverage: column {fringeCols[0]} has {c0} clear, column {fringeCols[1]} has {c1} clear " +
                  "(both must be 0)");
        if (c0 != c1)
        {
            hard.Add($"fringe coverage is asymmetric (column {fringeCols[0]}: {c0} clear, column {fringeCols[1]}: " +
                     $"{c1} clear) although the geometry is mirror-symmetric: the half-pixel edge inclusion test " +
                     "(srcX/srcY against -0.5 and size-0.5) is being decided by floating-point residue.");
        }

        // Strict bytes: every pixel against the four-corner oracle.
        var byteMismatches = new List<string>();
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var want = expected[y * f.W + x];
                var got = Read(first, x, y);
                if (want != got)
                {
                    byteMismatches.Add($"({x},{y}): expected {want} got {got}");
                }
            }
        }
        lines.Add($"pixels: {f.W * f.H - byteMismatches.Count} exact, {byteMismatches.Count} mismatched (of {f.W * f.H})");
        foreach (var m in byteMismatches.Take(DetailLimit))
        {
            lines.Add("mismatch " + m);
        }
        if (byteMismatches.Count > DetailLimit)
        {
            lines.Add($"... {byteMismatches.Count - DetailLimit} more mismatch(es)");
        }
        if (byteMismatches.Count > 0)
        {
            hard.Add($"{byteMismatches.Count} pixel(s) differ from the half-pixel oracle");
        }

        // Interior: how much of the art survives as unblended source colours.
        var sourceColours = new HashSet<Rgba> { bg };
        foreach (var m in f.Markers)
        {
            sourceColours.Add(m.Color);
        }
        int exactSource = 0, blended = 0;
        for (var y = 0; y < f.H; y++)
        {
            for (var x = fringeCols[0] + 1; x < fringeCols[1]; x++)
            {
                if (sourceColours.Contains(Read(first, x, y)))
                {
                    exactSource++;
                }
                else
                {
                    blended++;
                }
            }
        }
        lines.Add($"interior columns {fringeCols[0] + 1}..{fringeCols[1] - 1}: {exactSource} pixel(s) hold an exact " +
                  $"source colour, {blended} are blends; single-pixel markers smear across neighbours");
        foreach (var m in f.Markers)
        {
            lines.Add($"marker {m.Name}{m.Color}: exact copies in output = {FindExact(first, m.Color).Count}");
        }

        lines.AddRange(LetterGrid("actual:", f, (x, y) => Read(first, x, y)));
        lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
        if (hard.Count > 0)
        {
            lines.AddRange(AlphaGrid("expected alpha (oracle):", f, (x, y) => expected[y * f.W + x]));
        }

        report.Emit(hard.Count > 0 ? Verdict.Fail : Verdict.Pass, id, title,
            lines.Concat(hard.Select(h => "FAIL: " + h)));
        report.Emit(Verdict.Info, policyId, policyTitle, policy);
    }

    // ------------------------------------------------------------------------------------
    // Guards: general and near-quarter angles keep the trig path; full turns keep bilinear
    // ------------------------------------------------------------------------------------

    /// <summary>Runs production twice with the common checks. Null when no pixel check is
    /// meaningful (threw, or wrong shape); the reason is in <paramref name="hard"/>.</summary>
    private static RgbaImage? ApplyChecked(
        Fixture f, SpritePlacement placement, List<string> hard, List<string> lines)
    {
        var src = f.Build();
        var before = (byte[])src.Pixels.Clone();
        lines.Add($"placement: Scale={placement.Scale:R} OffsetX={placement.OffsetX:R} " +
                  $"OffsetY={placement.OffsetY:R} Rotation={placement.Rotation:R}");
        if (!TryApplyTwice(src, placement, out var first, out var second, out var error))
        {
            hard.Add(error);
            return null;
        }
        return CheckCommon(f, src, before, first, second, false, hard, lines) ? first : null;
    }

    private static void EmitStrict(Report report, string id, string title, List<string> lines, List<string> hard) =>
        report.Emit(hard.Count > 0 ? Verdict.Fail : Verdict.Pass, id, title,
            lines.Concat(hard.Select(h => "FAIL: " + h)));

    /// <summary>G01: 45 degrees on A7x5 (general trig path, unchanged by the repair). The
    /// centre pixel is the rotation's fixed point under ANY coefficients (relX = relY = 0), so
    /// the translucent centre marker must survive byte-exact. The four corners are clipped by
    /// hand derivation: e.g. (0,0) inverse-maps to srcX = 3.5 - 5/sqrt2 - 0.5 = -0.536 < -0.5.</summary>
    private static void RunGeneralAngleCentre(Fixture f, Report report)
    {
        const string id = "G01";
        var title = $"{f.Name} rotate 45 (general angle): centre fixed point exact, corners clipped";
        var lines = new List<string>();
        var hard = new List<string>();
        var centre = f.MarkerAt(3, 2);
        if (f.W != 7 || f.H != 5 || centre is null)
        {
            hard.Add("HARNESS: G01 literals are written for A7x5 with a marker at (3,2)");
            EmitStrict(report, id, title, lines, hard);
            return;
        }
        if (ApplyChecked(f, new SpritePlacement(1.0, 0.0, 0.0, 45.0), hard, lines) is { } first)
        {
            var got = Read(first, 3, 2);
            lines.Add($"centre (3,2): expected {centre.Color} got {got}");
            if (got != centre.Color)
            {
                hard.Add("centre pixel is not the centre marker byte-for-byte");
            }
            foreach (var (x, y) in new[] { (0, 0), (6, 0), (0, 4), (6, 4) })
            {
                var g = Read(first, x, y);
                lines.Add($"corner ({x},{y}) = {g} (must be clear)");
                if (!g.IsClear)
                {
                    hard.Add($"corner ({x},{y}) lies outside the 45-degree rect but is {g}");
                }
            }
            lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
        }
        EmitStrict(report, id, title, lines, hard);
    }

    /// <summary>G02/G03: C8x5 at 90 -/+ 0.01 degrees. At exactly 90 both fringe columns are
    /// fully covered (I02). A hair off 90 the boundary tilts, so each fringe column keeps the
    /// rows on one side only. If the exact-quarter-turn path ever caught a near-quarter angle,
    /// all of these rows would be covered and the clear literals would fail.</summary>
    private static void RunNearQuarterTurn(
        string id, Fixture f, double degrees, (int X, int Y)[] covered, (int X, int Y)[] clear, Report report)
    {
        var title = $"{f.Name} rotate {degrees:R} (near-quarter guard): keeps the general trig path";
        var lines = new List<string>();
        var hard = new List<string>();
        if (f.W != 8 || f.H != 5)
        {
            hard.Add("HARNESS: near-quarter literals are written for C8x5");
            EmitStrict(report, id, title, lines, hard);
            return;
        }
        if (ApplyChecked(f, new SpritePlacement(1.0, 0.0, 0.0, degrees), hard, lines) is { } first)
        {
            for (var y = 0; y < f.H; y++)
            {
                foreach (var x in new[] { 0, 7 })
                {
                    if (!Read(first, x, y).IsClear)
                    {
                        hard.Add($"({x},{y}) lies wholly outside the rotated rect but is {Read(first, x, y)}");
                    }
                }
            }
            foreach (var (x, y) in covered)
            {
                var g = Read(first, x, y);
                lines.Add($"({x},{y}) = {g} (must be covered)");
                if (g.IsClear)
                {
                    hard.Add($"({x},{y}) should be inside the tilted rect but is clear");
                }
            }
            foreach (var (x, y) in clear)
            {
                var g = Read(first, x, y);
                lines.Add($"({x},{y}) = {g} (must be clear)");
                if (!g.IsClear)
                {
                    hard.Add($"({x},{y}) should be outside the tilted rect but is {g}: was this angle snapped to 90?");
                }
            }
            lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
        }
        EmitStrict(report, id, title, lines, hard);
    }

    /// <summary>G04: A7x5, +0.5 px offset, rotate 360. A full turn must stay on the rotated
    /// (bilinear) path and must NOT be normalised into the translation path, which would snap
    /// +0.5 px to 0 (I01) and return the input bytes. With exact coefficients the rotated path
    /// reads srcX = x - 0.5, srcY = y, so alpha is floor((a0 + a1) / 2) and each colour is
    /// floor((a0*c0 + a1*c1) / (a0 + a1)) over S(x-1,y) and S(x,y), with S(-1,y) = (0,0,0,0) —
    /// computed here in integers.</summary>
    private static void RunFullTurnHalfPixel(Fixture f, Report report)
    {
        const string id = "G04";
        var title = $"{f.Name} +0.5px then rotate 360: full turn keeps bilinear sampling (not translation)";
        var lines = new List<string>();
        var hard = new List<string>();
        Rgba S(int x, int y) => x < 0 ? new Rgba(0, 0, 0, 0) : f.ColorAt(x, y);
        Rgba Expect(int x, int y)
        {
            var p = S(x - 1, y);
            var q = S(x, y);
            var a = p.A + q.A;
            byte Colour(int pc, int qc) => (byte)(a == 0 ? 0 : (p.A * pc + q.A * qc) / a);
            return new Rgba(Colour(p.R, q.R), Colour(p.G, q.G), Colour(p.B, q.B), (byte)(a / 2));
        }

        // Hand-written cross-checks (A7x5: R(0,0) = (220,30,40,255), background (90,90,90,255),
        // M(3,2) = (200,40,200,128)): (0,0) = half-covered R = (220,30,40,127);
        // (3,2) = background and M weighted 255:128 = (126,73,126,191).
        foreach (var (x, y, want) in new[] { (0, 0, new Rgba(220, 30, 40, 127)), (3, 2, new Rgba(126, 73, 126, 191)) })
        {
            if (Expect(x, y) != want)
            {
                hard.Add($"HARNESS: G04 oracle ({x},{y}) = {Expect(x, y)}, hand-written {want}");
            }
        }
        if (hard.Count > 0)
        {
            EmitStrict(report, id, title, lines, hard);
            return;
        }

        if (ApplyChecked(f, new SpritePlacement(1.0, 0.5 / f.W, 0.0, 360.0), hard, lines) is { } first)
        {
            var mismatches = new List<string>();
            var equalsInput = true;
            for (var y = 0; y < f.H; y++)
            {
                for (var x = 0; x < f.W; x++)
                {
                    var got = Read(first, x, y);
                    if (got != f.ColorAt(x, y))
                    {
                        equalsInput = false;
                    }
                    if (got != Expect(x, y))
                    {
                        mismatches.Add($"({x},{y}): expected {Expect(x, y)} got {got}");
                    }
                }
            }
            lines.Add($"pixels: {f.W * f.H - mismatches.Count} exact, {mismatches.Count} mismatched (of {f.W * f.H})");
            foreach (var m in mismatches.Take(DetailLimit))
            {
                lines.Add("mismatch " + m);
            }
            if (mismatches.Count > DetailLimit)
            {
                lines.Add($"... {mismatches.Count - DetailLimit} more mismatch(es)");
            }
            if (equalsInput)
            {
                hard.Add("output equals the input bytes: the full turn was treated as a snapped translation");
            }
            if (mismatches.Count > 0)
            {
                hard.Add($"{mismatches.Count} pixel(s) differ from the half-pixel average");
            }
            lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
        }
        EmitStrict(report, id, title, lines, hard);
    }

    // ------------------------------------------------------------------------------------
    // Scaled cases: exact rational back-map oracle (D01-D09, U01-U10) and its check (O01)
    // ------------------------------------------------------------------------------------

    /// <summary>Exact inverse of the documented transform for the canvas pixel centre
    /// p = (x+1/2, y+1/2): u = C + R_-q (p - C), s = (u - (dx,dy)) / k, with k = kn/kd and
    /// C = (dx + kW/2, dy + kH/2). Every term is scaled by 2*kd so it is an integer, and s is
    /// returned as numerators over Den = 2*kn. No floating point, no trig, no production code.</summary>
    private static (long X, long Y, long Den) BackMap(
        int w, int h, int kn, int kd, int dx, int dy, int quarterTurnsCw, int x, int y)
    {
        var cx = 2L * kd * dx + (long)kn * w;
        var cy = 2L * kd * dy + (long)kn * h;
        var rx = kd * (2L * x + 1) - cx;
        var ry = kd * (2L * y + 1) - cy;
        for (var i = 0; i < quarterTurnsCw; i++)
        {
            (rx, ry) = (ry, -rx); // undoes one clockwise quarter turn (x, y) -> (-y, x)
        }
        return (cx + rx - 2L * kd * dx, cy + ry - 2L * kd * dy, 2L * kn);
    }

    /// <summary>Source indices on one axis whose pixel centres lie STRICTLY within
    /// r = max(1, m/2) of s, where k = 1/m. In numerator units that is
    /// |(2i+1)*kn - num| &lt; max(2*kn, kd). Strict, because a bilinear neighbour at distance
    /// exactly r has weight 0. Indices outside 0..size-1 are returned (edge contact).</summary>
    private static List<int> SupportAxis(long num, int kn, int kd, int size)
    {
        var reach = Math.Max(2L * kn, kd);
        var result = new List<int>();
        for (var i = -reach - 1; i <= size + reach; i++)
        {
            if (Math.Abs((2 * i + 1) * kn - num) < reach)
            {
                result.Add((int)i);
            }
        }
        return result;
    }

    private static ScaledOracle BackMapOracle(ScaledCase k)
    {
        var f = k.Fixture;
        var q = QuarterTurnsCw(k.Degrees);
        var hasClear = f.HasClearPixel;
        var o = new ScaledOracle(f.W * f.H);
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var i = y * f.W + x;
                var (nx, ny, den) = BackMap(f.W, f.H, k.Kn, k.Kd, k.Dx, k.Dy, q, x, y);
                var open = nx > 0 && nx < den * f.W && ny > 0 && ny < den * f.H;
                var closed = nx >= 0 && nx <= den * f.W && ny >= 0 && ny <= den * f.H;
                if (closed && !open)
                {
                    o.Problems.Add($"({x},{y}) back-maps exactly onto the source edge (s = {nx}/{den}, {ny}/{den}); " +
                                   "coverage there is a tie and is not claimed");
                }
                if (!open)
                {
                    o.Kind[i] = Expect.Clear;
                    continue;
                }
                if (k.Values == ValuePolicy.GeometryOnly)
                {
                    o.Kind[i] = Expect.Positive;
                    continue;
                }
                var xs = SupportAxis(nx, k.Kn, k.Kd, f.W);
                var ys = SupportAxis(ny, k.Kn, k.Kd, f.H);
                if (xs.Any(sx => sx < 0 || sx >= f.W) || ys.Any(sy => sy < 0 || sy >= f.H))
                {
                    // Translation clamps to the edge here, the rotated path reads zero: alpha > 0
                    // is all both share, and only when no source pixel is itself clear.
                    o.Kind[i] = hasClear ? Expect.Unchecked : Expect.Edge;
                    continue;
                }
                var support = (from sy in ys from sx in xs select f.ColorAt(sx, sy)).ToList();
                var exactArithmetic = k.Values != ValuePolicy.CentreHits ||
                                      (nx % den == k.Kn && ny % den == k.Kn); // s = i + 1/2 on both axes
                if (exactArithmetic && support.All(c => c == support[0]))
                {
                    o.Kind[i] = Expect.Exact;
                    o.Value[i] = support[0];
                }
                else if (k.Values == ValuePolicy.Dyadic)
                {
                    o.Kind[i] = hasClear ? Expect.Unchecked : Expect.Bounded;
                    o.Support[i] = support;
                }
                else
                {
                    o.Kind[i] = Expect.Positive;
                }
            }
        }
        return o;
    }

    private static SpritePlacement ScaledPlacement(ScaledCase k) =>
        new((double)k.Kn / k.Kd, (double)k.Dx / k.Fixture.W, (double)k.Dy / k.Fixture.H, k.Degrees);

    /// <summary>The case must fit its exactness rules, and every hand-written value must match
    /// the oracle, before production is called.</summary>
    private static List<string> ScaledSelfCheck(ScaledCase k, ScaledOracle o)
    {
        var f = k.Fixture;
        var problems = new List<string>(o.Problems);
        var p = ScaledPlacement(k);

        var policyFits = k.Values switch
        {
            ValuePolicy.Dyadic => int.IsPow2(k.Kn) && int.IsPow2(k.Kd),
            ValuePolicy.ThirdBox => k.Kn == 1 && k.Kd == 3 && !k.IsRotation,
            ValuePolicy.CentreHits => k.Kn == 3 && k.Kd == 1 && k.IsRotation,
            _ => true,
        };
        if (!policyFits)
        {
            problems.Add($"value policy {k.Values} does not fit {k.ScaleText} on the " +
                         $"{(k.IsRotation ? "rotated" : "translation")} path");
        }
        if (k.IsRotation)
        {
            // The rotated path uses the offset unrounded, so it must be exact in binary.
            if (p.OffsetX * f.W != k.Dx || p.OffsetY * f.H != k.Dy)
            {
                problems.Add("offset fraction does not reproduce the whole-pixel offset exactly");
            }
        }
        else
        {
            if (k.Kn * f.W % k.Kd != 0 || k.Kn * f.H % k.Kd != 0)
            {
                problems.Add("k*W or k*H is not a whole number of pixels");
            }
            else if ((int)Math.Round(f.W * p.Scale) != k.Kn * f.W / k.Kd ||
                     (int)Math.Round(f.H * p.Scale) != k.Kn * f.H / k.Kd)
            {
                problems.Add("the scaled size would not round to k*W x k*H");
            }
            if ((int)Math.Round(p.OffsetX * f.W) != k.Dx || (int)Math.Round(p.OffsetY * f.H) != k.Dy)
            {
                problems.Add("offset fraction does not round to the whole-pixel offset");
            }
        }

        var hand = new Dictionary<(int X, int Y), Rgba>();
        foreach (var (cell, area) in k.Exact)
        {
            if (!f.Legend.TryGetValue(cell, out var colour))
            {
                problems.Add($"exact cell '{cell}' is not in the legend");
                continue;
            }
            for (var y = area.Y0; y <= area.Y1; y++)
            {
                for (var x = area.X0; x <= area.X1; x++)
                {
                    if (!hand.TryAdd((x, y), colour))
                    {
                        problems.Add($"hand-written exact pixel ({x},{y}) is listed twice");
                    }
                }
            }
        }

        int coverDisagree = 0, exactDisagree = 0;
        var counts = new int[6];
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var i = y * f.W + x;
                var kind = o.Kind[i];
                counts[(int)kind]++;
                if (k.Covered.Contains(x, y) != (kind != Expect.Clear))
                {
                    coverDisagree++;
                }
                var isHand = hand.TryGetValue((x, y), out var want);
                if (isHand != (kind == Expect.Exact) || (isHand && want != o.Value[i]))
                {
                    exactDisagree++;
                    if (exactDisagree <= DetailLimit)
                    {
                        problems.Add($"exact ({x},{y}): hand-written {(isHand ? want.ToString() : "none")} vs oracle " +
                                     $"{(kind == Expect.Exact ? o.Value[i].ToString() : kind.ToString())}");
                    }
                }
            }
        }
        if (coverDisagree > 0)
        {
            problems.Add($"hand-written covered region ({k.Covered}) disagrees with the oracle at {coverDisagree} pixel(s)");
        }
        var derived = new Tally(counts[(int)Expect.Exact], counts[(int)Expect.Bounded], counts[(int)Expect.Edge],
            counts[(int)Expect.Positive], counts[(int)Expect.Unchecked], counts[(int)Expect.Clear]);
        if (derived != k.Hand)
        {
            problems.Add($"hand-written {k.Hand} vs oracle {derived}");
        }
        return problems;
    }

    /// <summary>Null when <paramref name="got"/> lies within the support's range: alpha always,
    /// RGB only when every support pixel has the same alpha (no alpha-policy assumption).</summary>
    private static string? BoundsViolation(List<Rgba> support, Rgba got)
    {
        static bool Within(byte v, IEnumerable<byte> range) => v >= range.Min() && v <= range.Max();
        if (!Within(got.A, support.Select(c => c.A)))
        {
            return $"alpha outside [{support.Min(c => c.A)},{support.Max(c => c.A)}]";
        }
        if (support.All(c => c.A == support[0].A) &&
            !(Within(got.R, support.Select(c => c.R)) && Within(got.G, support.Select(c => c.G)) &&
              Within(got.B, support.Select(c => c.B))))
        {
            return "RGB outside the support's per-channel range (support alphas are equal)";
        }
        return null;
    }

    private static char ClassLetter(Expect e) => e switch
    {
        Expect.Clear => '.',
        Expect.Exact => 'E',
        Expect.Bounded => 'b',
        Expect.Edge => 'e',
        Expect.Positive => '+',
        _ => '?',
    };

    private static IEnumerable<string> Grid(string label, int w, int h, Func<int, int, string> cell)
    {
        yield return label;
        for (var y = 0; y < h; y++)
        {
            var sb = new StringBuilder("  ");
            for (var x = 0; x < w; x++)
            {
                sb.Append(cell(x, y).PadLeft(4));
            }
            yield return sb.ToString();
        }
    }

    private static void RunScaledCase(ScaledCase k, Report report)
    {
        var f = k.Fixture;
        var path = k.IsRotation ? "rotated" : "translation";
        var turn = k.IsRotation ? $"rotate {k.Degrees:R}" : "no rotation";
        var title = $"{f.Name} {k.ScaleText}, {turn}, offset {k.Dx:+0;-0;0},{k.Dy:+0;-0;0}px ({path} path, {k.Values})";
        var oracle = BackMapOracle(k);
        var harness = ScaledSelfCheck(k, oracle);
        if (harness.Count > 0)
        {
            report.Emit(Verdict.Fail, k.Id, title, harness.Select(h => "HARNESS: " + h));
            return;
        }

        var lines = new List<string>();
        var hard = new List<string>();
        var placement = ScaledPlacement(k);
        lines.Add($"placement: Scale={placement.Scale:R} OffsetX={placement.OffsetX:R} " +
                  $"OffsetY={placement.OffsetY:R} Rotation={placement.Rotation:R}");
        lines.Add($"hand-written and oracle agree: covered {k.Covered}; {k.Hand}");
        var src = f.Build();
        var before = (byte[])src.Pixels.Clone();
        if (!TryApplyTwice(src, placement, out var first, out var second, out var error))
        {
            hard.Add(error);
            EmitStrict(report, k.Id, title, lines, hard);
            return;
        }
        if (!CheckCommon(f.W, f.H, src, before, first, second, false, hard, lines))
        {
            EmitStrict(report, k.Id, title, lines, hard);
            return;
        }

        var met = new int[6];
        var failures = new List<string>();
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var i = y * f.W + x;
                var kind = oracle.Kind[i];
                var got = Read(first, x, y);
                var why = kind switch
                {
                    Expect.Clear => got.IsClear ? null : "uncovered, must be (0,0,0,0)",
                    Expect.Exact => got == oracle.Value[i] ? null : $"expected exactly {oracle.Value[i]}",
                    Expect.Bounded => BoundsViolation(oracle.Support[i]!, got),
                    Expect.Edge or Expect.Positive => got.A > 0 ? null : "covered, alpha must be > 0",
                    _ => null,
                };
                if (why is null)
                {
                    met[(int)kind]++;
                }
                else
                {
                    failures.Add($"({x},{y}) {kind}: got {got}, {why}");
                }
            }
        }

        lines.Add($"met: exact {met[(int)Expect.Exact]}/{k.Hand.Exact}, bounded {met[(int)Expect.Bounded]}/{k.Hand.Bounded}, " +
                  $"edge alpha>0 {met[(int)Expect.Edge]}/{k.Hand.Edge}, alpha>0 {met[(int)Expect.Positive]}/{k.Hand.Positive}, " +
                  $"clear {met[(int)Expect.Clear]}/{k.Hand.Clear}, unchecked {k.Hand.Unchecked}");
        foreach (var m in failures.Take(DetailLimit))
        {
            lines.Add("violation " + m);
        }
        if (failures.Count > DetailLimit)
        {
            lines.Add($"... {failures.Count - DetailLimit} more violation(s)");
        }
        if (failures.Count > 0)
        {
            hard.Add($"{failures.Count} pixel(s) violate their expectation");
        }
        lines.AddRange(Grid("classes (E exact, b bounded, e edge alpha>0, + alpha>0, ? unchecked, . clear):",
            f.W, f.H, (x, y) => ClassLetter(oracle.Kind[y * f.W + x]).ToString()));
        if (hard.Count > 0)
        {
            lines.AddRange(Grid("actual alpha:", f.W, f.H,
                (x, y) => Read(first, x, y).A.ToString(CultureInfo.InvariantCulture)));
        }
        EmitStrict(report, k.Id, title, lines, hard);
    }

    /// <summary>O01: at k = 1 the back-map must reproduce the forward map on every T/R/N case:
    /// the same covered pixels, each mapping onto the centre of the very source pixel the
    /// forward map sent there. Harness against harness; production is not called.</summary>
    private static void RunBackMapCrossCheck(IReadOnlyList<Case> cases, Report report)
    {
        var lines = new List<string>();
        var hard = new List<string>();
        var pixels = 0;
        foreach (var k in cases)
        {
            var f = k.Fixture;
            var q = QuarterTurnsCw(k.Degrees);
            var forward = Forward(f, k.Dx, k.Dy, q);
            var bad = 0;
            for (var y = 0; y < f.H; y++)
            {
                for (var x = 0; x < f.W; x++)
                {
                    var i = y * f.W + x;
                    var (nx, ny, den) = BackMap(f.W, f.H, 1, 1, k.Dx, k.Dy, q, x, y); // den = 2: s = n/2
                    var covered = nx > 0 && nx < den * f.W && ny > 0 && ny < den * f.H;
                    (int X, int Y)? centre = covered && (nx & 1) == 1 && (ny & 1) == 1
                        ? ((int)(nx / 2), (int)(ny / 2)) // s = i + 1/2  <=>  n = 2i + 1
                        : null;
                    if (covered != forward.Covered[i] || (covered && !Equals(centre, forward.Source[i])))
                    {
                        bad++;
                    }
                    pixels++;
                }
            }
            if (bad > 0)
            {
                hard.Add($"{k.Id}: back-map and forward map disagree at {bad} pixel(s)");
            }
        }
        lines.Add($"{cases.Count} T/R/N cases, {pixels} canvas pixels compared");
        EmitStrict(report, "O01", "back-map oracle at k = 1 agrees with the forward-map oracle on every T/R/N case",
            lines, hard);
    }

    // ------------------------------------------------------------------------------------
    // Sampling regressions U11 (x2 translation: interior weights) and D10 (x1/2 rotated:
    // four-pixel averages). Added after the 73-check run; measured in the 75-check run.
    // Integers only; no production routine is used as an oracle. Derivations: README
    // "Sampling regressions".
    // ------------------------------------------------------------------------------------

    /// <summary>One axis of a bilinear sample at q/4 in production's pixel-index convention
    /// (source pixel i is centred at i): taps (i0, 4 - f) and (i0 + 1, f) in quarters, where
    /// i0 = floor(q / 4) and f = q - 4*i0 is 0..3. Integer floor division only.</summary>
    private static (int I0, int W0, int I1, int W1) QuarterTaps(long q)
    {
        var i0 = q >= 0 ? q / 4 : (q - 3) / 4;
        var frac = q - 4 * i0;
        return ((int)i0, (int)(4 - frac), (int)(i0 + 1), (int)frac);
    }

    /// <summary>Straight-alpha bilinear sample at (qx/4, qy/4) with the truncating byte cast:
    /// each channel is floor(sum(wx*wy*S) / 16), all in integers. Null when a tap with a
    /// non-zero weight lies outside the source: U11 and D10 never claim an edge policy.</summary>
    private static Rgba? QuarterBilinear(Fixture f, long qx, long qy)
    {
        var (x0, wx0, x1, wx1) = QuarterTaps(qx);
        var (y0, wy0, y1, wy1) = QuarterTaps(qy);
        int r = 0, g = 0, b = 0, a = 0;
        foreach (var (sx, sy, w) in new[]
                 {
                     (x0, y0, wx0 * wy0), (x1, y0, wx1 * wy0), (x0, y1, wx0 * wy1), (x1, y1, wx1 * wy1),
                 })
        {
            if (w == 0)
            {
                continue;
            }
            if (sx < 0 || sy < 0 || sx >= f.W || sy >= f.H)
            {
                return null;
            }
            var c = f.ColorAt(sx, sy);
            r += w * c.R;
            g += w * c.G;
            b += w * c.B;
            a += w * c.A;
        }
        return new Rgba((byte)(r / 16), (byte)(g / 16), (byte)(b / 16), (byte)(a / 16));
    }

    /// <summary>U11: Q4x4 at scale 2, no rotation, offset -1,-1 px (translation path: a
    /// bilinear upscale to 8x8, then a whole-pixel copy). Canvas index i shows scaled pixel
    /// s = i + 1, whose documented sample point is (s + 1/2)/2 - 1/2 = (2s - 1)/4 source pixels.
    /// Every tap lies inside the source (no clamp), with 3/4 on the nearer pixel and 1/4 on the
    /// other, so each channel is floor((9a + 3b + 3c + d) / 16). The hypothetical half-pixel
    /// regression x*xRatio samples s/2 = 2s/4 instead; the harness derives that too, to prove
    /// the fixture would expose it before production is called.</summary>
    private static void RunUpscaleInteriorWeights(Fixture f, Report report)
    {
        const string id = "U11";
        const int dx = -1, dy = -1;
        var title = $"{f.Name} x2, no rotation, offset {dx},{dy}px (translation path): interior bilinear " +
                    "(9a+3b+3c+d)/16, byte-exact";
        var lines = new List<string>();
        var hard = new List<string>();
        if (f.W != 4 || f.H != 4)
        {
            hard.Add("HARNESS: U11 literals are written for Q4x4");
            EmitStrict(report, id, title, lines, hard);
            return;
        }

        // Sample position of canvas index i in quarter source pixels: s = i - offset, q = 2s - 1.
        // The regression x*xRatio would sample q = 4 * (s / 2) = 2s.
        static long Correct(int i, int offset) => 2L * (i - offset) - 1;
        static long Shifted(int i, int offset) => 2L * (i - offset);

        // Hand-written taps for offset -1 (W = H and dx = dy, so one table serves both axes):
        //   canvas 0: q 1 -> 3/4 on 0, 1/4 on 1      canvas 1: q 3 -> 1/4 on 0, 3/4 on 1
        //   canvas 2: q 5 -> 3/4 on 1, 1/4 on 2      canvas 3: q 7 -> 1/4 on 1, 3/4 on 2
        // All taps are in 0..2, so no canvas pixel reaches Resample's edge clamp.
        var axis = new (int Near, int Far)[] { (0, 1), (1, 0), (1, 2), (2, 1) };
        for (var i = 0; i < 4; i++)
        {
            foreach (var (name, q) in new[] { ("x", Correct(i, dx)), ("y", Correct(i, dy)) })
            {
                var (i0, w0, i1, w1) = QuarterTaps(q);
                (int Near, int Far)? derived = (w0, w1) switch
                {
                    (3, 1) => (i0, i1),
                    (1, 3) => (i1, i0),
                    _ => null,
                };
                if (!Equals(derived, axis[i]))
                {
                    var got = derived is { } t ? $"near {t.Near}, far {t.Far}" : $"weights {w0}/{w1} on {i0}/{i1}";
                    hard.Add($"HARNESS: {name} taps of canvas {i}: hand-written near {axis[i].Near}, far " +
                             $"{axis[i].Far}; derived {got}");
                }
            }
        }

        static byte Mix(int near, int otherColumn, int otherRow, int diagonal) =>
            (byte)((9 * near + 3 * otherColumn + 3 * otherRow + diagonal) / 16);
        Rgba Expected(int x, int y)
        {
            var (nx, fx) = axis[x];
            var (ny, fy) = axis[y];
            var a = f.ColorAt(nx, ny); // nearest on both axes: 9/16
            var b = f.ColorAt(fx, ny); // other column:          3/16
            var c = f.ColorAt(nx, fy); // other row:             3/16
            var d = f.ColorAt(fx, fy); // diagonal:              1/16
            return new Rgba(Mix(a.R, b.R, c.R, d.R), Mix(a.G, b.G, c.G, d.G),
                Mix(a.B, b.B, c.B, d.B), Mix(a.A, b.A, c.A, d.A));
        }

        // Hand-written bytes (Q4x4: R(0,0) = (220,30,40,255), G(1,0) = (30,200,60,255),
        // B(0,1) = (40,60,230,255), Y(1,1) = (240,220,30,255), O(2,1) = (250,140,20,255),
        // grey (2,0) = (90,90,90,255)):
        //   (1,1): a=Y b=B c=G d=R. R (2160+120+90+220)/16 = 2590/16 = 161.875 -> 161;
        //          G (1980+180+600+30)/16 = 2790/16 = 174.375 -> 174; B (270+690+180+40)/16 =
        //          1180/16 = 73.75 -> 73; A 4080/16 = 255.                  => (161,174,73,255)
        //   (2,1): a=Y b=O c=G d=grey. R (2160+750+90+90)/16 = 3090/16 = 193.125 -> 193;
        //          G (1980+420+600+90)/16 = 3090/16 -> 193; B (270+60+180+90)/16 = 600/16 =
        //          37.5 -> 37; A 255.                                       => (193,193,37,255)
        //   Under x*xRatio, (1,1) samples q = (4,4): exactly source (1,1) = Y (240,220,30,255).
        foreach (var (x, y, want) in new[]
                 {
                     (1, 1, new Rgba(161, 174, 73, 255)), (2, 1, new Rgba(193, 193, 37, 255)),
                 })
        {
            if (Expected(x, y) != want)
            {
                hard.Add($"HARNESS: U11 oracle ({x},{y}) = {Expected(x, y)}, hand-written {want}");
            }
        }
        var handShifted = new Rgba(240, 220, 30, 255);
        if (QuarterBilinear(f, Shifted(1, dx), Shifted(1, dy)) != handShifted)
        {
            hard.Add($"HARNESS: x*xRatio sampling at (1,1) is not the hand-written {handShifted}");
        }
        var sensitive = 0;
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                // Second derivation: generic quarter taps must reproduce the 9/3/3/1 formula.
                if (QuarterBilinear(f, Correct(x, dx), Correct(y, dy)) != Expected(x, y))
                {
                    hard.Add($"HARNESS: ({x},{y}) generic taps disagree with (9a+3b+3c+d)/16");
                }
                if (QuarterBilinear(f, Shifted(x, dx), Shifted(y, dy)) is not { } shifted)
                {
                    hard.Add($"HARNESS: ({x},{y}) x*xRatio sampling leaves the source");
                }
                else if (shifted != Expected(x, y))
                {
                    sensitive++;
                }
            }
        }
        if (sensitive == 0)
        {
            hard.Add("HARNESS: the fixture cannot tell x*xRatio sampling from the documented sampling");
        }

        var placement = new SpritePlacement(2.0, (double)dx / f.W, (double)dy / f.H, 0.0);
        if ((int)Math.Round(f.W * placement.Scale) != 2 * f.W || (int)Math.Round(f.H * placement.Scale) != 2 * f.H ||
            (int)Math.Round(placement.OffsetX * f.W) != dx || (int)Math.Round(placement.OffsetY * f.H) != dy)
        {
            hard.Add("HARNESS: scaled size or offset would not round to 8x8 at -1,-1 px");
        }
        if (hard.Count > 0)
        {
            EmitStrict(report, id, title, lines, hard);
            return;
        }
        lines.Add("oracle: all 16 canvas pixels interior; taps per axis (near 3/4, far 1/4): " +
                  string.Join(" ", axis.Select((t, i) => $"{i}->({t.Near},{t.Far})")) +
                  $"; hand-written (1,1) and (2,1) agree; {sensitive} of 16 pixels would differ under x*xRatio");

        if (ApplyChecked(f, placement, hard, lines) is { } first)
        {
            var mismatches = new List<string>();
            var asShifted = 0;
            for (var y = 0; y < f.H; y++)
            {
                for (var x = 0; x < f.W; x++)
                {
                    var got = Read(first, x, y);
                    var want = Expected(x, y);
                    if (got != want)
                    {
                        mismatches.Add($"({x},{y}): expected {want} got {got}");
                        if (QuarterBilinear(f, Shifted(x, dx), Shifted(y, dy)) == got)
                        {
                            asShifted++;
                        }
                    }
                }
            }
            lines.Add($"(1,1) = {Read(first, 1, 1)}, expected (161,174,73,255); (2,1) = {Read(first, 2, 1)}, " +
                      "expected (193,193,37,255)");
            lines.Add($"pixels: {f.W * f.H - mismatches.Count} exact, {mismatches.Count} mismatched (of {f.W * f.H})");
            foreach (var m in mismatches.Take(DetailLimit))
            {
                lines.Add("mismatch " + m);
            }
            if (mismatches.Count > DetailLimit)
            {
                lines.Add($"... {mismatches.Count - DetailLimit} more mismatch(es)");
            }
            if (mismatches.Count > 0)
            {
                lines.Add($"{asShifted} mismatched pixel(s) equal the x*xRatio (half-pixel shifted) sampling");
                hard.Add($"{mismatches.Count} pixel(s) differ from the (9a+3b+3c+d)/16 interior weights");
            }
        }
        EmitStrict(report, id, title, lines, hard);
    }

    /// <summary>D10: Q4x4 at scale 1/2, rotate +90 (one clockwise quarter turn), offset +1,+2 px
    /// (rotated path). The placed rect is [1,3] x [2,4] with centre (2,3). Every covered canvas
    /// centre back-maps to a source pixel CORNER s (both coordinates integers), i.e. production's
    /// srcX = s - 1/2 with fx = fy = 1/2, so each channel is floor((p00 + p10 + p01 + p11) / 4) of
    /// the 2x2 quad around s. Subtracting the 1/2 before dividing by the scale would sample
    /// s - 1 instead: exactly the quad's top-left pixel.</summary>
    private static void RunHalfScaleQuarterTurnAverages(Fixture f, Report report)
    {
        const string id = "D10";
        const int dx = 1, dy = 2;
        const double degrees = 90;
        var title = $"{f.Name} x1/2, rotate +90, offset +{dx},+{dy}px (rotated path): four-pixel averages, byte-exact";
        var lines = new List<string>();
        var hard = new List<string>();
        if (f.W != 4 || f.H != 4)
        {
            hard.Add("HARNESS: D10 literals are written for Q4x4");
            EmitStrict(report, id, title, lines, hard);
            return;
        }

        // Hand-written geometry: s = (2y - 3, 5 - 2x) in continuous source coordinates
        // (production srcX = 2y - 3.5, srcY = 4.5 - 2x). Covered iff 0 < s < 4 on both axes:
        // x in {1,2}, y in {2,3}. Uncovered rows/columns miss by at least 1 px (s = -3, -1, 5,
        // -1), so no pixel is an edge tie. Quad = source pixels (s-1 .. s) on each axis; +90 sends
        // the source's top-left quad to the rotated rect's top-right, (2,2).
        //   canvas (1,2): s (1,3) quad TL (0,2): g K g g -> R 290/4 = 72.5 -> 72, G 360/4 = 90,
        //                 B 370/4 = 92.5 -> 92                            => (72,90,92,255)
        //   canvas (2,2): s (1,1) quad TL (0,0): R G B Y -> R 530/4 = 132.5 -> 132,
        //                 G 510/4 = 127.5 -> 127, B 360/4 = 90           => (132,127,90,255)
        //   canvas (1,3): s (3,3) quad TL (2,2): g g g W -> 520/4 = 130 each => (130,130,130,255)
        //   canvas (2,3): s (3,1) quad TL (2,0): g g O g -> R 520/4 = 130, G 410/4 = 102.5 -> 102,
        //                 B 290/4 = 72.5 -> 72                            => (130,102,72,255)
        //   Alpha: 4*255/4 = 255 everywhere covered.
        // With the 1/2 subtracted before the division the four pixels would read their quad's
        // top-left: R, g, g, g. All four differ from the averages.
        var handCovered = new Rect(1, 2, 2, 3);
        var hand = new Dictionary<(int X, int Y), ((int X, int Y) Quad, Rgba Value)>
        {
            [(1, 2)] = ((0, 2), new Rgba(72, 90, 92, 255)),
            [(2, 2)] = ((0, 0), new Rgba(132, 127, 90, 255)),
            [(1, 3)] = ((2, 2), new Rgba(130, 130, 130, 255)),
            [(2, 3)] = ((2, 0), new Rgba(130, 102, 72, 255)),
        };
        var handRegressionAt22 = new Rgba(220, 30, 40, 255);
        const int handSensitive = 4;

        var quarter = QuarterTurnsCw(degrees);
        var expected = new Rgba[f.W * f.H]; // default (0,0,0,0): uncovered must be clear
        var shiftedAt = new Rgba?[f.W * f.H];
        var coverDisagree = 0;
        var sensitive = 0;
        for (var y = 0; y < f.H; y++)
        {
            for (var x = 0; x < f.W; x++)
            {
                var i = y * f.W + x;
                var (nx, ny, den) = BackMap(f.W, f.H, 1, 2, dx, dy, quarter, x, y); // s = n / den, den = 2
                var open = nx > 0 && nx < den * f.W && ny > 0 && ny < den * f.H;
                var closed = nx >= 0 && nx <= den * f.W && ny >= 0 && ny <= den * f.H;
                if (closed && !open)
                {
                    hard.Add($"HARNESS: ({x},{y}) back-maps onto the source edge; coverage would be a tie");
                }
                if (open != handCovered.Contains(x, y))
                {
                    coverDisagree++;
                }
                if (!open)
                {
                    continue;
                }
                if (nx % den != 0 || ny % den != 0)
                {
                    hard.Add($"HARNESS: ({x},{y}) back-maps to ({nx}/{den}, {ny}/{den}), not a pixel corner");
                    continue;
                }
                var sx = (int)(nx / den);
                var sy = (int)(ny / den);

                // Independent forward check, in quarter pixels: the documented transform sends
                // source point s to u = d + s/2, then p = C + R(u - C), C = d + (W/4, H/4), with
                // R the clockwise screen turn (a, b) -> (-b, a). The corner must land on this
                // canvas pixel's centre (4x + 2, 4y + 2).
                long ux4 = 4L * dx + 2L * sx, uy4 = 4L * dy + 2L * sy;
                long cx4 = 4L * dx + f.W, cy4 = 4L * dy + f.H;
                if (cx4 - (uy4 - cy4) != 4L * x + 2 || cy4 + (ux4 - cx4) != 4L * y + 2)
                {
                    hard.Add($"HARNESS: ({x},{y}) forward map of corner ({sx},{sy}) does not return to its centre");
                }

                var p00 = f.ColorAt(sx - 1, sy - 1);
                var p10 = f.ColorAt(sx, sy - 1);
                var p01 = f.ColorAt(sx - 1, sy);
                var p11 = f.ColorAt(sx, sy);
                expected[i] = new Rgba(
                    (byte)((p00.R + p10.R + p01.R + p11.R) / 4), (byte)((p00.G + p10.G + p01.G + p11.G) / 4),
                    (byte)((p00.B + p10.B + p01.B + p11.B) / 4), (byte)((p00.A + p10.A + p01.A + p11.A) / 4));

                // Second derivation: production's srcX = s - 1/2 is q = 4s - 2 quarters (taps 2/2).
                if (QuarterBilinear(f, 4L * sx - 2, 4L * sy - 2) != expected[i])
                {
                    hard.Add($"HARNESS: ({x},{y}) generic taps disagree with the four-pixel average");
                }
                // The regression samples s - 1, q = 4s - 4: the quad's top-left pixel alone.
                shiftedAt[i] = QuarterBilinear(f, 4L * sx - 4, 4L * sy - 4);
                if (shiftedAt[i] != expected[i])
                {
                    sensitive++;
                }

                if (!hand.TryGetValue((x, y), out var h))
                {
                    hard.Add($"HARNESS: ({x},{y}) is covered but has no hand-written quad");
                }
                else if (h.Quad != (sx - 1, sy - 1) || h.Value != expected[i])
                {
                    hard.Add($"HARNESS: ({x},{y}) hand-written quad TL ({h.Quad.X},{h.Quad.Y}) {h.Value}, oracle " +
                             $"({sx - 1},{sy - 1}) {expected[i]}");
                }
            }
        }
        if (coverDisagree > 0)
        {
            hard.Add($"HARNESS: hand-written covered region ({handCovered}) disagrees with the oracle at " +
                     $"{coverDisagree} pixel(s)");
        }
        if (shiftedAt[2 * f.W + 2] != handRegressionAt22)
        {
            hard.Add($"HARNESS: regression sampling at (2,2) is not the hand-written {handRegressionAt22}");
        }
        if (sensitive != handSensitive)
        {
            hard.Add($"HARNESS: {sensitive} covered pixel(s) would change under the regression, hand-written {handSensitive}");
        }

        var placement = new SpritePlacement(0.5, (double)dx / f.W, (double)dy / f.H, degrees);
        if (placement.OffsetX * f.W != dx || placement.OffsetY * f.H != dy)
        {
            hard.Add("HARNESS: offset fraction does not reproduce the whole-pixel offset exactly");
        }
        if (hard.Count > 0)
        {
            EmitStrict(report, id, title, lines, hard);
            return;
        }
        lines.Add($"oracle: covered {handCovered}, each a four-pixel average of the quad around a source corner; " +
                  $"hand-written quads and bytes agree; forward map returns every corner to its centre; " +
                  $"{sensitive} of 4 covered pixels would differ with -0.5 applied before the division");

        if (ApplyChecked(f, placement, hard, lines) is { } first)
        {
            var mismatches = new List<string>();
            var asShifted = 0;
            for (var y = 0; y < f.H; y++)
            {
                for (var x = 0; x < f.W; x++)
                {
                    var i = y * f.W + x;
                    var got = Read(first, x, y);
                    if (got != expected[i])
                    {
                        var tag = handCovered.Contains(x, y) ? "" : " (uncovered: must be clear)";
                        mismatches.Add($"({x},{y}){tag}: expected {expected[i]} got {got}");
                        if (shiftedAt[i] == got)
                        {
                            asShifted++;
                        }
                    }
                }
            }
            foreach (var ((x, y), h) in hand.OrderBy(p => p.Key.Y).ThenBy(p => p.Key.X))
            {
                lines.Add($"({x},{y}) <- quad TL ({h.Quad.X},{h.Quad.Y}): got {Read(first, x, y)}, expected {h.Value}");
            }
            lines.Add($"pixels: {f.W * f.H - mismatches.Count} exact, {mismatches.Count} mismatched (of {f.W * f.H})");
            foreach (var m in mismatches.Take(DetailLimit))
            {
                lines.Add("mismatch " + m);
            }
            if (mismatches.Count > DetailLimit)
            {
                lines.Add($"... {mismatches.Count - DetailLimit} more mismatch(es)");
            }
            if (mismatches.Count > 0)
            {
                lines.Add($"{asShifted} mismatched pixel(s) equal the quad's top-left (-0.5 before the division)");
                hard.Add($"{mismatches.Count} pixel(s) differ from the four-pixel averages / clear");
                lines.AddRange(AlphaGrid("actual alpha:", f, (x, y) => Read(first, x, y)));
            }
        }
        EmitStrict(report, id, title, lines, hard);
    }

    // ------------------------------------------------------------------------------------
    // Pixel helpers (harness-owned; no RgbaImage methods are used for reading)
    // ------------------------------------------------------------------------------------

    private static Rgba Read(RgbaImage img, int x, int y)
    {
        var o = (y * img.Width + x) * 4;
        var p = img.Pixels;
        return new Rgba(p[o], p[o + 1], p[o + 2], p[o + 3]);
    }

    private static bool Matches(Oracle o, RgbaImage img)
    {
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (o.Expected[y * img.Width + x] != Read(img, x, y))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static List<(int X, int Y)> FindExact(RgbaImage img, Rgba color)
    {
        var found = new List<(int X, int Y)>();
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (Read(img, x, y) == color)
                {
                    found.Add((x, y));
                }
            }
        }
        return found;
    }

    private static int CountDifferences(byte[] a, byte[] b)
    {
        if (a.Length != b.Length)
        {
            return Math.Max(a.Length, b.Length);
        }
        var n = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                n++;
            }
        }
        return n;
    }

    private static string Fmt((int X, int Y)? p) => p is { } q ? $"({q.X},{q.Y})" : "clipped";

    private static char Letter(Fixture f, Rgba p)
    {
        if (p.IsClear)
        {
            return '.';
        }
        if (p == f.Background)
        {
            return '#';
        }
        foreach (var m in f.Markers)
        {
            if (p == m.Color)
            {
                return m.Name[0];
            }
        }
        if (Rgba.Close(p, f.Background))
        {
            return ':';
        }
        foreach (var m in f.Markers)
        {
            if (Rgba.Close(p, m.Color))
            {
                return char.ToLowerInvariant(m.Name[0]);
            }
        }
        return p.A == 255 ? '+' : '~';
    }

    private static IEnumerable<string> LetterGrid(string label, Fixture f, Func<int, int, Rgba> pixel)
    {
        yield return label;
        for (var y = 0; y < f.H; y++)
        {
            var sb = new StringBuilder("  ");
            for (var x = 0; x < f.W; x++)
            {
                sb.Append(' ').Append(Letter(f, pixel(x, y)));
            }
            yield return sb.ToString();
        }
    }

    private static IEnumerable<string> AlphaGrid(string label, Fixture f, Func<int, int, Rgba> pixel)
    {
        yield return label;
        for (var y = 0; y < f.H; y++)
        {
            var sb = new StringBuilder("  ");
            for (var x = 0; x < f.W; x++)
            {
                sb.Append(pixel(x, y).A.ToString(CultureInfo.InvariantCulture).PadLeft(4));
            }
            yield return sb.ToString();
        }
    }
}
