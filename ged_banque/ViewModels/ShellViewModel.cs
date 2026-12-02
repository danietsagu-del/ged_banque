using ged_banque.Services;

namespace ged_banque.ViewModels;

/// <summary>What the shell's partials (sidebar, top bar) need from the layout: who is signed in, the menu state and the page.</summary>
public sealed record ShellViewModel(
    LayoutState State,
    ShellNavigation Navigation,
    string Controller,
    string Action,
    string Slug,
    string? PageTitle,
    string? BackController,
    string? BackAction,
    string BackLabel)
{
    /// <summary>"active" when the current page is in <paramref name="controller"/>, for the sidebar links.</summary>
    public string ActiveFor(string controller) => Controller == controller ? "active" : "";
}
