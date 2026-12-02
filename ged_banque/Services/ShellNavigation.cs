namespace ged_banque.Services;

/// <summary>
/// Which folder of the sidebar is open, which one holds the current page, and the section named in the top bar's breadcrumb.
/// The sidebar is split into folders that unfold: Documents (every space, the guide, access requests), Paramétrage (categories,
/// directions, types) and Administration (users, dashboard, audit), the last two for administrators only. The folder holding
/// the current page is open; Documents is open on every other page. "Mon profil" lives in the User controller but belongs to
/// nobody's folder.
/// </summary>
public sealed record ShellNavigation(
    bool DocumentsOpen,
    bool DocumentsActive,
    bool SettingsActive,
    bool AdministrationActive,
    bool UsersPage,
    string? Section)
{
    public const string DocumentsSection = "Documents";
    public const string SettingsSection = "Paramétrage";
    public const string AdministrationSection = "Administration";

    public static ShellNavigation For(string controller, string action, bool isAdministrator)
    {
        bool profilePage = controller == "User" && action == "EditProfile";
        bool usersPage = controller == "User" && !profilePage;
        bool settingsActive = controller is "Categorie" or "Direction" or "TypeDocument";
        bool administrationActive = isAdministrator && (usersPage || controller is "Supervision" or "AuditLog" or "ComplianceReports");
        bool documentsOpen = !settingsActive && !administrationActive;
        bool documentsActive = documentsOpen && !profilePage;

        // The breadcrumb names a section only for the pages of a folder: an explicit list, so that a page of nobody's folder
        // (profile, notifications, access denied, errors...) is never labelled "Documents".
        bool documentsPage = controller is "Espace" or "Documents" or "GuideUtilisation" or "DemandesAcces" or "NotesDeService" or "Procedures";
        string? section = settingsActive ? SettingsSection
            : administrationActive ? AdministrationSection
            : documentsActive && documentsPage ? DocumentsSection
            : null;

        return new ShellNavigation(documentsOpen, documentsActive, settingsActive, administrationActive, usersPage, section);
    }
}
