using System.Text.Json;
using AppWorkflowTests.Fakes;
using TextureStudio.Core.Model;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace AppWorkflowTests;

/// <summary>The recovery-state contract of <c>StudioState.ProjectLoadFailure</c>: a failed
/// project.json load stays visible and keeps saving off for as long as that folder is open, and
/// nothing else is ever mistaken for one. Driven only through public members
/// (<c>OpenWorkspaceAsync</c>, <c>ProjectLoadFailure</c>, <c>Banner</c>, <c>DismissBanner</c>,
/// <c>Fail</c>, <c>Notify</c>, <c>FlushAsync</c>, <c>CloseWorkspaceAsync</c>, <c>Project</c>,
/// <c>LoadingStep</c>) on the REAL StudioState and WorkspaceService built by
/// <see cref="ProjectLoadHarness"/>: strict in-memory <see cref="WorkspaceJsRuntime"/> under
/// <see cref="ProjectLoadJsRuntime"/>, a refusing HTTP handler, every task tracked and drained,
/// leaks/sends/unscripted JS reported by the harness's DisposeAsync. No reflection, no timers
/// waited on, no real files.
///
/// Source facts (StudioState.cs, as read 2026-11-09; line numbers drift):
/// <list type="bullet">
/// <item><c>ProjectLoadFailure</c> (1487) is set only in the load's catch (5839-5856), which also
/// copies it to <c>Banner</c> and leaves <c>_projectSafeToSave</c> false.</item>
/// <item><c>DismissBanner</c> (1474) clears only <c>Banner</c>; <c>Fail</c> (1467) replaces only
/// <c>Banner</c>. Neither touches <c>ProjectLoadFailure</c> or <c>_projectSafeToSave</c>.</item>
/// <item>It is cleared when an open is admitted (5551), on a successful read and parse (5859), and
/// by <c>ResetSessionState</c> on close (5723).</item>
/// <item>Every project.json write checks <c>_projectSafeToSave</c> under the write gate (6012).</item>
/// <item><c>LoadProjectFileAsync</c>, historically:
/// <c>Deserialize&lt;Project&gt;(bytes) ?? new Project()</c>. Existing bytes <c>null</c>
/// deserialized to null, so the load substituted a blank project, completed "successfully" and
/// enabled saving. That was the one RED case below. It now throws a JsonException for a JSON
/// null, so the load fails like any other parse failure.</item>
/// </list>
///
/// Historical red baseline: 6 cases, 5 GREEN and 1 RED
/// (<see cref="NullLiteralProject_IsAFailedLoad_AndIsNeverOverwritten"/>). All six passed in the
/// latest local AppWorkflowTests run.
///
/// Limits:
/// <list type="bullet">
/// <item>The close status ("project.json was left as it was") is sent with kind "Workspace". That
/// kind never reaches <c>Banner</c>, and no public status log exists, so its wording cannot be
/// observed here. The close test asserts what it promises instead: the bytes are unchanged, there
/// are no project.json writes, and the failure and its banner are gone.</item>
/// <item>"Saving stays off" is probed with an explicit <c>FlushAsync</c>. It runs the same gated
/// writer as the 1.5 s debounce and settles any pending debounce first, with no clock wait. The
/// timed debounce window itself is covered by <c>ProjectLoadFailureTests</c>.</item>
/// <item>Recovery-state rendering in the wizard is not covered here (see
/// tools/WizardInteractionTests).</item>
/// </list></summary>
public sealed class ProjectLoadRecoveryStateTests : IAsyncLifetime
{
    private const string FolderMalformed = "plr-malformed";
    private const string FolderGood = "plr-good";
    private const string FolderNull = "plr-null-literal";
    private const string FolderAbsent = "plr-absent";
    private const string FolderEmptyObject = "plr-empty-object";
    private const string Edit = "plr-edit";
    private const string LaterFailure = "plr later, unrelated failure";

    private readonly ProjectLoadHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    // ------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------

    /// <summary>The first half of a valid tiny project.json, as an interrupted save leaves it
    /// (same construction as ProjectLoadFailureTests).</summary>
    private static byte[] Truncated()
    {
        var full = ProjectFolderA()[ProjectFile];
        return full[..(full.Length / 2)];
    }

    private void Seed(string folder, byte[]? projectJson) =>
        _h.Js.Inner.AddFolder(folder, projectJson is null
            ? null
            : new Dictionary<string, byte[]> { [ProjectFile] = projectJson });

    private byte[]? Stored(string folder) => _h.Js.Inner.ReadFile(folder, ProjectFile);

    private IReadOnlyList<WorkspaceWriteRecord> ProjectWritesInto(string folder) =>
        _h.Js.Inner.Writes(ProjectFile).Where(w => w.Folder == folder).ToArray();

    private void EditAndNotify()
    {
        _h.State.Project.Items.Add(new TileItem { Id = Edit, Name = Edit });
        _h.State.Notify();
    }

