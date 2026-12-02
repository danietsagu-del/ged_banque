using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Options;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.pre, PR 3: application lock, ambient transaction, public links and shared key ring.</summary>
public sealed class SharedInfrastructureTests
{
    private static async Task<IsolatedHost> MigratedHostAsync()
    {
        var host = await IsolatedHost.CreateAsync();
        await using var db = host.NewContext();
        await db.Database.MigrateAsync();
        return host;
    }

    // --- SqlAppLock ---------------------------------------------------------------------------------------

    [Fact]
    public async Task The_application_lock_requires_an_open_transaction()
    {
        await using var host = await MigratedHostAsync();
        await using var db = host.NewContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() => SqlAppLock.AcquireAsync(db, "resource"));
    }

    [Fact]
    public async Task A_second_transaction_waits_then_times_out_while_the_first_holds_the_lock()
    {
        await using var host = await MigratedHostAsync();
        await using var first = host.NewContext();
        await using var second = host.NewContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await SqlAppLock.AcquireAsync(first, "numbering");

        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        var failure = await Assert.ThrowsAsync<AppLockTimeoutException>(
            () => SqlAppLock.AcquireAsync(second, "numbering", timeoutMilliseconds: 300));
        Assert.Equal("numbering", failure.Resource);

        // A different resource is not blocked.
        await SqlAppLock.AcquireAsync(second, "other", timeoutMilliseconds: 300);
    }

    [Fact]
    public async Task The_lock_is_released_by_the_commit_and_by_the_rollback()
    {
        await using var host = await MigratedHostAsync();

        foreach (var commit in new[] { true, false })
        {
            await using (var first = host.NewContext())
            {
                await using var tx = await first.Database.BeginTransactionAsync();
                await SqlAppLock.AcquireAsync(first, "numbering");
                if (commit) await tx.CommitAsync(); else await tx.RollbackAsync();
            }

            await using var second = host.NewContext();
            await using var secondTx = await second.Database.BeginTransactionAsync();
            await SqlAppLock.AcquireAsync(second, "numbering", timeoutMilliseconds: 300); // granted at once
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_invalid_resource_name_is_refused(string resource)
    {
        await using var host = await MigratedHostAsync();
        await using var db = host.NewContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => SqlAppLock.AcquireAsync(db, resource));
        await Assert.ThrowsAsync<ArgumentException>(() => SqlAppLock.AcquireAsync(db, new string('x', 256)));
    }

    [Fact]
    public async Task A_timed_out_lock_gives_the_french_409_page_and_never_a_500()
    {
        var filter = new AppLockTimeoutFilter(NullLogger<AppLockTimeoutFilter>.Instance);
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), new List<IFilterMetadata>())
        {
            Exception = new AppLockTimeoutException("numbering")
        };

        filter.OnException(context);

        var view = Assert.IsType<ViewResult>(context.Result);
        Assert.Equal(StatusCodes.Status409Conflict, view.StatusCode);
        Assert.True(context.ExceptionHandled);

        // Any other exception is left alone.
        var other = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), new List<IFilterMetadata>())
        {
            Exception = new InvalidOperationException("boom")
        };
        filter.OnException(other);
        Assert.Null(other.Result);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_409_page_says_an_identical_operation_is_in_progress()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();
        var email = $"a-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, ged_banque.Models.Enums.RoleNames.AdministrateurIT);
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);

        var response = await client.GetAsync("/Home/CodeStatut?code=409");

        var body = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Une opération identique est en cours, réessayez dans un instant.", body);
    }

    // --- AmbientTransaction -------------------------------------------------------------------------------

    [Fact]
    public async Task Alone_the_helper_opens_commits_and_closes_its_own_transaction()
    {
        await using var host = await MigratedHostAsync();
        await using (var db = host.NewContext())
        {
            await AmbientTransaction.RunAsync(db, async () =>
            {
                Assert.NotNull(db.Database.CurrentTransaction);
                db.Directions.Add(new Direction { Nom = "Alone", Code = "ALN" });
                await db.SaveChangesAsync();
            });
            Assert.Null(db.Database.CurrentTransaction);
        }

        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Directions WHERE Code = 'ALN'"));
    }

    [Fact]
    public async Task Inside_an_open_transaction_the_helper_joins_it_and_the_outer_rollback_undoes_everything()
    {
        await using var host = await MigratedHostAsync();
        await using (var db = host.NewContext())
        {
            await using var outer = await db.Database.BeginTransactionAsync();

            await AmbientTransaction.RunAsync(db, async () =>
            {
                db.Directions.Add(new Direction { Nom = "Joined", Code = "JND" });
                await db.SaveChangesAsync();
            });

            // The helper did not commit nor close the outer transaction.
            Assert.Same(outer.GetDbTransaction(), db.Database.CurrentTransaction!.GetDbTransaction());
            await outer.RollbackAsync();
        }

        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Directions WHERE Code = 'JND'"));
    }

    [Fact]
    public async Task A_failure_inside_the_helper_rolls_back_its_own_transaction()
    {
        await using var host = await MigratedHostAsync();
        await using (var db = host.NewContext())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => AmbientTransaction.RunAsync(db, async () =>
            {
                db.Directions.Add(new Direction { Nom = "Failing", Code = "FLG" });
                await db.SaveChangesAsync();
                throw new InvalidOperationException("boom");
            }));
            Assert.Null(db.Database.CurrentTransaction);
        }

        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Directions WHERE Code = 'FLG'"));
    }

    // --- Public links -------------------------------------------------------------------------------------

    private static PublicLinkBuilder Links(string? baseUrl) =>
        new(Microsoft.Extensions.Options.Options.Create(new EmailOptions { PublicBaseUrl = baseUrl }));

    [Fact]
    public void Links_are_built_from_the_configured_public_url_with_encoded_parameters()
    {
        var link = Links("https://ged.banque.local/").Build("/Account/SetPassword",
            new Dictionary<string, string?> { ["userId"] = "u 1", ["token"] = "a+b/c=" });

        Assert.StartsWith("https://ged.banque.local/Account/SetPassword?", link);
        Assert.Contains("userId=u%201", link);
        Assert.Contains("token=a%2Bb%2Fc%3D", link);
    }

    [Fact]
    public void A_link_without_a_configured_public_url_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => Links(null).Build("/x"));
        Assert.Throws<InvalidOperationException>(() => Links("not a url").Build("/x"));
    }

    // --- Shared Data Protection key ring --------------------------------------------------------------------

    [Fact]
    public async Task Two_hosts_sharing_the_key_folder_read_each_others_protected_data()
    {
        var shared = Path.Combine(Path.GetTempPath(), "ged_banque_tests_keys_" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var siteHost = await IsolatedHost.CreateAsync(keysFolder: shared);
            await using var commandHost = await IsolatedHost.CreateAsync(keysFolder: shared);

            var protectedByTheSite = siteHost.Services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("ged.test").Protect("reset-token");

            var readByTheCommand = commandHost.Services.GetRequiredService<IDataProtectionProvider>()
                .CreateProtector("ged.test").Unprotect(protectedByTheSite);

            Assert.Equal("reset-token", readByTheCommand);
        }
        finally
        {
            try { Directory.Delete(shared, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task A_host_with_another_key_folder_cannot_read_them()
    {
        await using var one = await IsolatedHost.CreateAsync();
        await using var other = await IsolatedHost.CreateAsync();

        var protectedByOne = one.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("ged.test").Protect("reset-token");

        Assert.ThrowsAny<CryptographicException>(() =>
            other.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("ged.test").Unprotect(protectedByOne));
    }
}
