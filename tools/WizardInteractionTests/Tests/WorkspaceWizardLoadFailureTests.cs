using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AppWorkflowTests.Fakes;
using Bunit;
using TextureStudio.App.Pages;
using TextureStudio.Core.Model;
using WizardInteractionTests.Fakes;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace WizardInteractionTests;

/// <summary>A folder whose project.json exists but fails to load must not be presented as an
/// empty folder. The REAL WorkspaceWizard.razor (linked, unchanged) on a REAL StudioState over
/// the in-memory <see cref="WorkspaceJsRuntime"/>, driven only by bUnit DOM clicks. No
/// reflection, no private members, no copied component logic. Every UI assertion is on the
/// rendered DOM, so a fix needs no new public property for these tests to compile.
///
/// Source facts (working tree):
/// <list type="bullet">
/// <item><c>StudioState.LoadFromWorkspaceCoreAsync</c> catches the read/parse failure, keeps
/// project saving disabled (<c>_projectSafeToSave</c> stays false), sets <c>Banner</c> to
/// "⚠ project.json in '…' could not be loaded (…) … Close the workspace and re-open it to try
/// again.", and returns. The workspace stays open on a blank <c>new Project()</c>. The open does
/// not throw, and <c>OpenRecentWorkspaceAsync</c> returns true.</item>
/// <item><c>WorkspaceWizard.AfterOpenAsync</c> checks only IsOpen, Archive and Items.Count, so
/// the blank project sends the wizard to "Choose the game" with Next and the game select
/// enabled. The wizard never renders <c>State.Banner</c>, so the user is not told, and anything
/// they set up is quietly not saved.</item>
/// </list>
///
/// Contract under test (not tied to wording or a heading): after a failed load, through either
/// the picker or a Recent row, the wizard shows readable text that mentions project.json and
/// a failure, together with recovery guidance (close / re-open / open another / try again).
/// At least one enabled control leads out of that folder. No new-project setup control (Next,
/// Start working, Continue, game/edition select, import controls, Start new project on the still
/// open folder) is enabled. OnFinished is not raised. The original bytes are never rewritten.
///
/// Expected on current source: 4 RED (the failed-load theory), 5 GREEN (controls).</summary>
public sealed class WorkspaceWizardLoadFailureTests : IAsyncLifetime
{
    private const string GameHeading = "Choose the game";

    private const string FolderTruncated = "wl-truncated";
    private const string FolderWrongShape = "wl-wrong-shape";
    private const string FolderEmpty = "wl-empty";
    private const string FolderGood = "wl-good";
    private const string GroupGood = "wl-good-group";
    private const string TileGood = "wl-good-tile-1";

