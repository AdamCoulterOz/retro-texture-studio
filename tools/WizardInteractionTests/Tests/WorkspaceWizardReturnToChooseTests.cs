using Bunit;
using AngleSharp.Dom;
using AppWorkflowTests.Fakes;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using WizardInteractionTests.Fakes;
using Xunit;
using static AppWorkflowTests.Fakes.WorkspaceFixtures;

namespace WizardInteractionTests;

/// <summary>The REAL WorkspaceWizard.razor (linked, unchanged) on a REAL StudioState, driven
/// only by bUnit DOM clicks. No reflection, no private members, no copied component logic.
///
/// Future UI contract under test (chosen by the supervisor, not stated by today's source):
/// <list type="bullet">
/// <item>Returning to Choose (header × "back to the start", or Back on the Folder step) awaits
/// <c>CloseWorkspaceAsync</c> — including its final flush of A — BEFORE Choose is rendered.</item>
/// <item>Once closed, the next picker / recent click goes straight to the browser call
/// (<c>pickWorkspace</c> / <c>wsOpenRecent</c>) with nothing awaited first.</item>
/// <item>Open/navigate controls are disabled while a close or open is in flight; a repeated
/// click does not start a second open.</item>
/// <item>Back Data → Source → Game → Folder never closes; only the final boundary does.</item>
/// </list>
/// See README.md for source facts, predictions and limits. Expected on current source:
/// 6 RED, 2 GREEN.</summary>
public sealed class WorkspaceWizardReturnToChooseTests : IAsyncLifetime
{
    private const string GameHeading = "Choose the game";

    private readonly WizardHarness _h = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _h.DisposeAsync().AsTask();

    private static WorkspaceProjectFacts Facts(byte[]? bytes) => WorkspaceProjectFacts.Of(bytes);

    private static string Report(string headline, List<string> findings) =>
        headline + Environment.NewLine + string.Join(Environment.NewLine, findings.Select(f => " - " + f));

    private static string Names(IEnumerable<string> names) => "[" + string.Join(", ", names) + "]";

    private void AssertNoHttpOrUnscriptedJs()
    {
        Assert.Equal(0, _h.Http.Sends);
        Assert.Empty(_h.Js.UnexpectedCalls);
        Assert.Empty(_h.Inner.UnexpectedCalls);
    }

