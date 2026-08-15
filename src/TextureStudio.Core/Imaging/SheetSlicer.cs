using TextureStudio.Core.Model;

namespace TextureStudio.Core.Imaging;

public sealed record SliceResult(string TileKey, RgbaImage Image, bool UsedFallback, double WrapError);

public static class SheetSlicer
{
    /// <summary>Slice an upscaled/redrawn sheet back into per-tile images using the manifest.
    /// Cell rectangles are mapped proportionally, then refined against the detected content
    /// bounding box so gutter pixels never leak into tile edges. Falls back to the proportional
    /// rectangle when detection disagrees with expected geometry by more than 8%.</summary>
    /// <summary>Every cell returns at the size it was composed at, which for a uniform game is
    /// the square it always was.</summary>
    public static List<SliceResult> Slice(RgbaImage sheet, SheetManifest manifest)
    {
        var bg = EstimateBackground(sheet);
        return manifest.Cells
            .Select(cell => SliceCell(sheet, bg, manifest, cell, cell.W, cell.H))
            .ToList();
    }

    /// <summary>Slice a single cell — exposed so callers on a single-threaded UI (WASM) can
    /// chunk the work with yields between cells instead of freezing for the whole sheet.</summary>
    /// <param name="targetWidth">Width the tile comes back at. Rectangular rather than one
    /// square size because a tile is whatever shape the game made it — forcing a 1x2 villager
    /// frame back into a square would undo the reason it was kept whole.</param>
    /// <param name="targetHeight">Height the tile comes back at.</param>
    public static SliceResult SliceCell(
        RgbaImage sheet, double bg, SheetManifest manifest, SheetCell cell,
        int targetWidth, int targetHeight)
    {
        var sx = (double)sheet.Width / manifest.CanvasWidth;
        var sy = (double)sheet.Height / manifest.CanvasHeight;
        {
            var cx0 = cell.X * sx;
            var cy0 = cell.Y * sy;
            var cw = cell.W * sx;
            var ch = cell.H * sy;
            // How far from its planned rectangle a cell is searched for, and how much the
            // found box may disagree before the proportional rectangle is trusted instead.
            // Matte-backed cutouts get real slack: their edges are magenta-on-canvas — the
            // strongest signal on the sheet — and a real generation drifted a row 30%
            // oversized and 35% off-centre while keeping every cell cleanly findable. The
            // gates' actual job is rejecting a MERGED detection (two cells whose gutter
            // vanished read as one ~110% oversized run), and 45/40 keeps a wide margin to
            // that while accepting everything a survivable sheet has shown. Walls keep the
            // tight tolerance: they must fill their cell exactly, so a big disagreement
            // means the detection is wrong, not the sheet.
            var loose = cell.Kind == TileKind.Cutout && !cell.Seamless;
            var sizeTol = loose ? 0.45 : 0.08;
            var reachX = cell.Seamless && !cell.SeamlessVertical ? cell.W * 0.02
                : loose ? Math.Max(manifest.GutterPx / 2.0, cell.W * 0.5)
                : manifest.GutterPx / 2.0;
            var reachY = cell.SeamlessVertical ? cell.H * 0.02
                : loose ? Math.Max(manifest.GutterPx / 2.0, cell.H * 0.5)
                : manifest.GutterPx / 2.0;
            var padX = Math.Max(2, reachX * sx);
            var padY = Math.Max(2, reachY * sy);
            var (bx0, by0, bx1, by1, found) = DetectCellBox(
                sheet, bg,
                (int)(cx0 - padX), (int)(cy0 - padY),
                (int)(cx0 + cw + padX), (int)(cy0 + ch + padY),
                cx0, cx0 + cw, cy0, cy0 + ch);
            var okW = found && Math.Abs(bx1 - bx0 - cw) < cw * sizeTol &&
                      (!loose || Math.Abs((bx0 + bx1) / 2.0 - (cx0 + cw / 2)) < cw * 0.40);
            var okH = found && Math.Abs(by1 - by0 - ch) < ch * sizeTol &&
                      (!loose || Math.Abs((by0 + by1) / 2.0 - (cy0 + ch / 2)) < ch * 0.40);
            var usedFallback = !(okW && okH);
            if (usedFallback)
            {
                bx0 = (int)Math.Round(cx0);
                by0 = (int)Math.Round(cy0);
                bx1 = (int)Math.Round(cx0 + cw);
                by1 = (int)Math.Round(cy0 + ch);
            }
            // Seamless runs: butted neighbours have no gutter to detect, so the butted
            // axis slices by exact proportion — horizontal for a left/right run, vertical
            // for a stacked one — while the free axis keeps its detection.
            if (cell.Seamless && !usedFallback)
            {
                if (cell.SeamlessVertical)
                {
                    by0 = (int)Math.Round(cy0);
                    by1 = (int)Math.Round(cy0 + ch);
                }
                else
                {
                    bx0 = (int)Math.Round(cx0);
                    bx1 = (int)Math.Round(cx0 + cw);
                }
            }
            // Trim the antialiased blend between the cell and the sheet's boundary off
            // detected sprite boxes — those mixed pixels survive keying as a dark
            // hairline on the tile edges. Sprite art is inset, so nothing real is lost.
            if (!usedFallback && cell.Kind == TileKind.Cutout)
            {
                var erode = Math.Clamp((int)Math.Round((bx1 - bx0) * 0.004), 1, 6);
                bx0 += erode;
                bx1 -= erode;
                by0 += erode;
                by1 -= erode;
            }
            var crop = sheet.Crop(Math.Max(0, bx0), Math.Max(0, by0),
                Math.Min(sheet.Width, bx1) - Math.Max(0, bx0),
                Math.Min(sheet.Height, by1) - Math.Max(0, by0));
            var tile = ToTargetTile(crop, cell, targetWidth, targetHeight);
            return new SliceResult(cell.TileKey, tile, usedFallback, WrapError(tile));
        }
    }

