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

    public async Task<bool> PickAsync()
    {
        Name = await js.InvokeAsync<string?>("studioInterop.pickWorkspace");
        return IsOpen;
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
    public async Task<bool> OpenRecentAsync(string id)
    {
        Name = await js.InvokeAsync<string?>("studioInterop.wsOpenRecent", id);
        return IsOpen;
    }

    public async Task ForgetRecentAsync(string id) =>
        await js.InvokeVoidAsync("studioInterop.wsForgetRecent", id);

    public async Task<bool> RestoreAsync(bool interactive)
    {
        Name = await js.InvokeAsync<string?>("studioInterop.restoreWorkspace", interactive);
        return IsOpen;
    }

    public async Task WriteAsync(string path, byte[] bytes) =>
        await js.InvokeVoidAsync("studioInterop.wsWrite", path, bytes);

    public async Task<byte[]?> ReadAsync(string path) =>
        await js.InvokeAsync<byte[]?>("studioInterop.wsRead", path);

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
