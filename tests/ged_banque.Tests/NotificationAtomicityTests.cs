using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.3: a notification and its e-mails are saved in ONE SaveChanges: either both exist or neither does.</summary>
public sealed class NotificationAtomicityTests
{
    private sealed class FailFirstEmailSave : SaveChangesInterceptor
    {
        private int _failed;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var queuing = eventData.Context!.ChangeTracker.Entries<CourrielSortant>().Any(e => e.State == EntityState.Added);
            if (queuing && Interlocked.Exchange(ref _failed, 1) == 0) throw new DbUpdateException("simulated failure while queuing the e-mail");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task A_failure_while_queuing_the_email_leaves_no_notification_behind_and_the_retry_creates_both()
    {
        var once = new FailFirstEmailSave();
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "smtp.test" },
            services => services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(once)));
        _ = host.Factory.Server;
        await GedFixture.CreateUserAsync(host.Services, $"adm-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        var agentUser = await GedFixture.CreateUserAsync(host.Services, $"agent-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire);

        Guid requestId;
        await using (var db = host.NewContext())
        {
            var requester = await db.Employes.FirstAsync(e => e.UtilisateurId == agentUser);
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            var document = new Document
            {
                Reference = "NA-1", Titre = "t", DatePublication = DateTime.Now, EmployeId = requester.Id, DirectionId = requester.DirectionId,
                CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id)).Id, TypeDocumentId = type.Id, Statut = StatutDocument.Archive
            };
            var request = new DemandeAccesDocument { Document = document, DemandeurId = requester.Id, DateDemande = DateTime.Now, Motif = "m", Numero = 1 };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            requestId = request.Id;
        }

        using (var scope = host.Services.CreateScope())
            await Assert.ThrowsAnyAsync<Exception>(() => scope.ServiceProvider.GetRequiredService<INotificationService>().NotifierNouvelleDemandeAsync(requestId));

        await using (var db = host.NewContext())
        {
            Assert.Equal(0, await db.Notifications.CountAsync()); // not a notification without its e-mail
            Assert.Equal(0, await db.CourrielsSortants.CountAsync());
        }

        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<INotificationService>().NotifierNouvelleDemandeAsync(requestId); // the interceptor is spent

        await using var final = host.NewContext();
        Assert.True(await final.Notifications.CountAsync() > 0);
        Assert.True(await final.CourrielsSortants.CountAsync() > 0);
    }
}
