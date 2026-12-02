using System.Globalization;

namespace ged_banque.Infrastructure;

/// <summary>
/// The one culture of the application: dates, numbers and sizes are shown the French way (19/11/2026, 1,5 Ko) whatever the regional
/// settings of the account the server runs under. <see cref="Apply"/> is the first line of Program, so the web site, its background
/// services and the emergency commands all use it.
/// Text that code reads back (CSV import and export, file names, URLs, query strings) never relies on it: it is written with
/// <see cref="CultureInfo.InvariantCulture"/> or an ISO format explicitly.
/// </summary>
public static class AppCulture
{
    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Makes <see cref="Culture"/> the default of every thread of the process that does not set its own.</summary>
    public static void Apply()
    {
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
    }
}