    private async Task FlushAsync()
    {
        await _h.Track(_h.State.FlushAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
    }

    private async Task CloseAsync()
    {
        await _h.Track(_h.State.CloseWorkspaceAsync()).WaitAsync(WorkspaceBounds.Settle);
        await _h.Js.Inner.WhenWritesSettledAsync().WaitAsync(WorkspaceBounds.Settle);
    }

    /// <summary>Open a folder whose project.json is malformed and return the failure it set.</summary>
    private async Task<(byte[] Original, string Failure)> OpenMalformedAsync()
    {
        var original = Truncated();
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Project>(original));
        Seed(FolderMalformed, original);
        Assert.Null(_h.State.ProjectLoadFailure);

        await _h.OpenByPickAsync(FolderMalformed);

        var failure = _h.State.ProjectLoadFailure;
        Assert.NotNull(failure);
        Assert.True(failure.StartsWith('⚠'), $"failure should carry the warning mark: '{failure}'");
        Assert.Contains(FolderMalformed, failure);
        Assert.Equal(failure, _h.State.Banner);
        Assert.Null(_h.State.LoadingStep);
        Assert.Contains(new WorkspaceReadCall(ProjectFile, true), _h.Js.ReadModes);
        return (original, failure);
    }

    private void AssertOffline()
    {
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.AllUnexpectedCalls);
        Assert.Equal(0, _h.Js.Inner.OutstandingWrites);
    }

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

    // ------------------------------------------------------------------------------------
    // A failed load stays failed while its folder is open
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Dismissing the banner, and a later unrelated Fail that replaces it,
    /// change only <c>Banner</c>. <c>ProjectLoadFailure</c> keeps the same text, and an edit
    /// followed by Notify and Flush writes nothing to the file.</summary>
    [Fact]
    public async Task MalformedProject_FailureOutlivesDismissAndLaterFail_AndSavingStaysOff()
    {
        var (original, failure) = await OpenMalformedAsync();

        _h.State.DismissBanner();
        Assert.Null(_h.State.Banner);
        Assert.Equal(failure, _h.State.ProjectLoadFailure);

        _h.State.Fail(LaterFailure);
        Assert.Equal("⚠ " + LaterFailure, _h.State.Banner);
        Assert.Equal(failure, _h.State.ProjectLoadFailure);

        EditAndNotify();
        await FlushAsync();

        Assert.True(_h.Workspace.IsOpen);
        Assert.Equal(failure, _h.State.ProjectLoadFailure);
        Assert.True(SameBytes(original, Stored(FolderMalformed)),
            $"After Dismiss, Fail, edit, Notify and Flush, project.json holds {Describe(Stored(FolderMalformed), original)}.");
        Assert.Empty(ProjectWritesInto(FolderMalformed));
        AssertOffline();
    }

    /// <summary>GREEN. Close clears the failure and the banner that showed it, leaves the
    /// original bytes in place, and writes no project.json (the close's final flush drops itself).
    /// See the class Limits for the status wording.</summary>
    [Fact]
    public async Task Close_AfterMalformedLoad_ClearsFailure_AndLeavesProjectJsonUnchanged()
    {
        var (original, failure) = await OpenMalformedAsync();
        EditAndNotify();

        await CloseAsync();

        Assert.False(_h.Workspace.IsOpen);
        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.NotEqual(failure, _h.State.Banner);
        Assert.DoesNotContain(Edit, _h.State.Project.Items.Select(i => i.Name));
        Assert.True(SameBytes(original, Stored(FolderMalformed)),
            $"After Close, project.json holds {Describe(Stored(FolderMalformed), original)}.");
        Assert.Empty(ProjectWritesInto(FolderMalformed));
        AssertOffline();
    }

    /// <summary>GREEN. After the failed folder closes, a good folder opens with no failure and
    /// saves normally. The failed folder is never written.</summary>
    [Fact]
    public async Task GoodNextFolder_AfterMalformedOne_HasNoFailure_AndSavesNormally()
    {
        _h.Js.Inner.AddFolder(FolderGood, ProjectFolderA());
        var (original, failure) = await OpenMalformedAsync();
        await CloseAsync();

        await _h.OpenByPickAsync(FolderGood);

        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.NotEqual(failure, _h.State.Banner);
        Assert.Contains(GroupA, _h.State.Project.Groups.Select(g => g.Name));

        EditAndNotify();
        await FlushAsync();

        var saved = WorkspaceProjectFacts.Of(Stored(FolderGood));
        Assert.Contains(ItemA, saved.Items);
        Assert.Contains(Edit, saved.Items);
        Assert.NotEmpty(ProjectWritesInto(FolderGood));
        Assert.True(SameBytes(original, Stored(FolderMalformed)));
        Assert.Empty(ProjectWritesInto(FolderMalformed));
        AssertOffline();
    }

    // ------------------------------------------------------------------------------------
    // Things that are NOT failures
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN controls; they also guard a future fix. A folder with no project.json is
    /// a new project. An existing <c>{}</c> is a valid project object that takes every model
    /// default. Neither may set a failure, and each must take an edit through Flush and Close. The
    /// <c>{}</c> case keeps the null-literal fix from turning into a schema requirement.</summary>
    [Theory]
    [InlineData("absent")]
    [InlineData("{}")]
    public async Task AbsentOrEmptyObjectProject_LoadsWithoutFailure_AndEditsPersist(string shape)
    {
        var emptyObject = shape == "{}";
        var folder = emptyObject ? FolderEmptyObject : FolderAbsent;
        byte[]? original = emptyObject ? "{}"u8.ToArray() : null;
        if (original is not null)
        {
            Assert.NotNull(JsonSerializer.Deserialize<Project>(original));
        }
        Seed(folder, original);

        await _h.OpenByPickAsync(folder);

        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.Null(_h.State.LoadingStep);
        Assert.Empty(_h.State.Project.Items);
        Assert.Empty(_h.State.Project.Groups);
        Assert.Contains(new WorkspaceReadCall(ProjectFile, true), _h.Js.ReadModes);

        EditAndNotify();
        await FlushAsync();
        var flushed = WorkspaceProjectFacts.Of(Stored(folder));
        Assert.True(flushed.Present, $"{shape}: Flush should write project.json.");
        Assert.Contains(Edit, flushed.Items);

        await CloseAsync();
        Assert.Null(_h.State.ProjectLoadFailure);
        Assert.Contains(Edit, WorkspaceProjectFacts.Of(Stored(folder)).Items);
        Assert.All(_h.Js.Inner.Writes(ProjectFile), w => Assert.Equal(folder, w.Folder));
        AssertOffline();
    }

    // ------------------------------------------------------------------------------------
    // The untested boundary: an existing project.json holding JSON null
    // ------------------------------------------------------------------------------------

    /// <summary>Historically RED (pre-fix source); passed in the latest local run. An existing
    /// project.json whose whole content is the JSON literal <c>null</c> parses, but to no Project
    /// at all. It is not an absent file, so it must not start a blank project that can overwrite
    /// it. Required: a visible <c>ProjectLoadFailure</c> after the load, and the original 4 bytes
    /// unchanged through an edit + Notify, Flush, and Close, with no project.json write into the
    /// folder. Close then clears the failure as for any failed load.
    ///
    /// PREDICTED FINDINGS on the pre-fix source: ProjectLoadFailure null after the load; after
    /// FlushAsync and after CloseWorkspaceAsync the file holds a blank serialized project with
    /// items [plr-edit];
    /// two project.json writes (Flush, then Close's final write) listed with the same content.
    /// Findings are collected so a red run shows the whole path, not only the first step.</summary>
    [Fact]
    public async Task NullLiteralProject_IsAFailedLoad_AndIsNeverOverwritten()
    {
        var original = "null"u8.ToArray();
        Assert.Null(JsonSerializer.Deserialize<Project>(original)); // parses, but represents no Project
        Seed(FolderNull, original);

        await _h.OpenByPickAsync(FolderNull);

        var findings = new List<string>();
        void Check(string when)
        {
            var stored = Stored(FolderNull);
            if (!SameBytes(original, stored))
            {
                findings.Add($"{when}, '{FolderNull}/{ProjectFile}' holds {Describe(stored, original)}");
            }
        }

        var failureAfterLoad = _h.State.ProjectLoadFailure;
        if (failureAfterLoad is null)
        {
            findings.Add("after the load, ProjectLoadFailure is null: an existing project.json holding " +
                         "JSON null was taken for a new blank project");
        }
        Check("right after the open returned");

        EditAndNotify();
        await FlushAsync();
        if (failureAfterLoad is not null && _h.State.ProjectLoadFailure != failureAfterLoad)
        {
            findings.Add($"ProjectLoadFailure changed during edit/Notify/Flush to '{_h.State.ProjectLoadFailure ?? "null"}'");
        }
        Check("after an edit, Notify and FlushAsync");

        await CloseAsync();
        Check("after CloseWorkspaceAsync");
        if (_h.State.ProjectLoadFailure is not null)
        {
            findings.Add("CloseWorkspaceAsync did not clear ProjectLoadFailure");
        }
        foreach (var w in ProjectWritesInto(FolderNull))
        {
            findings.Add($"project.json write #{w.Sequence} into '{w.Folder}': {Describe(w.Bytes, original)}");
        }

        // Harness checks first: the load really read the file strictly, and nothing escaped.
        Assert.Contains(new WorkspaceReadCall(ProjectFile, true), _h.Js.ReadModes);
        Assert.Empty(_h.Js.ScriptedFailures);
        Assert.False(_h.Workspace.IsOpen);
        AssertOffline();

        Assert.True(findings.Count == 0,
            "An existing project.json holding JSON null was not treated as a failed load:" +
            Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f)));
    }
}
