using TextureStudio.Core.Games;

namespace TextureStudio.Core.Imaging;

/// <summary>Turns one <see cref="PackEntry"/> into the image that gets written.
///
/// Shared by the Pack CLI and the browser so the two cannot drift: they differ in where art
/// comes from and how a PNG is encoded, and in nothing else. Both hand in a lookup and get back
/// either the finished image or null, meaning "this file has nothing in it, do not write it".</summary>
public static class PackComposer
{
    /// <summary>Where a placement's art comes from. Returns null when that tile has no art of
    /// the requested kind, which is normal — a sheet frame nobody redrew falls back to its
    /// original, and a file whose every placement is missing is simply not written.</summary>
    public delegate RgbaImage? ArtLookup(string tileKey, PackSource source);

    public static RgbaImage? Compose(PackEntry entry, ArtLookup lookup, DarkParams dark)
    {
        if (entry.Canvas is null)
        {
            // One redraw, written at its own size: no canvas, no resampling, no compositing.
            var only = entry.Placements[0];
            var art = lookup(only.SourceTileKey, only.Source);
            return art is null ? null : Transform(art, only.Transform, dark);
        }

        RgbaImage? sheet = null;
        foreach (var placement in entry.Placements)
        {
            var art = lookup(placement.SourceTileKey, placement.Source);
            if (art is null)
            {
                continue;
            }
            // Allocated on first hit so a sheet with no art at all stays null and is skipped
            // rather than written as a fully transparent file.
            sheet ??= new RgbaImage(entry.Canvas.Width, entry.Canvas.Height);

            var target = placement.Target
                ?? new PackRect(0, 0, entry.Canvas.Width, entry.Canvas.Height);
            art = Transform(art, placement.Transform, dark);
            art = Fit(art, target);
            sheet.Paste(art, target.X, target.Y);
        }
        return sheet;
    }

    private static RgbaImage Transform(RgbaImage art, PackTransform transform, DarkParams dark) =>
        transform == PackTransform.Darken ? DarkGenerator.Apply(art, dark) : art;

    /// <summary>Scale a placement's art to its slot.
    ///
    /// An exact integer multiple takes the nearest-neighbour path, and that case is the one that
    /// matters: it is a source sprite nobody has redrawn yet, being enlarged to sit beside art
    /// that has been. Resample would grow it bilinearly and turn crisp pixel art into a blur,
    /// which is precisely the look the whole studio exists to avoid — and it would only ever
    /// happen to the tiles the user has not got to, so it would read as "the tool smeared my
    /// game" rather than as a placeholder.</summary>
    private static RgbaImage Fit(RgbaImage art, PackRect target)
    {
        if (art.Width == target.Width && art.Height == target.Height)
        {
            return art;
        }
        if (target.Width % art.Width == 0 && target.Height % art.Height == 0 &&
            target.Width / art.Width == target.Height / art.Height)
        {
            return art.ScaleNearest(target.Width / art.Width);
        }
        return art.Resample(target.Width, target.Height);
    }
}
