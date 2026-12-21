using Microsoft.JSInterop;

namespace TextureStudio.App.Services;

/// <summary>A user-picked directory on real disk (File System Access API). The handle is
/// remembered by the browser across sessions; permission may need one click to re-grant.</summary>
public sealed class WorkspaceService(IJSRuntime js)
{
    public string? Name { get; private set; }
    public bool IsOpen => Name is not null;

    /// <summary>True when the connected folder refused a write probe — the handle is
    /// effectively read-only in this browser context.</summary>
    public bool WritesBlocked { get; private set; }

    public async Task<bool> ProbeWriteAsync()
    {
        if (!IsOpen)
        {
            return false;
        }
        WritesBlocked = !await js.InvokeAsync<bool>("studioInterop.wsProbeWrite");
        return !WritesBlocked;
    }

    /// <summary>True only when the picker answered with a folder. A cancel leaves whatever was
    /// open (and its WritesBlocked) as it was.</summary>
    public async Task<bool> PickAsync() =>
        Adopt(await js.InvokeAsync<string?>("studioInterop.pickWorkspace"));

    /// <summary>Take a newly granted handle's name. A null answer (cancelled, declined, not
    /// granted, nothing remembered) changes nothing and reports false: the JS root has not
    /// moved, so neither does Name. A new handle starts with WritesBlocked cleared, ready for
    /// the caller's write probe to judge it afresh.</summary>
    private bool Adopt(string? name)
    {
        if (name is null)
        {
            return false;
        }
        Name = name;
        WritesBlocked = false;
        return true;
    }

    public async Task<bool> HasStoredHandleAsync() =>
        await js.InvokeAsync<bool>("studioInterop.wsHasStored");

    /// <summary>Name of the folder the browser is still holding a handle for, without asking
    /// for permission to open it. Null when there is none.</summary>
    public async Task<string?> StoredNameAsync() =>
        await js.InvokeAsync<string?>("studioInterop.wsStoredName");

    /// <summary>Projects opened before, newest first. The browser keeps the real directory
    /// handles, so these can be reopened rather than merely named.</summary>
    public async Task<IReadOnlyList<RecentProject>> RecentsAsync() =>
        await js.InvokeAsync<RecentProject[]>("studioInterop.wsRecents");

    /// <summary>Reopen one. Prompts for permission if the grant has lapsed, which is why it has
    /// to be called straight off a click.</summary>
    public async Task<bool> OpenRecentAsync(string id) =>
        Adopt(await js.InvokeAsync<string?>("studioInterop.wsOpenRecent", id));

    public async Task ForgetRecentAsync(string id) =>
        await js.InvokeVoidAsync("studioInterop.wsForgetRecent", id);

    public async Task<bool> RestoreAsync(bool interactive) =>
        Adopt(await js.InvokeAsync<string?>("studioInterop.restoreWorkspace", interactive));

    public async Task WriteAsync(string path, byte[] bytes) =>
        await js.InvokeVoidAsync("studioInterop.wsWrite", path, bytes);

    /// <summary>One pre-encoded file to hand to <see cref="WriteFilesAsync"/>.</summary>
    public sealed record FileWrite(string Name, byte[] Bytes);

    /// <summary>One raw tile to hand to <see cref="WriteTilePngsAsync"/> — encoded to PNG on
    /// the JS side, so nothing but the write's completion comes back.</summary>
    public sealed record TilePngWrite(string Name, int Width, int Height, byte[] Rgba);

    /// <summary>Write a batch of files into one directory with a single interop call.
    ///
    /// A write is ~100ms of File System Access ceremony, and an import has thousands of them;
    /// per-call they serialise into hours, batched they run eight abreast behind one resolved
    /// directory handle.</summary>
    public async Task WriteFilesAsync(string directory, IReadOnlyList<FileWrite> files) =>
        await js.InvokeVoidAsync("studioInterop.wsWriteFiles", directory, files);

    /// <summary>Encode and write a batch of tiles in one interop call.</summary>
    public async Task WriteTilePngsAsync(string directory, IReadOnlyList<TilePngWrite> tiles) =>
        await js.InvokeVoidAsync("studioInterop.wsWriteTiles", directory, tiles);

    /// <summary>Best-effort read: the file's bytes, or null when it is absent OR could not be
    /// read for any other reason (lapsed permission, locked file, no workspace). Right for
    /// optional files, where "could not read" may safely mean "nothing to restore".</summary>
    public async Task<byte[]?> ReadAsync(string path) =>
        await js.InvokeAsync<byte[]?>("studioInterop.wsRead", path);

    /// <summary>Strict read, for a file that must not be mistaken for absent when it merely
    /// could not be read (project.json: treating it as absent starts a blank project that the
    /// next save writes over the real one).
    /// <list type="bullet">
    /// <item>Bytes on success. An empty file is a zero-length array, never null.</item>
    /// <item>Null ONLY when the file or one of its parent directories does not exist (the
    /// browser's <c>NotFoundError</c>).</item>
    /// <item>Any other failure (lapsed permission, unreadable file, no workspace root) rejects
    /// in JS with the original error, which surfaces here as a <see cref="JSException"/>.</item>
    /// </list>
    /// Sends <c>wsRead(path, true)</c>; <see cref="ReadAsync"/> keeps the one-argument
    /// best-effort call.</summary>
    public async Task<byte[]?> ReadStrictAsync(string path) =>
        await js.InvokeAsync<byte[]?>("studioInterop.wsRead", path, true);

    public async Task<string[]> ListAsync(string path) =>
        await js.InvokeAsync<string[]>("studioInterop.wsList", path);

    /// <summary>Disconnect from the folder. The browser still remembers the handle, so
    /// Reconnect can offer it again; files on disk are untouched.</summary>
    public void Close()
    {
        Name = null;
        WritesBlocked = false;
    }
}
