using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.3a: one gate for every change of status of an access request, purge of the copy, quiet for disabled accounts.</summary>
[Collection(GedCollection.Name)]
public sealed class AccessRequestLifecycleTests(GedFixture fixture) : IAsyncLifetime
{
    private static int _next = 300_000;

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task Lifecycle(Func<IAccessRequestLifecycle, Task> action) =>
        InScopeAsync(async sp => { await action(sp.GetRequiredService<IAccessRequestLifecycle>()); return 0; });

    private async Task<(string UserId, Guid EmployeId)> NewRequesterAsync()
    {
        var userId = await fixture.CreateUserAsync($"req-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire, "JUR");
        var employe = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync());
        return (userId, employe);
    }

    private Task<Guid> NewDocumentAsync() => InScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var document = new Document
        {
            Reference = "LC-" + Guid.NewGuid().ToString("N")[..8], Titre = "t", DatePublication = DateTime.Now,
            EmployeId = (await db.Employes.FirstAsync()).Id, DirectionId = (await db.Directions.FirstAsync(d => d.Code == "AUD")).Id,
            CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id)).Id, TypeDocumentId = type.Id,
            Statut = StatutDocument.Archive, DateArchivage = DateTime.Now
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    });

    private async Task<(Guid Id, string? Physical)> AddAsync(Guid documentId, Guid employe, StatutDemandeAcces status, bool withCopy = false)
    {
        var number = Interlocked.Increment(ref _next);
        string? logical = null, physical = null;
        if (withCopy)
        {
            logical = $"temporaire/Demande_{number}/f.pdf";
            physical = Path.Combine(Root, "temporaire", $"Demande_{number}", "f.pdf");
            Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
            await File.WriteAllBytesAsync(physical, [1, 2, 3]);
        }

        var id = await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var request = new DemandeAccesDocument
            {
                DocumentId = documentId, DemandeurId = employe, DateDemande = DateTime.Now, Motif = "m", Statut = status, Numero = number,
                CheminFichierTemporaire = logical, DateMiseADisposition = withCopy ? DateTime.Now : null,
                DateExpirationAcces = withCopy ? DateTime.Now.AddHours(1) : null
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            return request.Id;
        });
        return (id, physical);
    }

    private Task<DemandeAccesDocument> LoadAsync(Guid id) =>
        InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == id));

    [Fact]
    public async Task CloseForUser_refuses_pending_revokes_accepted_purges_copies_and_leaves_finished_requests()
    {
        var (userId, employe) = await NewRequesterAsync();
        var pending = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.EnAttente);
        var accepted = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.Acceptee, withCopy: true);
        var refused = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.Refusee);
        var revoked = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.Revoquee);

        var closed = await InScopeAsync(sp => sp.GetRequiredService<IAccessRequestLifecycle>().CloseForUserAsync(userId, "Compte désactivé"));

        Assert.Equal(2, closed);
        Assert.Equal(StatutDemandeAcces.Refusee, (await LoadAsync(pending.Id)).Statut);
        var acceptedAfter = await LoadAsync(accepted.Id);
        Assert.Equal(StatutDemandeAcces.Revoquee, acceptedAfter.Statut);
        Assert.Equal("Compte désactivé", acceptedAfter.MotifDecision);
        Assert.Null(acceptedAfter.CheminFichierTemporaire);
        Assert.False(File.Exists(accepted.Physical!));
        Assert.Equal(StatutDemandeAcces.Refusee, (await LoadAsync(refused.Id)).Statut);
        Assert.Equal(StatutDemandeAcces.Revoquee, (await LoadAsync(revoked.Id)).Statut);
        Assert.Equal(2, await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.RequestAutoClosed)));
    }

    [Fact]
    public async Task CloseForDocument_touches_only_that_document()
    {
        var (_, a) = await NewRequesterAsync();
        var (_, b) = await NewRequesterAsync();
        var target = await NewDocumentAsync();
        var other = await NewDocumentAsync();
        var one = await AddAsync(target, a, StatutDemandeAcces.EnAttente);
        var two = await AddAsync(target, b, StatutDemandeAcces.Acceptee, withCopy: true);
        var elsewhere = await AddAsync(other, a, StatutDemandeAcces.EnAttente);

        var closed = await InScopeAsync(sp => sp.GetRequiredService<IAccessRequestLifecycle>().CloseForDocumentAsync(target, "Document bloqué"));

        Assert.Equal(2, closed);
        Assert.Equal(StatutDemandeAcces.Refusee, (await LoadAsync(one.Id)).Statut);
        Assert.Equal(StatutDemandeAcces.Revoquee, (await LoadAsync(two.Id)).Statut);
        Assert.False(File.Exists(two.Physical!));
        Assert.Equal(StatutDemandeAcces.EnAttente, (await LoadAsync(elsewhere.Id)).Statut);
    }

    [Theory]
    [InlineData(StatutDemandeAcces.Refusee, StatutDemandeAcces.Acceptee)]
    [InlineData(StatutDemandeAcces.Revoquee, StatutDemandeAcces.Refusee)]
    [InlineData(StatutDemandeAcces.Acceptee, StatutDemandeAcces.Refusee)]
    [InlineData(StatutDemandeAcces.EnAttente, StatutDemandeAcces.Revoquee)]
    [InlineData(StatutDemandeAcces.Acceptee, StatutDemandeAcces.Acceptee)]
    public async Task A_forbidden_transition_throws_and_changes_nothing(StatutDemandeAcces from, StatutDemandeAcces to)
    {
        var (_, employe) = await NewRequesterAsync();
        var request = await AddAsync(await NewDocumentAsync(), employe, from);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Lifecycle(l => l.DecideAsync(request.Id, to, null, "x")));
        Assert.Equal(from, (await LoadAsync(request.Id)).Statut);
    }

    [Fact]
    public async Task Revoking_a_request_that_is_not_accepted_is_refused()
    {
        var (_, employe) = await NewRequesterAsync();
        var request = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.EnAttente);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Lifecycle(l => l.RevokeAndPurgeAsync(request.Id, "x", null)));
    }

    [Fact]
    public async Task A_copy_already_gone_is_not_an_error_and_the_path_is_cleared()
    {
        var (_, employe) = await NewRequesterAsync();
        var request = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.Acceptee, withCopy: true);
        File.Delete(request.Physical!);

        await Lifecycle(l => l.RevokeAndPurgeAsync(request.Id, "x", null));

        var after = await LoadAsync(request.Id);
        Assert.Equal(StatutDemandeAcces.Revoquee, after.Statut);
        Assert.Null(after.CheminFichierTemporaire);
    }

    [Fact]
    public async Task A_locked_copy_keeps_its_path_so_that_a_later_pass_can_retry()
    {
        var (_, employe) = await NewRequesterAsync();
        var request = await AddAsync(await NewDocumentAsync(), employe, StatutDemandeAcces.Acceptee, withCopy: true);

        using (new FileStream(request.Physical!, FileMode.Open, FileAccess.Read, FileShare.None))
            await Lifecycle(l => l.RevokeAndPurgeAsync(request.Id, "x", null));

        var after = await LoadAsync(request.Id);
        Assert.Equal(StatutDemandeAcces.Revoquee, after.Statut); // the access is closed regardless
        Assert.NotNull(after.CheminFichierTemporaire);           // the file is still there: kept for the next purge pass
    }

    [Fact]
    public async Task A_disabled_requester_gets_no_notification_and_no_email_an_active_one_does()
    {
        var (_, activeEmploye) = await NewRequesterAsync();
        var (disabledUser, disabledEmploye) = await NewRequesterAsync();
        var document = await NewDocumentAsync();
        var active = await AddAsync(document, activeEmploye, StatutDemandeAcces.Acceptee);
        var disabled = await AddAsync(document, disabledEmploye, StatutDemandeAcces.Acceptee);
        var disabledEmail = await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var user = await db.Users.SingleAsync(u => u.Id == disabledUser);
            user.EstActif = false;
            await db.SaveChangesAsync();
            return user.Email!;
        });

        await Lifecycle(async l =>
        {
            await l.RevokeAndPurgeAsync(active.Id, "x", null);
            await l.RevokeAndPurgeAsync(disabled.Id, "x", null);
        });

        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            Assert.True(await db.Notifications.AnyAsync(n => n.DestinataireId == activeEmploye));
            Assert.False(await db.Notifications.AnyAsync(n => n.DestinataireId == disabledEmploye));
            Assert.False(await db.CourrielsSortants.AnyAsync(c => c.Destinataire == disabledEmail));
            return 0;
        });
    }
}
