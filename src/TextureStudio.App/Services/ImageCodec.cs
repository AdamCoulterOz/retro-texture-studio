using Microsoft.JSInterop;
using TextureStudio.Core.Imaging;

namespace TextureStudio.App.Services;

/// <summary>PNG encode/decode, clipboard, and download via browser interop.</summary>
public sealed class ImageCodec(IJSRuntime js)
{
    public async Task<RgbaImage> DecodePngAsync(byte[] png)
    {
        var result = await js.InvokeAsync<DecodedImage>("studioInterop.decodePng", png);
        return new RgbaImage(result.Width, result.Height, result.Pixels);
    }

    public async Task<byte[]> EncodePngAsync(RgbaImage image) =>
        await js.InvokeAsync<byte[]>(
            "studioInterop.encodePng", image.Width, image.Height, image.Pixels);

    public async Task<string> ToDataUrlAsync(RgbaImage image) =>
        "data:image/png;base64," + Convert.ToBase64String(await EncodePngAsync(image));

    /// <summary>Encode to a blob object URL — the display path for tile art. The pixels cross
    /// interop once and stay in the browser; nothing comes back but a short URL, where the data
    /// URL above hauls the encoded PNG back into .NET and then parks it in a DOM attribute.
    /// Callers own the lifetime: evicted URLs must go through <see cref="RevokeUrlsAsync"/>.</summary>
    public async Task<string> ToObjectUrlAsync(RgbaImage image) =>
        await js.InvokeAsync<string>(
            "studioInterop.rgbaToObjectUrl", image.Width, image.Height, image.Pixels);

    /// <summary>The batched form of <see cref="ToObjectUrlAsync"/>: one interop round trip
    /// for a whole chunk of tiles, which is what makes the URL pump fast — the per-call
    /// marshal-and-hop was most of its time.</summary>
    public async Task<string[]> ToObjectUrlsAsync(IReadOnlyList<RgbaImage> images) =>
        await js.InvokeAsync<string[]>(
            "studioInterop.rgbaToObjectUrls",
            (object)images.Select(i => new { width = i.Width, height = i.Height, rgba = i.Pixels })
                .ToArray());

    public async Task RevokeUrlsAsync(IReadOnlyCollection<string> urls)
    {
        var blobs = urls.Where(u => u.StartsWith("blob:", StringComparison.Ordinal)).ToArray();
        if (blobs.Length > 0)
        {
            await js.InvokeVoidAsync("studioInterop.revokeObjectUrls", (object)blobs);
        }
    }

    public async Task CopyPngToClipboardAsync(byte[] png) =>
        await js.InvokeVoidAsync("studioInterop.copyPngToClipboard", png);

    public async Task DownloadAsync(string name, byte[] bytes, string mime = "application/octet-stream") =>
        await js.InvokeVoidAsync("studioInterop.downloadFile", name, bytes, mime);

    public async Task RegisterPasteHandlerAsync<T>(DotNetObjectReference<T> reference) where T : class =>
        await js.InvokeVoidAsync("studioInterop.registerPasteHandler", reference);

    /// <summary>Compose a sheet in the browser (canvas NN-scaling; no big marshals).</summary>
    /// <param name="tiles">Destination rectangle and source dimensions per tile. Both are
    /// rectangles rather than one square size, because a tile is whatever shape its game made
    /// it — a Stardew villager frame is half as wide as it is tall.</param>
    public async Task<byte[]> ComposeSheetAsync(
        int width, int height, string background,
        IEnumerable<(int X, int Y, int W, int H, int SrcW, int SrcH, byte[] Rgba, bool Matte)> tiles) =>
        await js.InvokeAsync<byte[]>("studioInterop.composeSheet", new
        {
            width,
            height,
            background,
            tiles = tiles.Select(t => new
            {
                x = t.X, y = t.Y, w = t.W, h = t.H,
                srcW = t.SrcW, srcH = t.SrcH, rgba = t.Rgba, matte = t.Matte,
            }).ToArray(),
        });

    /// <summary>Downscaled preview data URL; full-size pixels never enter .NET.</summary>
    public async Task<string> PreviewDataUrlAsync(byte[] png, int maxWidth) =>
        await js.InvokeAsync<string>("studioInterop.pngPreviewDataUrl", png, maxWidth);

    /// <summary>Square grid composed from already-encoded PNGs (identity references).</summary>
    public async Task<byte[]> ComposePngGridAsync(IEnumerable<byte[]> pngs, int tilePx) =>
        await js.InvokeAsync<byte[]>("studioInterop.composePngGrid", pngs.ToArray(), tilePx);

    /// <summary>Image dimensions — PNG header fast-path, decoder fallback for other formats
    /// (Gemini sometimes returns JPEG/WebP despite the PNG request).</summary>
    public async Task<(int Width, int Height)> PngSizeAsync(byte[] png)
    {
        var size = await js.InvokeAsync<PngDimensions>("studioInterop.imageSize", png);
        return (size.Width, size.Height);
    }

    /// <summary>Stroke revision outlines onto a PNG browser-side.</summary>
    public async Task<byte[]> AnnotatePngAsync(
        byte[] png, IEnumerable<(int X, int Y, int W, int H, string Color)> regions) =>
        await js.InvokeAsync<byte[]>("studioInterop.annotatePng", png,
            regions.Select(r => new { x = r.X, y = r.Y, w = r.W, h = r.H, color = r.Color }).ToArray());

    private sealed record PngDimensions(int Width, int Height);

    private sealed record DecodedImage(int Width, int Height, byte[] Pixels);
}
