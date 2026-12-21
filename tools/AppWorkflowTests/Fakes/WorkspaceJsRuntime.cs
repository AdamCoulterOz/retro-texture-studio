using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using TextureStudio.App.Services;

namespace AppWorkflowTests.Fakes;

/// <summary>Thrown for every interop call <see cref="WorkspaceJsRuntime"/> does not mirror, and
/// for any shape it does not expect. The call is also recorded, so a production <c>catch</c>
/// that swallows the throw still shows up in <see cref="WorkspaceJsRuntime.UnexpectedCalls"/>.</summary>
internal sealed class UnexpectedWorkspaceJsCallException(string detail)
    : Exception($"WorkspacePersistenceTests: unscripted JS interop call: {detail}. " +
                "Only the workspace identifiers mirrored from interop.js are answered.");

/// <summary>One <c>studioInterop.wsWrite</c> as the fake saw it. <see cref="Folder"/> is the
/// root captured AT CALL TIME. interop.js does the same: <c>dir()</c> reads <c>root</c> before
/// its first await (interop.js:314-316, 476-479).</summary>
internal sealed class WorkspaceWriteRecord(
    int sequence, string folder, string path, byte[] bytes, int outstandingAtStart, bool held)
{
    private int _completed;

    /// <summary>1-based, across every write this runtime has seen.</summary>
    public int Sequence { get; } = sequence;
    public string Folder { get; } = folder;
    public string Path { get; } = path;
    /// <summary>A private copy of what production passed.</summary>
    public byte[] Bytes { get; } = bytes;
    /// <summary>How many earlier writes to the same folder+path had started and not yet
    /// completed when this one started. Greater than 0 means overlapping writers.</summary>
    public int OutstandingAtStart { get; } = outstandingAtStart;
    /// <summary>True when a <see cref="WorkspaceWriteHold"/> parked this write.</summary>
    public bool Held { get; } = held;
    public bool Completed => Volatile.Read(ref _completed) == 1;

    internal void MarkCompleted() => Volatile.Write(ref _completed, 1);
}

/// <summary>A test-owned gate for the NEXT <c>wsWrite</c> to one path. <see cref="Started"/>
/// completes the moment production issues that write. The write does not complete, and its
/// bytes do not land in the store, until <see cref="Release"/>. Continuations run
/// asynchronously.</summary>
internal sealed class WorkspaceWriteHold
{
    private readonly TaskCompletionSource<WorkspaceWriteRecord> _started =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _gate =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal WorkspaceWriteHold(string path) => Path = path;

    public string Path { get; }
    public Task<WorkspaceWriteRecord> Started => _started.Task;
    public bool IsReleased => _gate.Task.IsCompleted;

    public void Release() => _gate.TrySetResult();

    internal Task Gate => _gate.Task;
    internal void MarkStarted(WorkspaceWriteRecord record) => _started.TrySetResult(record);

    /// <summary>Cleanup for a hold that no write ever claimed.</summary>
    internal void Disarm()
    {
        _started.TrySetCanceled();
        _gate.TrySetResult();
    }
}

/// <summary>One well-formed <c>studioInterop.wsRead</c> as a fake saw it. <see cref="Strict"/> is
/// null when the call had ONE argument (the legacy <c>ReadAsync</c> shape), otherwise the boolean
/// that was passed as the second argument (<c>ReadStrictAsync</c> sends true).</summary>
internal sealed record WorkspaceReadCall(string Path, bool? Strict);

