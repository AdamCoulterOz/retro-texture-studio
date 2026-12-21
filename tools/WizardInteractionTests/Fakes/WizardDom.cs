using AngleSharp.Dom;
using Bunit;
using TextureStudio.App.Pages;

namespace WizardInteractionTests.Fakes;

/// <summary>Read-only probes of the rendered wizard, by the classes WorkspaceWizard.razor
/// renders. Nothing here calls into the component; clicks go through bUnit's DOM event
/// dispatch in the tests.</summary>
internal static class WizardDom
{
    public const string BackToStart = ".wizard-head .close-btn";
    public const string NavButtons = ".wizard-nav button";
    public const string Choices = ".wizard-choices";
    public const string Picker = ".wizard-recents-pick";
    public const string StartNew = "button.wizard-choice";
    public const string Resume = ".wizard-resume";
    public const string Title = "#wizard-title";

    /// <summary>Every control that navigates, opens or closes: header, nav row, the fork's
    /// choices (picker, recents, start new, forget) and the resume/folder actions.</summary>
    public const string OpenOrNavigateControls =
        ".wizard-head button, .wizard-nav button, .wizard-choices button, .wizard-resume button, .wizard-action button";

    public static bool ChooseRendered(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll(Choices).Count > 0;

    public static bool ResumeRendered(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll(Resume).Count > 0;

    public static string? Heading(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll(Title).FirstOrDefault()?.TextContent.Trim();

    public static IElement Back(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll(NavButtons).Single(b => b.TextContent.Trim() == "Back");

    public static IElement RecentOpen(IRenderedComponent<WorkspaceWizard> cut, string name) =>
        cut.Find($".recent-open[title='open {name}']");

    public static bool IsEnabled(IElement element) => !element.HasAttribute("disabled");

    /// <summary>Descriptions of the open/navigate controls that are present AND enabled.</summary>
    public static List<string> EnabledOpenOrNavigateControls(IRenderedComponent<WorkspaceWizard> cut) =>
        cut.FindAll(OpenOrNavigateControls)
            .Where(IsEnabled)
            .Select(Describe)
            .ToList();

    public static string Describe(IElement element)
    {
        var text = string.Join(' ', element.TextContent.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var title = element.GetAttribute("title");
        return $"<{element.LocalName} class=\"{element.ClassName}\">" +
               (text.Length > 0 ? $" '{text}'" : "") +
               (title is { Length: > 0 } ? $" (title '{title}')" : "");
    }
}