    /// <summary>Words that make text about project.json a FAILURE notice. The Folder step's
    /// "The studio writes project.json and an originals/ tree into it" matches none of them.</summary>
    private static readonly Regex FailureWords = new(
        @"could\s*n[o']?t|cannot|can't|\bfail|unreadable|invalid|corrupt|damaged|malformed|truncated|" +
        @"not\s+(be\s+)?(loaded|read|opened|parsed)|\berror\b|broken",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Recovery guidance in or around the notice.</summary>
    private static readonly Regex GuidanceWords = new(
        @"\bclos(e|ing)\b|re-?open|\bopen\b|try again|another folder|different folder|back to the start|start over",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A control's text or title that leads out of the failed folder.</summary>
    private static readonly Regex ExitWords = new(
        @"\bclose\b|back to the start|start over|re-?open|try again|open (another|a different|a) folder|" +
        @"choose (another|a different) folder|different folder",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly string[] SetupLabels = ["Next", "Start working", "Importing…", "Continue"];

    private readonly WizardHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Fixtures
    // ------------------------------------------------------------------------------------

    /// <summary>The first half of a valid tiny project.json, as an interrupted write or partial
    /// sync leaves it (same construction as AppWorkflowTests' ProjectLoadFailureTests).</summary>
    private static byte[] TruncatedProjectJson()
    {
        var full = ProjectFolderA()[ProjectFile];
        return full[..(full.Length / 2)];
    }

    /// <summary>Half-valid: well-formed JSON whose groups are fine but whose <c>Items</c> is a
    /// string, not a list, so the production deserializer rejects it.</summary>
    private static byte[] WrongShapeProjectJson()
    {
        var node = JsonNode.Parse(Encoding.UTF8.GetString(ProjectFolderA()[ProjectFile]))!.AsObject();
        Assert.True(node.ContainsKey("Items"), "fixture: the seeded project.json should carry 'Items'");
        node["Items"] = "not-a-list";
        return Encoding.UTF8.GetBytes(node.ToJsonString());
    }

    private static (string Folder, byte[] Bytes) FailingFixture(string fixture) => fixture switch
    {
        "truncated" => (FolderTruncated, TruncatedProjectJson()),
        "wrong-shape" => (FolderWrongShape, WrongShapeProjectJson()),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture, null),
    };

    /// <summary>Preconditions on the fixture itself, so a red result cannot come from a
    /// fixture that happens to load.</summary>
    private static void AssertFixtureFailsToLoad(string fixture, byte[] bytes)
    {
        Assert.True(bytes.Length is > 2 and < 4096, $"fixture should be tiny, was {bytes.Length} bytes");
        Assert.Equal((byte)'{', bytes[0]);
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Project>(bytes));
        if (fixture == "wrong-shape")
        {
            using var wellFormed = JsonDocument.Parse(Encoding.UTF8.GetString(bytes));
            Assert.Equal(JsonValueKind.Object, wellFormed.RootElement.ValueKind);
        }
    }

    /// <summary>A valid project with one group (with a tile key, so the load-time prune keeps
    /// it) and no items, so a normal open lands on the Game step and never renders InputFile.</summary>
    private static Dictionary<string, byte[]> GoodProjectFiles()
    {
        var project = new Project
        {
            Groups = [new TileGroup { Name = GroupGood, TileKeys = [TileGood] }],
        };
        project.Ui.ActiveGroupName = GroupGood;
        return new(StringComparer.Ordinal)
        {
            [ProjectFile] = JsonSerializer.SerializeToUtf8Bytes(project),
        };
    }

    private static string RecentId(string folder) => "recent-" + folder;

    // ------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    private void AssertNoHttpOrUnscriptedJs()
    {
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
        Assert.Empty(_h.Inner.UnexpectedCalls);
    }

    /// <summary>Render the wizard on Choose and open <paramref name="folder"/> by a real click
    /// on the picker (scripted answer) or on its Recent row. Returns the click's own exception,
    /// if any, so the test can report it as a finding.</summary>
    private async Task<(IRenderedComponent<WorkspaceWizard> Cut, Exception? ClickError)> OpenThroughWizardAsync(
        string route, string folder)
    {
        if (route == "recent")
        {
            _h.Inner.RememberRecent(RecentId(folder), folder); // before render: wsRecents caches it
        }
        var cut = _h.Render();
        Assert.True(WizardDom.ChooseRendered(cut), "precondition: the wizard starts on Choose");

        IElement trigger;
        if (route == "picker")
        {
            _h.Inner.QueuePick(folder);
            trigger = cut.Find(WizardDom.Picker);
        }
        else if (route == "recent")
        {
            trigger = WizardDom.RecentOpen(cut, folder);
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(route), route, null);
        }
        Assert.True(WizardDom.IsEnabled(trigger), $"precondition: the {route} control is enabled on Choose");

        Exception? clickError = null;
        try
        {
            await _h.Click(trigger).WaitAsync(WorkspaceBounds.Settle);
        }
        catch (Exception ex)
        {
            clickError = ex;
        }
        // Nothing in the fake clears root, so this holds whether or not a fix closes afterwards.
        Assert.Equal(folder, _h.Inner.RootName);
        return (cut, clickError);
    }