/// <summary>A strict, in-memory stand-in for the workspace half of interop.js. It keeps one
/// tiny store per folder name and a single <c>root</c> pointer, with the same lifecycle as
/// interop.js:304:
/// <list type="bullet">
/// <item><c>pickWorkspace</c> moves root to the scripted folder. A scripted cancel (null) leaves
/// root where it was (interop.js:324-333).</item>
/// <item><c>wsRecents</c> caches the remembered ids. <c>wsOpenRecent(id)</c> moves root only for
/// a cached id (permission is modelled as granted), and otherwise returns null
/// (interop.js:356-404).</item>
/// <item><c>wsWrite</c> captures root at call time and rejects when there is none
/// (interop.js:314-316, 476-484). <c>wsRead</c> returns null and <c>wsList</c> returns [] on any
/// failure (527-551). <c>wsProbeWrite</c> writes <c>.studio-write-probe</c> into root
/// (697-704).</item>
/// <item><c>wsRead</c> accepts exactly <c>(path)</c> or <c>(path, bool strict)</c>, and records
/// which in <see cref="Reads"/>. Its answer does not depend on the mode: this store can only
/// "fail" with absence (NotFoundError in interop.js), which is null in both modes. LIMIT: a
/// strict read with no root would reject in interop.js (<c>dir()</c> throws "no workspace");
/// here it answers null as before. No load runs without a root, so no test reaches that.</item>
/// <item>NOTHING clears root. interop.js has no close call, and C# <c>WorkspaceService.Close()</c>
/// (WorkspaceService.cs:92-96) never reaches JS.</item>
/// </list>
/// The three key/credential files are never stored. A read of one returns a fake empty result
/// (null) and is recorded. A write to one is refused. Every other identifier, result type or
/// argument shape is recorded and refused by throwing. There are no defaults for unknown calls.
/// No disk, no browser, no user data.</summary>
internal sealed class WorkspaceJsRuntime : IJSRuntime
{
    public const string PickWorkspace = "studioInterop.pickWorkspace";
    public const string WsRecents = "studioInterop.wsRecents";
    public const string WsOpenRecent = "studioInterop.wsOpenRecent";
    public const string WsProbeWrite = "studioInterop.wsProbeWrite";
    public const string WsWrite = "studioInterop.wsWrite";
    public const string WsRead = "studioInterop.wsRead";
    public const string WsList = "studioInterop.wsList";
    public const string ProbeFile = ".studio-write-probe";

    private static readonly HashSet<string> KeyFiles = new(StringComparer.Ordinal)
    {
        StudioState.ApiKeyFileName,
        StudioState.OpenAiKeyFileName,
        StudioState.ChatGptPlanFileName,
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, byte[]>> _folders = new(StringComparer.Ordinal);
    private string? _root;
    private readonly Queue<string?> _picks = new();
    private readonly List<RecentProject> _remembered = [];
    private readonly Dictionary<string, string> _recentHandles = new(StringComparer.Ordinal);
    private readonly List<WorkspaceWriteHold> _armedHolds = [];
    private readonly List<WorkspaceWriteHold> _allHolds = [];
    private readonly List<WorkspaceWriteRecord> _writes = [];
    private readonly List<(string Path, TaskCompletionSource<WorkspaceWriteRecord> Signal)> _writeWatchers = [];
    private readonly List<TaskCompletionSource> _settleWatchers = [];
    private readonly List<string> _calls = [];
    private readonly List<string> _unexpected = [];
    private readonly List<string> _keyFileReads = [];
    private readonly List<WorkspaceReadCall> _reads = [];
    private int _outstanding;

    /// <summary>The two <c>wsRead</c> argument shapes WorkspaceService sends: <c>[path]</c>
    /// (strict = null, argument omitted) and <c>[path, bool]</c>. Anything else is false, and the
    /// caller refuses it.</summary>
    internal static bool TryReadArgs(object?[] args, out string path, out bool? strict)
    {
        switch (args)
        {
            case [string onlyPath]:
                path = onlyPath;
                strict = null;
                return true;
            case [string modePath, bool mode]:
                path = modePath;
                strict = mode;
                return true;
            default:
                path = "";
                strict = null;
                return false;
        }
    }

    // ---- Test-side setup ----

    /// <summary>Create a folder store. Any files given are copied in.</summary>
    public void AddFolder(string name, IReadOnlyDictionary<string, byte[]>? files = null)
    {
        lock (_gate)
        {
            var store = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var (path, bytes) in files ?? new Dictionary<string, byte[]>())
            {
                store[path] = bytes.ToArray();
            }
            _folders.Add(name, store);
        }
    }

