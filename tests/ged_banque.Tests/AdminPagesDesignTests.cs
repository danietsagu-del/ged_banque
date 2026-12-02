using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The settings and administration pages (accounts, directions, document types, categories, audit log, access requests,
/// notifications) keep the design rules: no inline style, and every page answers with exactly one main heading.
/// </summary>
public sealed class AdminPagesDesignTests
{
    private static readonly string[] Views =
    [
        "User/Index", "User/Create", "User/Edit", "User/EditProfile",
        "Direction/Index", "Direction/Create", "Direction/Edit",
        "TypeDocument/Index", "TypeDocument/Create", "TypeDocument/Edit",
        "Categorie/Index", "Categorie/Create", "Categorie/Edit",
        "AuditLog/Index", "DemandesAcces/Index", "Notifications/Index", "Documents/MesDemandes",
    ];

    private static readonly string[] ListPages =
    [
        "/User", "/Direction", "/TypeDocument", "/Categorie", "/AuditLog", "/DemandesAcces", "/Notifications", "/Documents/MesDemandes",
    ];

    // The pages that open a form (no record needed) and the profile page.
    private static readonly string[] FormPages =
    [
        "/User/Create", "/Direction/Create", "/TypeDocument/Create", "/Categorie/Create", "/User/EditProfile",
    ];

    [Fact]
    public void No_administration_view_holds_an_inline_style_or_a_style_block()
    {
        var offenders = Views
            .Select(v => (View: v, Text: File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", v + ".cshtml"))))
            .Where(v => v.Text.Contains("style=\"", StringComparison.OrdinalIgnoreCase) || v.Text.Contains("<style", StringComparison.OrdinalIgnoreCase))
            .Select(v => v.View)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public async Task Every_administration_page_answers_an_administrator_with_exactly_one_main_heading()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        await using (var db = host.NewContext())
        {
            // A pending request and an unread notification, so that the rows of both pages are drawn and not only their empty state.
            var doc = await PublishedDocuments.CreateAsync(host, "Note de service");
            var employeId = (await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == userId)).Id;
            db.DemandesAcces.Add(new DemandeAccesDocument
            {
                DocumentId = doc.DocumentId, DemandeurId = employeId, DateDemande = DateTime.Now, Motif = "besoin",
                Statut = StatutDemandeAcces.EnAttente, Numero = 1
            });
            db.Notifications.Add(new Notification
            {
                DestinataireId = employeId, Type = TypeNotification.NouvelleDemandeAcces, Titre = "Nouvelle demande", Message = "Une demande attend"
            });
            await db.SaveChangesAsync();
        }

        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var problems = new List<string>();
        foreach (var url in ListPages.Concat(FormPages).Append("/AuditLog?Resultat=Succes&Acteur=admin"))
        {
            var response = await client.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                problems.Add($"{url}: {(int)response.StatusCode}");
                continue;
            }

            var headings = Regex.Matches(await response.Content.ReadAsStringAsync(), "<h1[\\s>]").Count;
            if (headings != 1) problems.Add($"{url}: {headings} main heading(s)");
        }

        Assert.Empty(problems);
    }
}
