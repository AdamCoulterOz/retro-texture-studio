namespace TextureStudio.Core.Games.StardewValley;

/// <summary>Finds Stardew Valley installations beneath a directory the user granted.
///
/// The marker is the Content folder's own children rather than the game's executable, because
/// the executable moves and the content tree does not: Windows puts the binaries beside Content,
/// the macOS build puts them in <c>Contents/MacOS</c> with Content over in
/// <c>Contents/Resources</c>, and Linux differs again. Every one of them has a Content folder
/// holding Characters, Portraits and Maps, so that is what this looks for.</summary>
public sealed class StardewLocator : IGameLocator
{
    /// <summary>Deep enough for a Steam library inside a granted home folder, with a macOS
    /// bundle's three extra levels on top.</summary>
    private const int MaxSearchDepth = 10;

    /// <summary>So granting a whole drive gives up rather than hanging.</summary>
    private const int MaxVisitedDirectories = 4096;

    private const string ContentDirectoryName = "Content";

    /// <summary>Sub-directories a real Content folder always has. Three rather than one, so a
    /// mod folder or an unpacking tool's output directory called "Content" does not read as an
    /// installation.</summary>
    private static readonly string[] ContentMarkers = ["Characters", "Portraits", "Maps"];

    public string SearchHint =>
        "Grant the folder the game was installed under, or a broad one like Applications, your " +
        "home folder or a Steam library. Application bundles are searched inside.";

    public async Task<GameSearchResult> FindAsync(
        IDirectoryTree tree, CancellationToken cancellationToken = default)
    {
        var state = new SearchState();
        await SearchAsync(tree, "", 0, state, cancellationToken);
        return new GameSearchResult(state.Sources, state.VisitedDirectories, state.Exhausted);
    }

    private sealed class SearchState
    {
        public List<GameSource> Sources { get; } = [];
        public int VisitedDirectories { get; set; }
        public bool Exhausted { get; set; }
    }

    private static async Task SearchAsync(
        IDirectoryTree tree, string path, int depth, SearchState state,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > MaxSearchDepth || state.VisitedDirectories >= MaxVisitedDirectories)
        {
            state.Exhausted = true;
            return;
        }
        state.VisitedDirectories++;
        var entries = await tree.ListAsync(path, cancellationToken);

        var contentName = entries.Directories.FirstOrDefault(
            name => string.Equals(name, ContentDirectoryName, StringComparison.OrdinalIgnoreCase));
        if (contentName is not null)
        {
            var contentPath = path.Length == 0 ? contentName : $"{path}/{contentName}";
            state.VisitedDirectories++;
            var content = await tree.ListAsync(contentPath, cancellationToken);
            if (ContentMarkers.All(marker => content.Directories.Any(
                    name => string.Equals(name, marker, StringComparison.OrdinalIgnoreCase))))
            {
                state.Sources.Add(new GameSource(
                    path, contentName, StardewGame.Standard,
                    StoreLabel(path), DisplayPath(tree.RootName, path)));
                // What is below an installation belongs to it; nothing else is in there.
                return;
            }
        }

        // Deterministic order, so the same folder always yields the same list.
        foreach (var name in entries.Directories.OrderBy(n => n, StringComparer.Ordinal))
        {
            await SearchAsync(
                tree, path.Length == 0 ? name : $"{path}/{name}", depth + 1, state,
                cancellationToken);
        }
    }

    /// <summary>Which store a copy came from, read off the path — the only evidence available,
    /// since the path is just the part below the granted root.</summary>
    private static string StoreLabel(string path)
    {
        var haystack = $"/{path.ToUpperInvariant()}/";
        if (haystack.Contains("/STEAMAPPS/"))
        {
            return "Steam";
        }
        if (haystack.Contains("/GOG GAMES/") || haystack.Contains("/GOG GALAXY/") ||
            haystack.Contains("/GOG.COM/"))
        {
            return "GOG";
        }
        return "Folder";
    }

    /// <summary>Everything below an application bundle is that bundle's business, and the whole
    /// chain is far too long to read — so cut there.</summary>
    private static string DisplayPath(string rootName, string path)
    {
        var index = path.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
        var shown = index >= 0 ? path[..(index + 4)] : path;
        return shown.Length == 0 ? rootName : $"{rootName}/{shown}";
    }
}