    /// <summary>The answer the next <c>pickWorkspace</c> gives. Null models a user cancel.</summary>
    public void QueuePick(string? folderName)
    {
        lock (_gate)
        {
            _picks.Enqueue(folderName);
        }
    }

    /// <summary>A project the browser remembers (interop.js keeps these in IndexedDB). It is
    /// openable by id only after <c>wsRecents</c> has listed it, as in interop.js:379-380.</summary>
    public void RememberRecent(string id, string folderName)
    {
        lock (_gate)
        {
            _remembered.Add(new RecentProject(id, folderName));
        }
    }

    /// <summary>Park the next <c>wsWrite</c> to <paramref name="path"/> until released.</summary>
    public WorkspaceWriteHold HoldNextWrite(string path)
    {
        var hold = new WorkspaceWriteHold(path);
        lock (_gate)
        {
            _armedHolds.Add(hold);
            _allHolds.Add(hold);
        }
        return hold;
    }

    /// <summary>Completes when the next <c>wsWrite</c> to <paramref name="path"/> STARTS (held
    /// or not). For a pass-through write the bytes are already in the store by then.</summary>
    public Task<WorkspaceWriteRecord> NextWriteStarted(string path)
    {
        var signal = new TaskCompletionSource<WorkspaceWriteRecord>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _writeWatchers.Add((path, signal));
        }
        return signal.Task;
    }

    /// <summary>Completes when no write is outstanding.</summary>
    public Task WhenWritesSettledAsync()
    {
        lock (_gate)
        {
            if (_outstanding == 0)
            {
                return Task.CompletedTask;
            }
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _settleWatchers.Add(signal);
            return signal.Task;
        }
    }

    /// <summary>Cleanup: open every gate and disarm every unclaimed hold. A held write then
    /// commits its own bytes, the same as a test release would.</summary>
    public void ReleaseAllHolds()
    {
        WorkspaceWriteHold[] armed;
        WorkspaceWriteHold[] all;
        lock (_gate)
        {
            armed = _armedHolds.ToArray();
            _armedHolds.Clear();
            all = _allHolds.ToArray();
        }
        foreach (var hold in armed)
        {
            hold.Disarm();
        }
        foreach (var hold in all)
        {
            hold.Release();
        }
    }

    // ---- Test-side observation ----

    public string? RootName
    {
        get { lock (_gate) { return _root; } }
    }

    /// <summary>A copy of a stored file, or null.</summary>
    public byte[]? ReadFile(string folder, string path)
    {
        lock (_gate)
        {
            return _folders[folder].TryGetValue(path, out var bytes) ? bytes.ToArray() : null;
        }
    }

    public IReadOnlyList<WorkspaceWriteRecord> Writes(string path)
    {
        lock (_gate)
        {
            return _writes.Where(w => w.Path == path).ToArray();
        }
    }

    public int OutstandingWrites
    {
        get { lock (_gate) { return _outstanding; } }
    }

    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) { return _calls.ToArray(); } }
    }

    public int CallCount
    {
        get { lock (_gate) { return _calls.Count; } }
    }

    public IReadOnlyList<string> UnexpectedCalls
    {
        get { lock (_gate) { return _unexpected.ToArray(); } }
    }

    /// <summary>Every read of a key/credential file. Each one was answered with null.</summary>
    public IReadOnlyList<string> KeyFileReads
    {
        get { lock (_gate) { return _keyFileReads.ToArray(); } }
    }

    /// <summary>Every well-formed <c>wsRead</c>, in order, with its strict argument as sent.</summary>
    public IReadOnlyList<WorkspaceReadCall> Reads
    {
        get { lock (_gate) { return _reads.ToArray(); } }
    }

    // ---- IJSRuntime ----

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    public ValueTask<TValue> InvokeAsync<TValue>(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        Dispatch<TValue>(identifier, args);

    // Defensive, matching the existing ScriptedJsRuntime: if the referenced IJSRuntime declares
    // these members, any call to them is refused and recorded. If it does not, they are inert
    // extra methods. Nothing under test calls them.
    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference), args?.Length ?? 0);

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(
        string identifier, CancellationToken cancellationToken, object?[]? args) =>
        throw Refuse("new " + identifier, typeof(IJSObjectReference), args?.Length ?? 0);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier) =>
        throw Refuse("get " + identifier, typeof(TValue), 0);

    public ValueTask<TValue> GetValueAsync<TValue>(string identifier, CancellationToken cancellationToken) =>
        throw Refuse("get " + identifier, typeof(TValue), 0);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value) =>
        throw Refuse("set " + identifier, typeof(TValue), 1);

    public ValueTask SetValueAsync<TValue>(string identifier, TValue value, CancellationToken cancellationToken) =>
        throw Refuse("set " + identifier, typeof(TValue), 1);

    private ValueTask<TValue> Dispatch<TValue>(string identifier, object?[]? args)
    {
        args ??= [];
        var type = typeof(TValue);
        switch (identifier)
        {
            case PickWorkspace when type == typeof(string) && args.Length == 0:
                return Value<TValue>(Pick());
            case WsRecents when type == typeof(RecentProject[]) && args.Length == 0:
                return Value<TValue>(ListRecents());
            case WsOpenRecent when type == typeof(string) && args is [string id]:
                return Value<TValue>(OpenRecent(id));
            case WsProbeWrite when type == typeof(bool) && args.Length == 0:
                return Value<TValue>(Probe());
            case WsRead when type == typeof(byte[]) && TryReadArgs(args, out var readPath, out var readStrict):
                return Value<TValue>(ReadFromRoot(readPath, readStrict));
            case WsList when type == typeof(string[]) && args is [string listPath]:
                return Value<TValue>(ListRoot(listPath));
            case WsWrite when type == typeof(IJSVoidResult) && args is [string writePath, byte[] bytes]:
                return WriteToRoot<TValue>(writePath, bytes);
        }
        throw Refuse(identifier, type, args.Length);
    }

    private static ValueTask<TValue> Value<TValue>(object? value) => new((TValue)value!);

    private string? Pick()
    {
        lock (_gate)
        {
            _calls.Add(PickWorkspace);
            if (_picks.Count == 0)
            {
                throw RefuseLocked($"{PickWorkspace} with no scripted picker answer");
            }
            var choice = _picks.Dequeue();
            if (choice is null)
            {
                return null; // user cancelled: root stays where it was
            }
            if (!_folders.ContainsKey(choice))
            {
                throw RefuseLocked($"{PickWorkspace} scripted to unknown folder '{choice}'");
            }
            _root = choice;
            return choice;
        }
    }

    private RecentProject[] ListRecents()
    {
        lock (_gate)
        {
            _calls.Add(WsRecents);
            _recentHandles.Clear();
            foreach (var recent in _remembered)
            {
                _recentHandles[recent.Id] = recent.Name;
            }
            return _remembered.ToArray();
        }
    }

    private string? OpenRecent(string id)
    {
        lock (_gate)
        {
            _calls.Add(WsOpenRecent);
            if (!_recentHandles.TryGetValue(id, out var folder))
            {
                return null; // interop.js:390: no cached handle
            }
            if (!_folders.ContainsKey(folder))
            {
                throw RefuseLocked($"{WsOpenRecent} for unknown folder '{folder}'");
            }
            _root = folder;
            return folder;
        }
    }

    private object Probe()
    {
        lock (_gate)
        {
            _calls.Add(WsProbeWrite);
            if (_root is null)
            {
                return false;
            }
            _folders[_root][ProbeFile] = [1];
            return true;
        }
    }

    private byte[]? ReadFromRoot(string path, bool? strict)
    {
        lock (_gate)
        {
            _calls.Add(WsRead);
            _reads.Add(new WorkspaceReadCall(path, strict));
            if (KeyFiles.Contains(path))
            {
                _keyFileReads.Add(path);
                return null; // fake empty: no key file is ever stored or returned
            }
            if (_root is null)
            {
                return null;
            }
            return _folders[_root].TryGetValue(path, out var bytes) ? bytes.ToArray() : null;
        }
    }

    private string[] ListRoot(string path)
    {
        lock (_gate)
        {
            _calls.Add(WsList);
            if (_root is null)
            {
                return [];
            }
            var directory = path.Trim('/');
            var names = new List<string>();
            foreach (var key in _folders[_root].Keys)
            {
                var slash = key.LastIndexOf('/');
                var keyDirectory = slash < 0 ? "" : key[..slash];
                if (keyDirectory == directory)
                {
                    names.Add(key[(slash + 1)..]);
                }
            }
            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
        }
    }

    private ValueTask<TValue> WriteToRoot<TValue>(string path, byte[] bytes)
    {
        WorkspaceWriteRecord record;
        WorkspaceWriteHold? hold;
        lock (_gate)
        {
            _calls.Add(WsWrite);
            if (KeyFiles.Contains(path))
            {
                throw RefuseLocked($"{WsWrite} '{path}' (key files are never written in this harness)");
            }
            if (_root is null)
            {
                // interop.js:315: a rejection, not an unscripted call. Production's catch sees it.
                throw new JSException("no workspace");
            }
            var folder = _root;
            var outstanding = _writes.Count(w => !w.Completed && w.Folder == folder && w.Path == path);
            hold = _armedHolds.FirstOrDefault(h => h.Path == path);
            if (hold is not null)
            {
                _armedHolds.Remove(hold);
            }
            record = new WorkspaceWriteRecord(
                _writes.Count + 1, folder, path, bytes.ToArray(), outstanding, held: hold is not null);
            _writes.Add(record);
            _outstanding++;
            if (hold is null)
            {
                CommitLocked(record);
            }
            for (var i = _writeWatchers.Count - 1; i >= 0; i--)
            {
                if (_writeWatchers[i].Path == path)
                {
                    _writeWatchers[i].Signal.TrySetResult(record);
                    _writeWatchers.RemoveAt(i);
                }
            }
        }
        if (hold is null)
        {
            return new ValueTask<TValue>(default(TValue)!);
        }
        hold.MarkStarted(record);
        return AwaitHeldWriteAsync<TValue>(hold, record);
    }

    private async ValueTask<TValue> AwaitHeldWriteAsync<TValue>(
        WorkspaceWriteHold hold, WorkspaceWriteRecord record)
    {
        await hold.Gate.ConfigureAwait(false);
        lock (_gate)
        {
            CommitLocked(record);
        }
        return default!;
    }

    /// <summary>The bytes become visible in the store when the write COMPLETES. This is the
    /// fake's model of <c>writable.close()</c> publishing the file. It is used only to report
    /// what the store holds. No test asserts which of two overlapping writes a real browser
    /// would keep.</summary>
    private void CommitLocked(WorkspaceWriteRecord record)
    {
        _folders[record.Folder][record.Path] = record.Bytes.ToArray();
        record.MarkCompleted();
        _outstanding--;
        if (_outstanding == 0)
        {
            foreach (var watcher in _settleWatchers)
            {
                watcher.TrySetResult();
            }
            _settleWatchers.Clear();
        }
    }

    private UnexpectedWorkspaceJsCallException Refuse(string identifier, Type resultType, int argCount)
    {
        lock (_gate)
        {
            _calls.Add(identifier);
            return RefuseLocked($"{identifier} -> {resultType.Name} ({argCount} arg(s))");
        }
    }

    private UnexpectedWorkspaceJsCallException RefuseLocked(string detail)
    {
        _unexpected.Add(detail);
        return new UnexpectedWorkspaceJsCallException(detail);
    }
}