    /// <summary>Bring a sliced crop to the target size. Walls remap exactly (they must fill
    /// their cell). Sprite crops whose aspect disagrees with the target are fitted aspect-true
    /// and centered on a magenta matte canvas instead — squishing character art distorts it, and
    /// the matte padding keys away downstream.
    ///
    /// The comparison is against the <i>target's</i> aspect, not against square: a 1x2 tile's
    /// crop being twice as tall as it is wide is the shape it should be, and treating that as
    /// skew would matte away half of every villager.</summary>
    private static RgbaImage ToTargetTile(RgbaImage crop, SheetCell cell, int targetWidth, int targetHeight) =>
        FitToTarget(crop, cell.Kind, targetWidth, targetHeight);

    /// <summary>Public seam for the manual slicer, which cuts by user-placed lines rather
    /// than a manifest cell but needs the same aspect-true landing.</summary>
    public static RgbaImage FitToTarget(RgbaImage crop, TileKind kind, int targetWidth, int targetHeight)
    {
        var isCutout = kind == TileKind.Cutout;
        var cropAspect = (double)crop.Width / crop.Height;
        var targetAspect = (double)targetWidth / targetHeight;
        var aspectSkew = Math.Abs(cropAspect - targetAspect) / Math.Max(cropAspect, targetAspect);
        if (!isCutout || aspectSkew < 0.02)
        {
            return crop.Resample(targetWidth, targetHeight);
        }
        var scale = Math.Min((double)targetWidth / crop.Width, (double)targetHeight / crop.Height);
        var w = Math.Max(1, (int)Math.Round(crop.Width * scale));
        var h = Math.Max(1, (int)Math.Round(crop.Height * scale));
        var scaled = crop.Resample(w, h);
        var canvas = new RgbaImage(targetWidth, targetHeight);
        // Match the crop's background: pre-keyed (transparent-corner) sheets pad
        // transparent; opaque sheets pad magenta so the keyer strips it as matte.
        if (crop.Pixels[3] != 0 || crop.Pixels[(crop.Width - 1) * 4 + 3] != 0)
        {
            canvas.Fill(255, 0, 255);
        }
        canvas.Paste(scaled, (targetWidth - w) / 2, (targetHeight - h) / 2);
        return canvas;
    }

    /// <summary>Mean abs RGB difference between the left and right edge columns — a proxy for
    /// how visibly a repeating wall texture seams against itself in-game.</summary>
    public static double WrapError(RgbaImage img)
    {
        double sum = 0;
        for (var y = 0; y < img.Height; y++)
        {
            var l = img.Offset(0, y);
            var r = img.Offset(img.Width - 1, y);
            for (var c = 0; c < 3; c++)
            {
                sum += Math.Abs(img.Pixels[l + c] - img.Pixels[r + c]);
            }
        }
        return sum / (img.Height * 3);
    }