    private static string Text(IElement element) =>
        string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool IsDialogRoot(IElement element) =>
        element.ClassList.Contains("gate") && element.ClassList.Contains("wizard");

    /// <summary>Not hidden by attribute, aria-hidden, inline style or a screen-reader-only class,
    /// on the element or any ancestor.</summary>
    private static bool IsVisible(IElement element)
    {
        for (var e = element; e is not null; e = e.ParentElement)
        {
            if (e.HasAttribute("hidden") ||
                string.Equals(e.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase) ||
                e.ClassList.Contains("visually-hidden") || e.ClassList.Contains("sr-only"))
            {
                return false;
            }
            var style = (e.GetAttribute("style") ?? "").Replace(" ", "").ToLowerInvariant();
            if (style.Contains("display:none") || style.Contains("visibility:hidden"))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasAncestorWithClass(IElement element, params string[] classes)
    {
        for (var e = element.ParentElement; e is not null && !IsDialogRoot(e); e = e.ParentElement)
        {
            if (classes.Any(c => e.ClassList.Contains(c)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The smallest visible element whose readable text mentions project.json AND a
    /// failure. Attributes (titles) do not count; option/select text does not count.</summary>
    private static IElement? FailedLoadNotice(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll("*")
            .Where(e => e.LocalName is not ("script" or "style" or "template" or "select" or "option"))
            .Select(e => (Element: e, Text: Text(e)))
            .Where(x => x.Text.Length <= 2000 &&
                        x.Text.Contains(ProjectFile, StringComparison.OrdinalIgnoreCase) &&
                        FailureWords.IsMatch(x.Text))
            .Where(x => IsVisible(x.Element))
            .OrderBy(x => x.Text.Length)
            .Select(x => x.Element)
            .FirstOrDefault();

    /// <summary>The notice, or a small enclosing block of it, carries recovery guidance.</summary>
    private static bool HasRecoveryGuidance(IElement notice)
    {
        for (var e = notice; e is not null && !IsDialogRoot(e); e = e.ParentElement)
        {
            var text = Text(e);
            if (text.Length > 1500)
            {
                break;
            }
            if (GuidanceWords.IsMatch(text))
            {
                return true;
            }
        }
        return false;
    }

    private bool FailedFolderStillOpen(string failedFolder) =>
        _h.Workspace.IsOpen && _h.Workspace.Name == failedFolder;

    /// <summary>An enabled control that leaves the failed folder. The fork's picker and recent
    /// rows count only once the failed folder is no longer open (StudioState refuses an open
    /// while one is).</summary>
    private bool IsRecoveryControl(IElement e, string failedFolder)
    {
        if (e.ClassList.Contains("wizard-recents-pick") || e.ClassList.Contains("recent-open"))
        {
            return !FailedFolderStillOpen(failedFolder);
        }
        if (e.ClassList.Contains("close-btn") && e.ParentElement?.ClassList.Contains("wizard-head") == true)
        {
            return true; // header × "back to the start"
        }
        return ExitWords.IsMatch(Text(e)) || ExitWords.IsMatch(e.GetAttribute("title") ?? "");
    }

    private List<string> RecoveryControls(IRenderedComponent<WorkspaceWizard> cut, string failedFolder) =>
        cut.FindAll("button, a")
            .Where(e => WizardDom.IsEnabled(e) && IsVisible(e) && IsRecoveryControl(e, failedFolder))
            .Select(WizardDom.Describe)
            .ToList();

    /// <summary>The header × if enabled, otherwise the first enabled control whose text or title
    /// says close / back to the start / start over. Existing controls only.</summary>
    private static IElement? ExitControl(IRenderedComponent<WorkspaceWizard> cut)
    {
        var header = cut.FindAll(WizardDom.BackToStart).FirstOrDefault(e => WizardDom.IsEnabled(e) && IsVisible(e));
        if (header is not null)
        {
            return header;
        }
        var closeWords = new Regex(@"\bclose\b|back to the start|start over", RegexOptions.IgnoreCase);
        return cut.FindAll("button")
            .FirstOrDefault(e => WizardDom.IsEnabled(e) && IsVisible(e) &&
                                 (closeWords.IsMatch(Text(e)) || closeWords.IsMatch(e.GetAttribute("title") ?? "")));
    }

    private static string DescribeControl(IElement e)
    {
        if (e.LocalName == "select")
        {
            var label = e.ParentElement?.ChildNodes.OfType<IText>()
                .Select(t => t.Data.Trim()).FirstOrDefault(t => t.Length > 0);
            return $"<select> '{label ?? "?"}'";
        }
        if (e.LocalName == "input")
        {
            return $"<input type=\"{e.GetAttribute("type")}\">";
        }
        return WizardDom.Describe(e);
    }

    /// <summary>Enabled, visible controls that continue NEW-PROJECT setup: Next / Start working /
    /// Continue, game/edition selects, any input (import file, import groups), the Source and
    /// Data steps' choices and tools, and Start new project while the failed folder is still open
    /// (its Folder step shows that folder as "Ready" with Next). Recovery controls never count.</summary>
    private List<string> SetupRoutes(IRenderedComponent<WorkspaceWizard> cut, string failedFolder)
    {
        var routes = new List<string>();
        foreach (var e in cut.FindAll("button, select, input"))
        {
            if (!WizardDom.IsEnabled(e) || !IsVisible(e) || IsRecoveryControl(e, failedFolder))
            {
                continue;
            }
            var setup =
                e.LocalName is "select" or "input" ||
                (e.LocalName == "button" && SetupLabels.Contains(Text(e))) ||
                e.ClassList.Contains("wizard-store") || e.ClassList.Contains("found-choice") ||
                HasAncestorWithClass(e, "wizard-stores", "wizard-tools", "found-list", "settings-card") ||
                (FailedFolderStillOpen(failedFolder) && e.ClassList.Contains("wizard-choice"));
            if (setup)
            {
                routes.Add(DescribeControl(e));
            }
        }
        return routes;
    }

    private static string Location(IRenderedComponent<WorkspaceWizard> cut) =>
        WizardDom.ChooseRendered(cut) ? "Choose" : $"'{WizardDom.Heading(cut)}'";

    private static string Describe(byte[]? bytes, byte[] original)
    {
        if (bytes is null)
        {
            return "absent";
        }
        if (SameBytes(original, bytes))
        {
            return $"the original {bytes.Length} bytes (unchanged)";
        }
        try
        {
            return WorkspaceProjectFacts.Of(bytes).ToString();
        }
        catch (JsonException)
        {
            return $"{bytes.Length} bytes that are neither the original nor valid project JSON";
        }
    }

    private static string Snip(string? text, int max = 240) =>
        text is null ? "none" : text.Length <= max ? text : text[..max] + "…";

    // ------------------------------------------------------------------------------------
    // Failed load: notice + recovery, no new-project setup, original bytes kept
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source, all four cases. The folder holds a truncated or a
    /// half-valid (well-formed, wrong-typed <c>Items</c>) project.json, and is opened through
    /// the picker or its Recent row.
    ///
    /// PREDICTED FINDINGS today (wording of the JsonException not fixed in advance):
    /// <code>
    /// Failed project.json load via &lt;route&gt; (&lt;fixture&gt;) in 'wl-…':
    ///  - the wizard shows no readable failed-load notice mentioning project.json; it is on 'Choose the game' with 'wl-…' still open (StudioState.Banner, not shown by the wizard: '⚠ project.json in 'wl-…' could not be loaded (…)…')
    ///  - the wizard offers new-project setup on the folder whose project.json failed to load: &lt;select&gt; 'Game', [&lt;select&gt; 'Edition',] &lt;button class="cta-btn"&gt; 'Next'
    /// </code>
    /// Passing today and guarding the fix: an enabled way out exists (header × "back to the
    /// start"); OnFinished is not raised; the original bytes are unchanged after the click and
    /// after a public FlushAsync, with no project.json write into the folder.</summary>
    [Theory]
    [InlineData("picker", "truncated")]
    [InlineData("picker", "wrong-shape")]
    [InlineData("recent", "truncated")]
    [InlineData("recent", "wrong-shape")]
    public async Task FailedProjectLoad_ShowsNoticeAndRecovery_NotNewProjectSetup(string route, string fixture)
    {
        var (folder, original) = FailingFixture(fixture);
        AssertFixtureFailsToLoad(fixture, original);
        _h.Inner.AddFolder(folder, new Dictionary<string, byte[]> { [ProjectFile] = original });

        var (cut, clickError) = await OpenThroughWizardAsync(route, folder);
        Assert.True(_h.Inner.Reads.Any(r => r.Path == ProjectFile),
            "precondition: the open read project.json");

        var notice = FailedLoadNotice(cut);
        var noticeText = notice is null ? null : Text(notice);
        var guidance = notice is not null && HasRecoveryGuidance(notice);
        var exits = RecoveryControls(cut, folder);
        var setup = SetupRoutes(cut, folder);
        var where = Location(cut);
        var stillOpen = FailedFolderStillOpen(folder);
        var banner = _h.State.Banner;
        var storedAfterOpen = _h.Inner.ReadFile(folder, ProjectFile);

        await _h.SettleAutosaveAsync();
        await _h.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var storedAfterFlush = _h.Inner.ReadFile(folder, ProjectFile);
        var writes = _h.Inner.Writes(ProjectFile).Where(w => w.Folder == folder).ToList();
        AssertNoHttpOrUnscriptedJs();

        var findings = new List<string>();
        if (clickError is not null)
        {
            findings.Add($"the {route} click ended with {clickError.GetType().Name}: {clickError.Message}");
        }
        if (notice is null)
        {
            findings.Add("the wizard shows no readable failed-load notice mentioning project.json; " +
                         $"it is on {where} with '{folder}' {(stillOpen ? "still open" : "closed")} " +
                         $"(StudioState.Banner, not shown by the wizard: '{Snip(banner)}')");
        }
        else if (!guidance)
        {
            findings.Add($"the failed-load notice gives no recovery guidance (close / re-open / open another / try again): '{Snip(noticeText)}'");
        }
        if (exits.Count == 0)
        {
            findings.Add($"no enabled control leads out of the failed folder (back to the start / close / open another); wizard on {where}");
        }
        if (setup.Count > 0)
        {
            findings.Add("the wizard offers new-project setup on the folder whose project.json failed to load: " +
                         string.Join(", ", setup));
        }
        if (_h.Finished != 0)
        {
            findings.Add($"OnFinished was raised {_h.Finished} time(s) after a failed load");
        }
        if (!SameBytes(original, storedAfterOpen))
        {
            findings.Add($"right after the open, '{folder}/{ProjectFile}' holds {Describe(storedAfterOpen, original)}");
        }
        if (!SameBytes(original, storedAfterFlush))
        {
            findings.Add($"after FlushAsync, '{folder}/{ProjectFile}' holds {Describe(storedAfterFlush, original)}");
        }
        foreach (var w in writes)
        {
            findings.Add($"project.json write #{w.Sequence} into '{w.Folder}': {Describe(w.Bytes, original)}");
        }
        // PREDICTED RED: "no readable failed-load notice" and "offers new-project setup".
        Assert.True(findings.Count == 0,
            Report($"Failed project.json load via {route} ({fixture}) in '{folder}':", findings));
    }

    // ------------------------------------------------------------------------------------
    // Controls
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN today, must stay green. A genuinely empty folder (no project.json) is how
    /// a new project starts: it opens on the Game step with Next enabled and no failed-load
    /// notice. A fix must not treat "absent" as "failed".</summary>
    [Theory]
    [InlineData("picker")]
    [InlineData("recent")]
    public async Task Control_EmptyFolder_StillEntersGameStep(string route)
    {
        _h.Inner.AddFolder(FolderEmpty);

        var (cut, clickError) = await OpenThroughWizardAsync(route, FolderEmpty);

        Assert.Null(clickError);
        Assert.Equal(FolderEmpty, _h.Workspace.Name);
        Assert.Contains(_h.Inner.Reads, r => r.Path == ProjectFile);
        Assert.Equal(GameHeading, WizardDom.Heading(cut));
        Assert.Null(FailedLoadNotice(cut));
        Assert.Contains(cut.FindAll(WizardDom.NavButtons),
            b => Text(b) == "Next" && WizardDom.IsEnabled(b));
        Assert.Empty(_h.State.Project.Items);
        Assert.Empty(_h.State.Project.Groups);
        Assert.Equal(0, _h.Finished);
        AssertNoHttpOrUnscriptedJs();
    }

    /// <summary>GREEN today, must stay green. A valid project (one group, no items, no archive)
    /// opens normally: its content is loaded, the wizard continues to the Game step with Next
    /// enabled, no failed-load notice is shown, and saving works (the flushed file still holds
    /// the group).</summary>
    [Theory]
    [InlineData("picker")]
    [InlineData("recent")]
    public async Task Control_ValidProject_OpensNormally(string route)
    {
        _h.Inner.AddFolder(FolderGood, GoodProjectFiles());

        var (cut, clickError) = await OpenThroughWizardAsync(route, FolderGood);

        Assert.Null(clickError);
        Assert.Equal(FolderGood, _h.Workspace.Name);
        Assert.Contains(GroupGood, _h.State.Project.Groups.Select(g => g.Name));
        Assert.Equal(GroupGood, _h.State.ActiveGroup?.Name);
        Assert.Equal(GameHeading, WizardDom.Heading(cut));
        Assert.Null(FailedLoadNotice(cut));
        Assert.Contains(cut.FindAll(WizardDom.NavButtons),
            b => Text(b) == "Next" && WizardDom.IsEnabled(b));
        Assert.Equal(0, _h.Finished);

        await _h.SettleAutosaveAsync();
        await _h.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        Assert.Contains(GroupGood, WorkspaceProjectFacts.Of(_h.Inner.ReadFile(FolderGood, ProjectFile)).Groups);
        AssertNoHttpOrUnscriptedJs();
    }

    /// <summary>GREEN today (the wizard never shows a notice, so none can go stale); guards
    /// the fix. A truncated project.json is opened through the picker. The test then leaves it
    /// through EXISTING controls only: the header × if present, otherwise any enabled
    /// close / back-to-the-start control. If the wizard is already on Choose with the folder
    /// closed, it goes straight on. Then it opens a valid folder through the picker.
    ///
    /// Contract: the fork is reached with nothing open; the good folder opens normally with
    /// its content; no failed-load notice about the earlier folder remains on screen; the
    /// truncated file is byte-for-byte unchanged with no project.json write into it.
    ///
    /// Note for the fix: today <c>StudioState.Banner</c> keeps the old failure text through
    /// the close and the next successful open, because both of their status messages are
    /// non-error and leave the banner as it is. A wizard that simply renders <c>State.Banner</c>
    /// would turn this test red with the stale notice.</summary>
    [Fact]
    public async Task Control_FailedLoad_ThenLeaveAndOpenGoodFolder_RecoversWithoutStaleNotice()
    {
        var original = TruncatedProjectJson();
        AssertFixtureFailsToLoad("truncated", original);
        _h.Inner.AddFolder(FolderTruncated, new Dictionary<string, byte[]> { [ProjectFile] = original });
        _h.Inner.AddFolder(FolderGood, GoodProjectFiles());

        var (cut, clickError) = await OpenThroughWizardAsync("picker", FolderTruncated);
        var noticeAfterFailure = FailedLoadNotice(cut) is not null; // diagnostic only
        var findings = new List<string>();
        if (clickError is not null)
        {
            findings.Add($"the failing open's click ended with {clickError.GetType().Name}: {clickError.Message}");
        }

        if (!(WizardDom.ChooseRendered(cut) && !_h.Workspace.IsOpen))
        {
            var exit = ExitControl(cut);
            if (exit is null)
            {
                findings.Add($"no existing enabled control leaves the failed folder (wizard on {Location(cut)})");
                Assert.Fail(Report("Failed load, then leave and open a good folder:", findings));
            }
            try
            {
                await _h.Click(exit).WaitAsync(WorkspaceBounds.Settle);
            }
            catch (Exception ex)
            {
                findings.Add($"leaving via {WizardDom.Describe(exit)} ended with {ex.GetType().Name}: {ex.Message}");
            }
        }
        if (!WizardDom.ChooseRendered(cut) || _h.Workspace.IsOpen)
        {
            findings.Add($"leaving the failed folder did not reach a clean Choose (wizard on {Location(cut)}, " +
                         $"open: '{_h.Workspace.Name}')");
            Assert.Fail(Report("Failed load, then leave and open a good folder:", findings));
        }

        var picker = cut.FindAll(WizardDom.Picker).FirstOrDefault(WizardDom.IsEnabled);
        if (picker is null)
        {
            findings.Add("Choose offers no enabled picker after leaving the failed folder");
            Assert.Fail(Report("Failed load, then leave and open a good folder:", findings));
        }
        _h.Inner.QueuePick(FolderGood);
        try
        {
            await _h.Click(picker).WaitAsync(WorkspaceBounds.Settle);
        }
        catch (Exception ex)
        {
            findings.Add($"opening '{FolderGood}' ended with {ex.GetType().Name}: {ex.Message}");
        }

        var staleNotice = FailedLoadNotice(cut);
        var heading = WizardDom.Heading(cut);
        var groups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        await _h.SettleAutosaveAsync();
        await _h.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
        var storedBad = _h.Inner.ReadFile(FolderTruncated, ProjectFile);
        var badWrites = _h.Inner.Writes(ProjectFile).Where(w => w.Folder == FolderTruncated).ToList();
        AssertNoHttpOrUnscriptedJs();

        if (_h.Workspace.Name != FolderGood)
        {
            findings.Add($"'{FolderGood}' is not open afterwards (open: '{_h.Workspace.Name}')");
        }
        if (!groups.Contains(GroupGood))
        {
            findings.Add($"'{FolderGood}' did not load: groups [{string.Join(", ", groups)}]");
        }
        if (heading != GameHeading)
        {
            findings.Add($"after opening '{FolderGood}' the wizard shows {Location(cut)}, not '{GameHeading}'");
        }
        if (staleNotice is not null)
        {
            findings.Add($"a stale failed-load notice is still shown for the good folder: '{Snip(Text(staleNotice))}'");
        }
        if (!SameBytes(original, storedBad))
        {
            findings.Add($"'{FolderTruncated}/{ProjectFile}' holds {Describe(storedBad, original)}");
        }
        foreach (var w in badWrites)
        {
            findings.Add($"project.json write #{w.Sequence} into '{w.Folder}': {Describe(w.Bytes, original)}");
        }
        if (_h.Finished != 0)
        {
            findings.Add($"OnFinished was raised {_h.Finished} time(s)");
        }
        Assert.True(findings.Count == 0, Report(
            $"Failed load, then leave and open a good folder (notice shown after the failure: {noticeAfterFailure}; " +
            $"StudioState.Banner now: '{Snip(_h.State.Banner)}'):", findings));
    }
}
