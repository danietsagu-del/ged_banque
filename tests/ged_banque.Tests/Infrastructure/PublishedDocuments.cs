using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ged_banque.Tests.Infrastructure;

/// <summary>A published document (notes de service, version 1 active, visible to everybody) and its notification, for the tests of one isolated host.</summary>
internal static class PublishedDocuments
{
    /// <summary>The document and its author, an editor of <paramref name="direction"/> (who may therefore notify about it).</summary>
    public static async Task<(Guid DocumentId, Guid AuthorId, string AuthorEmail)> CreateAsync(IsolatedHost host, string title, string direction = "AUD")
    {
        var authorEmail = $"author-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, authorEmail, RoleNames.Editeur, direction);

        await using var db = host.NewContext();
        var author = await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == userId);
        var type = await db.TypesDocument.AsNoTracking().FirstAsync(t => t.CodeReference == "NSE");
        var category = await db.Categories.AsNoTracking().FirstAsync(c => c.TypeDocumentId == type.Id);
        var document = new Document
        {
            Reference = "T-" + Guid.NewGuid().ToString("N")[..8], Titre = title, DirectionId = author.DirectionId, CategorieId = category.Id,
            TypeDocumentId = type.Id, EmployeId = author.Id, DatePublication = DateTime.Now, EstActif = true, VisibleParTous = true
        };
        db.Documents.Add(document);
        db.Versions.Add(new VersionDocument
        {
            DocumentId = document.Id, NumeroVersion = 1, EstActive = true, DateDebutValidite = DateTime.Now, CheminFichier = "document/x/a.pdf"
        });
        await db.SaveChangesAsync();
        return (document.Id, author.Id, authorEmail);
    }

    /// <summary>Notifies by e-mail through the service, as <paramref name="authorId"/>.</summary>
    public static async Task<AnnouncementOutcome> NotifyAsync(IsolatedHost host, Guid documentId, Guid authorId, string recipients)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var author = await db.Employes.SingleAsync(e => e.Id == authorId);
        return await scope.ServiceProvider.GetRequiredService<IPublicationAnnouncementService>()
            .SendAsync(documentId, "Objet de la notification", "Texte de la notification", recipients, author);
    }
}
