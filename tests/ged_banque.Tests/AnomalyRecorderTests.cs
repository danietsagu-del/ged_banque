using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The anomalies recorder: one line per type, document and person per hour, with the request origin.
/// </summary>
public sealed class AnomalyRecorderTests
{
    private sealed class FixedUser(Employe? employee) : ICurrentUser
    {
        public string? UserId => null;
        public Task<AccessSubject?> GetSubjectAsync() => Task.FromResult<AccessSubject?>(null);
        public Task<Employe?> GetEmployeAsync() => Task.FromResult(employee);
        public Task<bool> TwoFactorEnabledAsync() => Task.FromResult(false);
        public Task<bool> MustChangePasswordAsync() => Task.FromResult(false);
    }

    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string email)
    {
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> AgentAsync(IsolatedHost host, string direction)
    {
        var email = $"anom-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, direction);
        return email;
    }

    private static async Task<List<AnomalieLog>> AnomaliesAsync(IsolatedHost host, Guid? documentId = null)
    {
        await using var db = host.NewContext();
        return await db.AnomaliesLog.AsNoTracking()
            .Where(a => a.TypeAnomalie == TypeAnomalie.AccesNonAutorise && (documentId == null || a.DocumentId == documentId))
            .ToListAsync();
    }

    private static async Task<Guid> SecondVersionAsync(IsolatedHost host, Guid documentId)
    {
        await using var db = host.NewContext();
        var second = new VersionDocument
        {
            DocumentId = documentId, NumeroVersion = 2, EstActive = false, DateDebutValidite = DateTime.Now, CheminFichier = "document/x/b.pdf"
        };
        db.Versions.Add(second);
        await db.SaveChangesAsync();
        return second.Id;
    }

    [Fact]
    public async Task The_recorder_writes_one_line_then_nothing_within_the_hour_and_again_for_another_type_document_or_hour()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var first = await PublishedDocuments.CreateAsync(host, "Anomalie A", "AUD");
        var second = await PublishedDocuments.CreateAsync(host, "Anomalie B", "AUD");
        Employe employee;
        await using (var lookup = host.NewContext())
            employee = await lookup.Employes.AsNoTracking().SingleAsync(e => e.Id == first.AuthorId);

        async Task RecordAsync(TypeAnomalie type, Guid? documentId, string? origin = null)
        {
            await using var db = host.NewContext();
            var accessor = new HttpContextAccessor();
            if (origin is not null)
            {
                accessor.HttpContext = new DefaultHttpContext();
                accessor.HttpContext.Request.Headers["Sec-Fetch-Site"] = origin;
            }

            await new AnomalyRecorder(db, new FixedUser(employee), host.Factory.Clock, accessor)
                .RecordAsync(type, "Description.", documentId);
        }

        await RecordAsync(TypeAnomalie.AccesNonAutorise, first.DocumentId);
        Assert.Single(await AnomaliesAsync(host, first.DocumentId));

        // The same call again, a little later, within the hour: nothing is written.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(30));
        await RecordAsync(TypeAnomalie.AccesNonAutorise, first.DocumentId);
        Assert.Single(await AnomaliesAsync(host, first.DocumentId));

        // Another type, or another document: a new line each.
        await RecordAsync(TypeAnomalie.TentativeModification, first.DocumentId);
        await RecordAsync(TypeAnomalie.AccesNonAutorise, second.DocumentId, origin: "cross-site");
        await using (var db = host.NewContext())
        {
            Assert.Equal(1, await db.AnomaliesLog.CountAsync(a => a.TypeAnomalie == TypeAnomalie.TentativeModification && a.DocumentId == first.DocumentId));
            var other = await db.AnomaliesLog.SingleAsync(a => a.DocumentId == second.DocumentId);
            Assert.Equal("Description. [origine : cross-site]", other.Description); // the origin is appended when it is a known value
            Assert.Equal(employee.Id, other.EmployeId);
            Assert.False(other.EstResolue);
        }

        // An origin that is not one of the known values is not written; nor is one when there is no HTTP request.
        await RecordAsync(TypeAnomalie.DocumentObsolete, first.DocumentId, origin: "<script>");
        await RecordAsync(TypeAnomalie.EmpreinteNonConforme, first.DocumentId);
        await using (var db = host.NewContext())
        {
            Assert.Equal("Description.", (await db.AnomaliesLog.SingleAsync(a => a.TypeAnomalie == TypeAnomalie.DocumentObsolete)).Description);
            Assert.Equal("Description.", (await db.AnomaliesLog.SingleAsync(a => a.TypeAnomalie == TypeAnomalie.EmpreinteNonConforme)).Description);
        }

        // More than an hour after the first line, the same call is written again.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(31));
        await RecordAsync(TypeAnomalie.AccesNonAutorise, first.DocumentId);
        Assert.Equal(2, (await AnomaliesAsync(host, first.DocumentId)).Count);
    }
}