    // ------------------------------------------------------------------------------------
    // Fake-model control
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN. Pins the wrapper runtime on its OWN instances (the harness's stay
    /// untouched): hostOs answered; InputFile init accepted only in its exact shape; a wrong
    /// shape and an unknown identifier refused AND recorded; a held pick reaches nothing until
    /// the test decides, a cancelled one answers null and leaves root alone, an unheld one is
    /// answered by the inner workspace fake.</summary>
    [Fact]
    public async Task Control_WizardRuntime_AnswersOnlyScriptedCalls_AndParksPicks()
    {
        var inner = new WorkspaceJsRuntime();
        inner.AddFolder(FolderA);
        var wrapper = new WizardJsRuntime(inner, "Linux");
        IJSRuntime js = wrapper;

        Assert.Equal("Linux", await js.InvokeAsync<string?>(WizardJsRuntime.HostOs).AsTask()
            .WaitAsync(WorkspaceBounds.Signal));

        using (var relay = DotNetObjectReference.Create(new object()))
        {
            await js.InvokeVoidAsync(WizardJsRuntime.InputFileInit, relay, new ElementReference("input-1"))
                .AsTask().WaitAsync(WorkspaceBounds.Signal);
        }
        Assert.Equal(1, wrapper.InputFileInits);

        await Assert.ThrowsAsync<UnexpectedWizardJsCallException>(
            async () => await js.InvokeVoidAsync(WizardJsRuntime.InputFileInit, "not-an-element"));
        await Assert.ThrowsAsync<UnexpectedWizardJsCallException>(
            async () => await js.InvokeAsync<string?>("studioInterop.notScripted"));
        Assert.Equal(2, wrapper.UnexpectedCalls.Count);

        var hold = wrapper.HoldNextPick();
        var parked = js.InvokeAsync<string?>(WorkspaceJsRuntime.PickWorkspace).AsTask();
        Assert.Equal(1, await hold.Started.WaitAsync(WorkspaceBounds.Signal));
        Assert.False(parked.IsCompleted);
        Assert.Equal(0, inner.CallCount); // nothing reached the workspace fake yet
        hold.Cancel();
        Assert.Null(await parked.WaitAsync(WorkspaceBounds.Signal));
        Assert.Null(inner.RootName);

        inner.QueuePick(FolderA);
        Assert.Equal(FolderA, await js.InvokeAsync<string?>(WorkspaceJsRuntime.PickWorkspace).AsTask()
            .WaitAsync(WorkspaceBounds.Signal));
        Assert.Equal(FolderA, inner.RootName);
        Assert.Equal(2, wrapper.PickCalls);

        Assert.Empty(inner.UnexpectedCalls);
        Assert.Equal(0, _h.Js.CallCount);
        Assert.Equal(0, _h.Inner.CallCount);
    }

    // ------------------------------------------------------------------------------------
    // Return to Choose must close A (cancel jobs, final flush) before Choose renders
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source, both controls.
    /// <list type="number">
    /// <item>A (no items) is open and settled; the wizard opens on the Game step.</item>
    /// <item>A running job (own token) and a pending group edit are added in memory; no Notify,
    /// so only a flush/close can write the edit.</item>
    /// <item><c>back-from-folder</c> first clicks Back Game → Folder and asserts that this is
    /// NOT a boundary (still open, no write, job untouched).</item>
    /// <item>The next project.json write is held, then the return-to-Choose control is clicked.</item>
    /// </list>
    /// Contract: the job is cancelled while still listed and before the flush starts; the held
    /// flush goes to A and carries the edit; Choose is NOT rendered and open/navigate controls
    /// are disabled while it is held; after release Choose renders with no workspace open, no
    /// "Continue", a reset session, and A holding the edit.
    ///
    /// Today both controls are plain <c>_step = Step.Choose</c> assignments
    /// (WorkspaceWizard.razor:31, 650-656): Choose renders at once, nothing is written or
    /// cancelled, A stays open and Choose offers Continue.</summary>
    [Theory]
    [InlineData("header-x")]
    [InlineData("back-from-folder")]
    public async Task ReturnToChoose_ClosesWorkspaceAndAwaitsFinalFlush_BeforeRenderingChoose(string control)
    {
        await _h.OpenAndSettleAsync(FolderA, WizardFixtures.ProjectFolderAWithoutItems());
        var cut = _h.Render();
        Assert.Equal(GameHeading, WizardDom.Heading(cut));
        Assert.False(WizardDom.ChooseRendered(cut));

        var groupA = _h.State.Project.Groups.Single(g => g.Name == GroupA);
        var job = WizardFixtures.RunningJob(groupA);
        _h.State.Jobs.Add(job);
        _h.State.Project.Groups.Add(WizardFixtures.PendingGroupEdit());
        var writesBefore = _h.Inner.Writes(ProjectFile).Count;
        Assert.DoesNotContain(PendingEditA, Facts(_h.Inner.ReadFile(FolderA, ProjectFile)).Groups);

        IElement trigger;
        if (control == "header-x")
        {
            trigger = cut.Find(WizardDom.BackToStart);
        }
        else
        {
            // Game -> Folder is not the boundary: nothing may close here.
            await _h.Click(WizardDom.Back(cut)).WaitAsync(WorkspaceBounds.Settle);
            Assert.Equal("Choose a folder", WizardDom.Heading(cut));
            Assert.True(_h.Workspace.IsOpen, "Back from Game closed the workspace; only Back from Folder may.");
            Assert.False(job.Cts.IsCancellationRequested, "Back from Game cancelled a running job.");
            Assert.Equal(writesBefore, _h.Inner.Writes(ProjectFile).Count);
            trigger = WizardDom.Back(cut);
        }

        var hold = _h.Inner.HoldNextWrite(ProjectFile);
        var cancelSeen = false;
        var flushStartedAtCancel = false;
        var listedAtCancel = false;
        using var registration = job.Cts.Token.Register(() =>
        {
            flushStartedAtCancel = hold.Started.IsCompleted;
            listedAtCancel = _h.State.Jobs.Contains(job);
            cancelSeen = true;
        });

        var click = _h.Click(trigger);
        try
        {
            await Task.WhenAny(hold.Started, click).WaitAsync(WorkspaceBounds.Signal);
        }
        catch (TimeoutException)
        {
            // Reported below: neither a flush nor the click's completion within the bound.
        }

        WorkspaceWriteRecord? flush = null;
        var chooseWhileHeld = false;
        List<string> enabledWhileHeld = [];
        if (hold.Started.IsCompletedSuccessfully)
        {
            flush = await hold.Started;
            await WizardHarness.DispatcherBarrier(cut); // the click's synchronous part has rendered
            chooseWhileHeld = WizardDom.ChooseRendered(cut);
            enabledWhileHeld = WizardDom.EnabledOpenOrNavigateControls(cut);
            hold.Release();
        }

        Exception? clickError = null;
        try
        {
            await click.WaitAsync(WorkspaceBounds.Settle);
        }
        catch (Exception ex)
        {
            clickError = ex;
        }

        var chooseAfter = WizardDom.ChooseRendered(cut);
        var resumeAfter = WizardDom.ResumeRendered(cut);
        var openAfter = _h.Workspace.IsOpen;
        var stored = Facts(_h.Inner.ReadFile(FolderA, ProjectFile));
        var memoryGroups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var jobsAfter = _h.State.Jobs.Count;
        AssertNoHttpOrUnscriptedJs();
        Assert.Equal(0, _h.Finished);

        var findings = new List<string>();
        if (flush is null)
        {
            findings.Add($"clicking {control} wrote no project.json (no CloseWorkspaceAsync final flush); " +
                         $"Choose rendered: {chooseAfter}, workspace still open: {openAfter}");
        }
        else
        {
            if (chooseWhileHeld)
            {
                findings.Add($"Choose was rendered while the final flush (write #{flush.Sequence}) was still held");
            }
            if (enabledWhileHeld.Count > 0)
            {
                findings.Add("while the close was in flight these controls were still enabled: " +
                             string.Join(", ", enabledWhileHeld));
            }
            if (flush.Folder != FolderA || !Facts(flush.Bytes).Groups.Contains(PendingEditA))
            {
                findings.Add($"the held flush (#{flush.Sequence}) went to '{flush.Folder}' as {Facts(flush.Bytes)}; " +
                             $"expected '{FolderA}' including group '{PendingEditA}'");
            }
        }
        if (!cancelSeen)
        {
            findings.Add($"the running job '{WizardFixtures.RunningJobA}' was never cancelled");
        }
        else
        {
            if (flushStartedAtCancel)
            {
                findings.Add("the running job was cancelled only after the final flush had started");
            }
            if (!listedAtCancel)
            {
                findings.Add("the running job was removed from Jobs before it was cancelled");
            }
        }
        if (clickError is not null)
        {
            findings.Add($"the click ended with {clickError.GetType().Name}: {clickError.Message}");
        }
        if (!chooseAfter)
        {
            findings.Add($"Choose was not rendered once the click completed (heading '{WizardDom.Heading(cut)}')");
        }
        if (openAfter)
        {
            findings.Add($"workspace '{_h.Workspace.Name}' is still open on Choose");
        }
        if (resumeAfter)
        {
            findings.Add($"Choose offers 'Continue' for '{FolderA}' (the workspace was never closed)");
        }
        if (!stored.Groups.Contains(PendingEditA))
        {
            findings.Add($"A's final edit '{PendingEditA}' is not in '{FolderA}/{ProjectFile}': {stored}");
        }
        if (memoryGroups.Contains(GroupA) || memoryGroups.Contains(PendingEditA) || jobsAfter > 0)
        {
            findings.Add($"the session was not reset: groups {Names(memoryGroups)}, {jobsAfter} job(s)");
        }
        // PREDICTED RED (both controls): "wrote no project.json ...", "never cancelled",
        // "still open on Choose", "offers 'Continue'", "final edit ... is not in", "not reset".
        Assert.True(findings.Count == 0, Report($"Return to Choose via {control}:", findings));
    }

    // ------------------------------------------------------------------------------------
    // After returning to Choose, opening an empty B must start clean and leave A complete
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source, both routes. A (no items) open and settled, plus a Ready
    /// job and a pending group edit in memory. × back to the start (precondition: Choose), then
    /// the picker (scripted to empty <c>ws-b</c>) or B's recent row. Afterwards the public
    /// <c>FlushAsync</c> settles B's load debounce deterministically.
    ///
    /// Also checked (passes today, guards the fix): the route click's FIRST interop call is the
    /// browser dialog / permission call itself, i.e. no flush was awaited in that click. This is
    /// only an interop-order proxy; whether Chrome still honours the click's user activation is
    /// NOT provable here and needs browser QA (README).</summary>
    [Theory]
    [InlineData("picker")]
    [InlineData("recent")]
    public async Task AfterReturnToChoose_OpeningEmptyB_StartsClean_AndAKeepsItsFinalEdit(string route)
    {
        _h.Inner.AddFolder(FolderB); // empty: no project.json
        _h.Inner.RememberRecent(WizardFixtures.RecentIdB, FolderB);
        await _h.OpenAndSettleAsync(FolderA, WizardFixtures.ProjectFolderAWithoutItems());
        var groupA = _h.State.Project.Groups.Single(g => g.Name == GroupA);
        _h.State.Jobs.Add(ReadyJob(groupA, JobLabelA));
        _h.State.Project.Groups.Add(WizardFixtures.PendingGroupEdit());

        var cut = _h.Render();
        Assert.Equal(GameHeading, WizardDom.Heading(cut));
        await _h.Click(cut.Find(WizardDom.BackToStart)).WaitAsync(WorkspaceBounds.Settle);
        Assert.True(WizardDom.ChooseRendered(cut), "precondition: × must end on Choose");

        var callsBefore = _h.Js.CallCount;
        IElement trigger;
        string expectedFirst;
        if (route == "picker")
        {
            _h.Inner.QueuePick(FolderB);
            trigger = cut.Find(WizardDom.Picker);
            expectedFirst = WorkspaceJsRuntime.PickWorkspace;
        }
        else
        {
            trigger = WizardDom.RecentOpen(cut, FolderB);
            expectedFirst = WorkspaceJsRuntime.WsOpenRecent;
        }
        await _h.Click(trigger).WaitAsync(WorkspaceBounds.Settle);
        var routeCalls = _h.Js.Calls.Skip(callsBefore).ToList();

        Assert.Equal(FolderB, _h.Workspace.Name);
        Assert.Equal(FolderB, _h.Inner.RootName);
        var heading = WizardDom.Heading(cut);
        var memoryGroups = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var activeGroup = _h.State.ActiveGroup?.Name;
        var memoryJobs = _h.State.Jobs.Select(j => j.VariantLabel ?? j.Id).ToList();

        await _h.SettleAutosaveAsync();
        var a = Facts(_h.Inner.ReadFile(FolderA, ProjectFile));
        var b = Facts(_h.Inner.ReadFile(FolderB, ProjectFile));
        AssertNoHttpOrUnscriptedJs();
        Assert.Equal(0, _h.Finished);

        var findings = new List<string>();
        if (routeCalls.FirstOrDefault() != expectedFirst)
        {
            findings.Add($"the {route} click's first interop call was '{routeCalls.FirstOrDefault()}', " +
                         $"not '{expectedFirst}' (calls: {Names(routeCalls)})");
        }
        if (heading != GameHeading)
        {
            findings.Add($"after opening empty '{FolderB}' the wizard shows '{heading}', not '{GameHeading}'");
        }
        if (memoryGroups.Contains(GroupA) || memoryGroups.Contains(PendingEditA))
        {
            findings.Add($"in memory after opening '{FolderB}' the project is still A's: groups {Names(memoryGroups)}");
        }
        if (activeGroup == GroupA)
        {
            findings.Add($"ActiveGroup is still A's '{GroupA}'");
        }
        if (memoryJobs.Contains(JobLabelA))
        {
            findings.Add($"A's job '{JobLabelA}' is still in the jobs rail");
        }
        if (b.Mentions(GroupA) || b.Mentions(PendingEditA) || b.Mentions(JobLabelA))
        {
            findings.Add($"'{FolderB}/{ProjectFile}' now holds A's content: {b}");
        }
        if (!a.Groups.Contains(PendingEditA))
        {
            findings.Add($"A's final edit '{PendingEditA}' never reached '{FolderA}/{ProjectFile}': {a}");
        }
        // PREDICTED RED (both routes): A's groups in memory, ActiveGroup, A's job, A's content
        // in B, A's edit missing from A. The first-call and heading facets pass today.
        Assert.True(findings.Count == 0,
            Report($"× back to Choose, then {FolderA} -> empty {FolderB} via {route}:", findings));
    }

    // ------------------------------------------------------------------------------------
    // A cancelled picker after returning to Choose: stay on Choose, clean, retry works
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source. A (no items) open and settled with a pending group edit;
    /// × back to the start; the picker is dismissed (scripted null); then retried onto empty
    /// <c>ws-b</c>.
    ///
    /// Contract: after the dismissal the wizard is still on Choose with the picker and Start new
    /// enabled, no workspace open, no "Continue", nothing of A's left in memory, and A already
    /// holding its edit; the retry is a second pickWorkspace that opens B and leaves Choose.
    ///
    /// Today: × does not close; the dismissed picker sets WorkspaceService.Name = null
    /// (WorkspaceService.cs:28) with no flush and no reset, so A's session stays in memory with no
    /// workspace to save it to, and A's edit is never written. The stay-on-Choose and retry facets
    /// pass today and guard a fix that could leave a busy flag set after a cancel.</summary>
    [Fact]
    public async Task AfterReturnToChoose_CancelledPicker_StaysOnCleanChoose_AndRetryOpens()
    {
        _h.Inner.AddFolder(FolderB);
        await _h.OpenAndSettleAsync(FolderA, WizardFixtures.ProjectFolderAWithoutItems());
        _h.State.Project.Groups.Add(WizardFixtures.PendingGroupEdit());

        var cut = _h.Render();
        Assert.Equal(GameHeading, WizardDom.Heading(cut));
        await _h.Click(cut.Find(WizardDom.BackToStart)).WaitAsync(WorkspaceBounds.Settle);
        Assert.True(WizardDom.ChooseRendered(cut), "precondition: × must end on Choose");

        var picksBefore = _h.Js.PickCalls;
        _h.Inner.QueuePick(null); // the user dismisses the dialog
        await _h.Click(cut.Find(WizardDom.Picker)).WaitAsync(WorkspaceBounds.Settle);

        var chooseAfterCancel = WizardDom.ChooseRendered(cut);
        var picker = cut.FindAll(WizardDom.Picker).FirstOrDefault();
        var pickerEnabled = picker is not null && WizardDom.IsEnabled(picker);
        var startNew = cut.FindAll(WizardDom.StartNew).FirstOrDefault();
        var startNewEnabled = startNew is not null && WizardDom.IsEnabled(startNew);
        var resumeAfterCancel = WizardDom.ResumeRendered(cut);
        var openAfterCancel = _h.Workspace.IsOpen;
        var memoryAfterCancel = _h.State.Project.Groups.Select(g => g.Name).ToList();
        var aAfterCancel = Facts(_h.Inner.ReadFile(FolderA, ProjectFile));

        var findings = new List<string>();
        if (!chooseAfterCancel)
        {
            findings.Add($"dismissing the picker left Choose (heading '{WizardDom.Heading(cut)}')");
        }
        if (!pickerEnabled)
        {
            findings.Add("after the dismissal the picker is missing or disabled, so there is no retry");
        }
        if (!startNewEnabled)
        {
            findings.Add("after the dismissal 'Start new project' is missing or disabled");
        }
        if (openAfterCancel)
        {
            findings.Add($"after the dismissal workspace '{_h.Workspace.Name}' is reported open");
        }
        if (resumeAfterCancel)
        {
            findings.Add("after the dismissal Choose offers 'Continue'");
        }
        if (memoryAfterCancel.Contains(GroupA) || memoryAfterCancel.Contains(PendingEditA))
        {
            findings.Add($"after the dismissal no workspace is open but StudioState still holds A's session: " +
                         $"groups {Names(memoryAfterCancel)}");
        }
        if (!aAfterCancel.Groups.Contains(PendingEditA))
        {
            findings.Add($"A's final edit '{PendingEditA}' is not in '{FolderA}/{ProjectFile}' " +
                         $"and no workspace is open to save it: {aAfterCancel}");
        }

        if (pickerEnabled)
        {
            _h.Inner.QueuePick(FolderB);
            await _h.Click(cut.Find(WizardDom.Picker)).WaitAsync(WorkspaceBounds.Settle);
            if (_h.Js.PickCalls - picksBefore != 2)
            {
                findings.Add($"expected 2 pickWorkspace calls (dismissed + retry), saw {_h.Js.PickCalls - picksBefore}");
            }
            if (_h.Workspace.Name != FolderB)
            {
                findings.Add($"the retry did not open '{FolderB}' (open: '{_h.Workspace.Name}')");
            }
            if (WizardDom.ChooseRendered(cut))
            {
                findings.Add("the retry opened a folder but the wizard stayed on Choose");
            }
        }
        AssertNoHttpOrUnscriptedJs();
        Assert.Equal(0, _h.Finished);
        // PREDICTED RED: "still holds A's session: groups [ws-a-group, ws-a-pending-edit]" and
        // "A's final edit ... is not in". Every stay-on-Choose and retry facet passes today.
        Assert.True(findings.Count == 0,
            Report("× back to Choose, dismiss the picker, retry:", findings));
    }

    // ------------------------------------------------------------------------------------
    // An open in flight disables the fork and a repeated click does not open twice
    // ------------------------------------------------------------------------------------

    /// <summary>RED on current source. No workspace open; the wizard is on Choose. Two pick holds
    /// are armed. The picker is clicked and its <c>pickWorkspace</c> is parked. While it is
    /// parked: every open/navigate control must be disabled, and a second click on the picker is
    /// dispatched ONLY if the picker is still enabled (a browser does not dispatch clicks to a
    /// disabled button; whether bUnit 1.40 does is not relied on). The first pick is then
    /// answered with <c>ws-a</c> (no items), which must open and land on the Game step.
    ///
    /// Today PickExistingAsync (WorkspaceWizard.razor:661-665) has no in-flight state: the picker
    /// and Start new stay enabled, and the second click starts a second pickWorkspace.</summary>
    [Fact]
    public async Task OpenInFlight_DisablesForkControls_AndRepeatedClickDoesNotOpenTwice()
    {
        _h.Inner.AddFolder(FolderA, WizardFixtures.ProjectFolderAWithoutItems());
        var first = _h.Js.HoldNextPick();
        var second = _h.Js.HoldNextPick();

        var cut = _h.Render();
        Assert.True(WizardDom.ChooseRendered(cut));
        var picker = cut.Find(WizardDom.Picker);
        Assert.True(WizardDom.IsEnabled(picker));

        var click1 = _h.Click(picker);
        Assert.Equal(1, await first.Started.WaitAsync(WorkspaceBounds.Signal));
        await WizardHarness.DispatcherBarrier(cut); // the click's synchronous part has rendered
        var enabledWhileOpening = WizardDom.EnabledOpenOrNavigateControls(cut);

        Task? click2 = null;
        if (cut.FindAll(WizardDom.Picker).FirstOrDefault() is { } again && WizardDom.IsEnabled(again))
        {
            click2 = _h.Click(again);
            await WizardHarness.DispatcherBarrier(cut);
        }
        var picksWhileFirstParked = _h.Js.PickCalls;

        _h.Inner.QueuePick(FolderA);
        first.Release();
        await first.Settled.WaitAsync(WorkspaceBounds.Signal);
        Exception? firstError = null;
        try
        {
            await click1.WaitAsync(WorkspaceBounds.Settle);
        }
        catch (Exception ex)
        {
            firstError = ex;
        }
        var nameAfterFirst = _h.Workspace.Name;
        var headingAfterFirst = WizardDom.Heading(cut);

        // Only now resolve a duplicate, as a dismissed dialog, so it cannot touch the result above.
        if (second.IsClaimed)
        {
            second.Cancel();
        }
        if (click2 is not null)
        {
            try
            {
                await click2.WaitAsync(WorkspaceBounds.Settle);
            }
            catch
            {
                // Its outcome is not asserted; the duplicate itself is the finding.
            }
        }
        AssertNoHttpOrUnscriptedJs();
        Assert.Equal(0, _h.Finished);

        var findings = new List<string>();
        if (enabledWhileOpening.Count > 0)
        {
            findings.Add("while the first pick was in flight these controls were still enabled: " +
                         string.Join(", ", enabledWhileOpening));
        }
        if (picksWhileFirstParked > 1)
        {
            findings.Add($"{picksWhileFirstParked} pickWorkspace calls started while the first was still in flight");
        }
        if (firstError is not null)
        {
            findings.Add($"the first click ended with {firstError.GetType().Name}: {firstError.Message}");
        }
        if (nameAfterFirst != FolderA)
        {
            findings.Add($"the first pick did not leave '{FolderA}' open (open: '{nameAfterFirst}')");
        }
        if (headingAfterFirst != GameHeading)
        {
            findings.Add($"after opening '{FolderA}' the wizard shows '{headingAfterFirst}', not '{GameHeading}'");
        }
        // PREDICTED RED: "still enabled: <button class="cta2-btn wizard-recents-pick"> 'Open a
        // folder', <button class="wizard-choice"> 'Start new project' ..." and "2 pickWorkspace
        // calls started while the first was still in flight".
        Assert.True(findings.Count == 0, Report("Picker clicked while an open is in flight:", findings));
    }

    // ------------------------------------------------------------------------------------
    // Control: Back inside setup is not a boundary
    // ------------------------------------------------------------------------------------

    /// <summary>GREEN today, and must stay green. A WITH an item (the linked
    /// <see cref="WorkspaceFixtures.ProjectFolderA"/>) opens on the Data step, which renders
    /// <c>InputFile</c> (its framework init call is the one scripted non-workspace call). Back
    /// three times: Data → Source → Game → Folder. At every step the workspace stays open on A,
    /// nothing is written, the in-memory project keeps A's item, Choose is not shown, and
    /// OnFinished is not raised. The Folder step names the open folder.</summary>
    [Fact]
    public async Task Control_BackFromDataToFolder_NeverClosesTheWorkspace()
    {
        await _h.OpenAndSettleAsync(FolderA, ProjectFolderA());
        var cut = _h.Render();
        Assert.Equal("Import the game data", WizardDom.Heading(cut));
        var writesBefore = _h.Inner.Writes(ProjectFile).Count;

        foreach (var expected in new[] { "Where is your copy?", GameHeading, "Choose a folder" })
        {
            await _h.Click(WizardDom.Back(cut)).WaitAsync(WorkspaceBounds.Settle);
            Assert.Equal(expected, WizardDom.Heading(cut));
            Assert.False(WizardDom.ChooseRendered(cut), $"Back to '{expected}' showed Choose.");
            Assert.True(_h.Workspace.IsOpen, $"Back to '{expected}' closed the workspace.");
            Assert.Equal(FolderA, _h.Workspace.Name);
            Assert.Equal(writesBefore, _h.Inner.Writes(ProjectFile).Count);
            Assert.Contains(ItemA, _h.State.Project.Items.Select(i => i.Name));
        }
        Assert.Equal(FolderA, cut.Find(".wizard-action .loaded-source code").TextContent.Trim());
        Assert.Equal(0, _h.Finished);
        AssertNoHttpOrUnscriptedJs();
    }
}