    public static double EstimateBackground(RgbaImage img)
    {
        var samples = new List<double>();
        var n = Math.Min(8, Math.Min(img.Width, img.Height));
        foreach (var (cx, cy) in new[] { (0, 0), (img.Width - n, 0), (0, img.Height - n), (img.Width - n, img.Height - n) })
        {
            for (var y = cy; y < cy + n; y++)
            {
                for (var x = cx; x < cx + n; x++)
                {
                    var o = img.Offset(x, y);
                    samples.Add((img.Pixels[o] + img.Pixels[o + 1] + img.Pixels[o + 2]) / 3.0);
                }
            }
        }
        samples.Sort();
        return samples[samples.Count / 2];
    }

    /// <summary>Find the cell nearest its planned rectangle inside a search window that may
    /// also contain slivers of neighbouring cells.
    ///
    /// The predecessor took one bounding box of everything bright in the window, which is
    /// only right while the window is too narrow to see a neighbour — and a window that
    /// narrow cannot follow a drifted cell. This one works in RUNS: bright column spans
    /// separated by the dark gutters the model was told to keep, choosing the run that
    /// overlaps the planned span most. Rows are then profiled only inside the chosen
    /// columns, so a diagonal neighbour cannot vote on this cell's top and bottom.</summary>
    private static (int X0, int Y0, int X1, int Y1, bool Found) DetectCellBox(
        RgbaImage img, double bg, int wx0, int wy0, int wx1, int wy1,
        double ex0, double ex1, double ey0, double ey1)
    {
        wx0 = Math.Max(0, wx0);
        wy0 = Math.Max(0, wy0);
        wx1 = Math.Min(img.Width, wx1);
        wy1 = Math.Min(img.Height, wy1);
        var w = wx1 - wx0;
        var h = wy1 - wy0;
        if (w <= 0 || h <= 0)
        {
            return (0, 0, 0, 0, false);
        }
        var colFrac = new int[w];
        for (var y = wy0; y < wy1; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (Bright(img, bg, wx0 + x, y))
                {
                    colFrac[x]++;
                }
            }
        }
        if (PickRun(colFrac, h, wx0, ex0, ex1) is not var (x0, x1) || x1 <= x0)
        {
            return (0, 0, 0, 0, false);
        }
        var rowFrac = new int[h];
        for (var y = 0; y < h; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                if (Bright(img, bg, x, wy0 + y))
                {
                    rowFrac[y]++;
                }
            }
        }
        if (PickRun(rowFrac, x1 - x0, wy0, ey0, ey1) is not var (y0, y1) || y1 <= y0)
        {
            return (0, 0, 0, 0, false);
        }
        return (x0, y0, x1, y1, true);

        static bool Bright(RgbaImage img, double bg, int x, int y)
        {
            var o = img.Offset(x, y);
            return Math.Abs((img.Pixels[o] + img.Pixels[o + 1] + img.Pixels[o + 2]) / 3.0 - bg) > 18;
        }
    }

    /// <summary>Bright runs in a projection profile, merged across gaps too thin to be a real
    /// gutter (antialiasing speckle), then the one overlapping the planned span most. Null when
    /// nothing bright touches the plan at all.</summary>
    private static (int Start, int End)? PickRun(int[] counts, int denominator, int offset,
                                                 double expected0, double expected1)
    {
        // Only single-pixel gaps mend: a soft antialiased edge can dim one profile column,
        // but two dark columns in a row is a gutter — even one squeezed to a sliver by a
        // neighbour that drifted into it — and merging across a gutter is how a crop swallows
        // the wrong cell.
        const int MendableGapPx = 1;
        var runs = new List<(int Start, int End)>();
        int start = -1, gap = 0;
        for (var i = 0; i < counts.Length; i++)
        {
            if (counts[i] / (double)denominator > 0.05)
            {
                if (start < 0)
                {
                    start = i;
                }
                gap = 0;
            }
            else if (start >= 0 && ++gap > MendableGapPx)
            {
                runs.Add((start, i - gap + 1));
                start = -1;
            }
        }
        if (start >= 0)
        {
            runs.Add((start, counts.Length - gap));
        }
        (int Start, int End)? best = null;
        var bestOverlap = 0.0;
        foreach (var run in runs)
        {
            var overlap = Math.Min(offset + run.End, expected1) - Math.Max(offset + run.Start, expected0);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = (offset + run.Start, offset + run.End);
            }
        }
        return best;
    }
}
