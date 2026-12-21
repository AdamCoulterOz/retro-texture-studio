namespace AppWorkflowTests.Fakes;

/// <summary>A workspace path the fake store refuses outright (absolute, escaping, empty).</summary>
internal sealed class RevisionStorePathException(string path)
    : Exception($"AppWorkflowTests (revision): path '{path}' is not a relative path inside fake root " +
                $"'{RevisionFakeStore.RootName}'.");

/// <summary>The in-memory "folder" behind the fake workspace, rooted at the virtual folder
/// <see cref="RootName"/>. It is the ONLY place anything is persisted: no disk, no browser
/// storage. Every write and read copies its bytes, so no caller (production or test) can alter
/// a stored file through an array it still holds. It can outlive one StudioState, which is how a
/// second session reopens what the first one flushed.
///
/// Writes can be refused by a test-supplied predicate (path, bytes), which is how archive
/// failures are injected by CONTENT rather than by a file name a future fix might change.
/// Thread-safe: StudioState's debounced auto-save writes from the thread pool.</summary>
internal sealed class RevisionFakeStore
{
    public const string RootName = "A";

    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly List<string> _writes = [];
    private readonly List<string> _refused = [];
    private readonly List<string> _reads = [];
    private Func<string, byte[], bool>? _refuseWrite;

    /// <summary>Paths successfully written by production, in order (seeding is not logged).</summary>
    public IReadOnlyList<string> WriteLog
    {
        get { lock (_gate) { return _writes.ToArray(); } }
    }

    /// <summary>Paths whose write the refusal predicate rejected, in order.</summary>
    public IReadOnlyList<string> RefusedWrites
    {
        get { lock (_gate) { return _refused.ToArray(); } }
    }

    /// <summary>Paths production asked to read, in order (present or not).</summary>
    public IReadOnlyList<string> ReadLog
    {
        get { lock (_gate) { return _reads.ToArray(); } }
    }

    public IReadOnlyList<string> Paths
    {
        get { lock (_gate) { return _files.Keys.Order(StringComparer.Ordinal).ToArray(); } }
    }

    /// <summary>Fixture setup only: place a file without logging it as a production write.</summary>
    public void Seed(string path, byte[] bytes)
    {
        CheckPath(path);
        lock (_gate)
        {
            _files[path] = bytes.ToArray();
        }
    }

    /// <summary>Refuse every later write for which <paramref name="predicate"/> is true.</summary>
    public void RefuseWritesWhere(Func<string, byte[], bool> predicate)
    {
        lock (_gate)
        {
            _refuseWrite = predicate;
        }
    }

    /// <summary>A copy of the file, or null when it does not exist (WorkspaceService.ReadAsync's
    /// nullable contract).</summary>
    public byte[]? Read(string path)
    {
        CheckPath(path);
        lock (_gate)
        {
            _reads.Add(path);
            return _files.TryGetValue(path, out var bytes) ? bytes.ToArray() : null;
        }
    }

    /// <summary>Test-side inspection: a copy, or null. Not logged as a production read.</summary>
    public byte[]? Peek(string path)
    {
        lock (_gate)
        {
            return _files.TryGetValue(path, out var bytes) ? bytes.ToArray() : null;
        }
    }

    /// <summary>Stores a copy, or returns false (and records the path) when refused.</summary>
    public bool TryWrite(string path, byte[] bytes)
    {
        CheckPath(path);
        var copy = bytes.ToArray();
        lock (_gate)
        {
            if (_refuseWrite is { } refuse && refuse(path, copy))
            {
                _refused.Add(path);
                return false;
            }
            _files[path] = copy;
            _writes.Add(path);
            return true;
        }
    }

    /// <summary>File names directly inside <paramref name="directory"/> (not recursive), like
    /// the browser's directory listing. An absent directory lists as empty.</summary>
    public string[] List(string directory)
    {
        CheckPath(directory);
        var prefix = directory.TrimEnd('/') + "/";
        lock (_gate)
        {
            return _files.Keys
                .Where(p => p.StartsWith(prefix, StringComparison.Ordinal) &&
                            p.IndexOf('/', prefix.Length) < 0)
                .Select(p => p[prefix.Length..])
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
    }

    /// <summary>Every stored path whose bytes equal <paramref name="bytes"/> exactly.</summary>
    public string[] PathsWithContent(byte[] bytes)
    {
        lock (_gate)
        {
            return _files
                .Where(f => f.Value.AsSpan().SequenceEqual(bytes))
                .Select(f => f.Key)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
    }

    private static void CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains(':') || path.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new RevisionStorePathException(path);
        }
    }
}
