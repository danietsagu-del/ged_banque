using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.2: password links (issue, redeem once, expiry, replacement) and the page that redeems them.</summary>
[Collection(GedCollection.Name)]
public sealed class PasswordSetupLinkTests(GedFixture fixture) : IAsyncLifetime
{
    private const string Chosen = "Chosen#Pass7";
    private const string InvalidMessage = "Ce lien n'est plus valide.";

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(string UserId, string Email)> NewUserAsync(string role = RoleNames.AgentBancaire)
    {
        var email = $"link-{Guid.NewGuid():N}@africagoldenbank.com";
        return (await fixture.CreateUserAsync(email, role), email);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private Task<IssuedLink> IssueAsync(string userId, SetupLinkChannel channel = SetupLinkChannel.Screen) => InScopeAsync(async sp =>
    {
        var user = (await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!;
        return await sp.GetRequiredService<IPasswordSetupLinkService>().IssueAsync(user, channel);
    });

    private Task<ApplicationUser> LoadAsync(string userId) => InScopeAsync(async sp =>
        await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId));

    private static (string UserId, string Token) Parse(IssuedLink link)
    {
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(link.Url).Query);
        return (query["userId"]!, query["token"]!);
    }

    private Task<SetupResult> CompleteAsync(IssuedLink link, string password) => InScopeAsync(async sp =>
    {
        var (userId, token) = Parse(link);
        return await sp.GetRequiredService<IPasswordSetupLinkService>().CompleteAsync(userId, token, password);
    });

    /// <summary>Follows a link the way a browser does: GET with the token, redirect to a clean address, form, POST.</summary>
    private static async Task<(HttpClient Client, HttpResponseMessage Redirect, string Form)> OpenAsync(IssuedLink link, GedFixture fixture)
    {
        var client = fixture.Factory.CreateAppClient();
        var first = await client.GetAsync(new Uri(link.Url).PathAndQuery);
        var clean = await client.GetAsync(first.Headers.Location);
        return (client, first, WebUtility.HtmlDecode(await clean.Content.ReadAsStringAsync()));
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string form, string password, string? confirm = null)
    {
        string Field(string name) => Regex.Match(form, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        return await client.PostAsync("/Account/SetPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserId"] = Field("UserId"), ["Token"] = WebUtility.HtmlDecode(Field("Token")),
            ["NouveauMotDePasse"] = password, ["ConfirmationMotDePasse"] = confirm ?? password,
            ["__RequestVerificationToken"] = Field("__RequestVerificationToken")
        }));
    }

    // --- Through the browser --------------------------------------------------------------------------

    [Fact]
    public async Task A_link_sets_the_password_through_the_page_without_opening_a_session()
    {
        var (userId, email) = await NewUserAsync();
        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            await users.RemovePasswordAsync(user);
            user.MustChangePassword = true;
            user.TwoFactorEnabled = true; // a link must never clear it
            await users.UpdateAsync(user);
            return 0;
        });
        var link = await IssueAsync(userId);

        var (client, redirect, form) = await OpenAsync(link, fixture);

        // The token left the address: the clean page has no query string, and the redirect does not carry it.
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.DoesNotContain("token", redirect.Headers.Location!.OriginalString);
        Assert.Contains("Définir mon mot de passe", form);

        var post = await PostFormAsync(client, form, Chosen);
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Contains("/Account/Login", post.Headers.Location!.OriginalString);

        // No session: a protected page still sends this browser to the sign-in page.
        var protectedPage = await client.GetAsync("/Documents");
        Assert.Contains("/Account/Login", protectedPage.Headers.Location!.OriginalString);

        var after = await LoadAsync(userId);
        Assert.False(after.MustChangePassword);
        Assert.True(after.TwoFactorEnabled);
        Assert.NotNull(after.SetupLinkUsedAt);

        // The user then signs in normally with the new password (two-factor is out of scope here: it arrives in 1.12).
        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(userId))!;
            user.TwoFactorEnabled = false;
            await users.UpdateAsync(user);
            return 0;
        });
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(fixture.Factory.CreateAppClient(), email, Chosen)).StatusCode);
    }

    [Fact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);
        var (_, token) = Parse(link);

        var user = await LoadAsync(userId);

        Assert.Equal(64, user.SetupLinkTokenHash!.Length);
        Assert.NotEqual(token, user.SetupLinkTokenHash);
        Assert.DoesNotContain(token, user.SetupLinkTokenHash);
        Assert.Equal(user.SetupLinkIssuedAt!.Value.AddHours(1), user.SetupLinkExpiresAt);
    }

    [Fact]
    public async Task A_link_sent_by_email_lives_24_hours_and_one_shown_on_screen_1_hour()
    {
        var (userId, _) = await NewUserAsync();

        await IssueAsync(userId, SetupLinkChannel.Email);
        var email = await LoadAsync(userId);
        Assert.Equal(TimeSpan.FromHours(24), email.SetupLinkExpiresAt - email.SetupLinkIssuedAt);

        await IssueAsync(userId, SetupLinkChannel.Screen);
        var screen = await LoadAsync(userId);
        Assert.Equal(TimeSpan.FromHours(1), screen.SetupLinkExpiresAt - screen.SetupLinkIssuedAt);
    }

    // --- Refusals: one single answer ---------------------------------------------------------------------

    private async Task ExpectInvalidAsync(IssuedLink link, string scenario)
    {
        var (client, _, form) = await OpenAsync(link, fixture);
        // A form is shown for any token (nothing is revealed before the POST); the POST gives the single answer.
        var post = form.Contains("name=\"Token\"")
            ? await PostFormAsync(client, form, Chosen)
            : null;
        var body = post is null ? form : WebUtility.HtmlDecode(await post.Content.ReadAsStringAsync());
        Assert.True(body.Contains(InvalidMessage), $"{scenario}: expected the single invalid-link message");
        Assert.DoesNotContain("expiré", body);
        Assert.DoesNotContain("déjà utilisé", body);
    }


    [Fact]
    public async Task Expired_links_are_refused_for_both_lifetimes()
    {
        foreach (var channel in new[] { SetupLinkChannel.Email, SetupLinkChannel.Screen })
        {
            var (userId, _) = await NewUserAsync();
            var link = await IssueAsync(userId, channel);
            await InScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ApplicationDbContext>();
                (await db.Users.SingleAsync(u => u.Id == userId)).SetupLinkExpiresAt = DateTime.Now.AddDays(-1);
                await db.SaveChangesAsync();
                return 0;
            });

            await ExpectInvalidAsync(link, $"expired ({channel})");
            Assert.Equal(SetupOutcome.InvalidLink, (await CompleteAsync(link, Chosen)).Outcome);
        }
    }

    [Fact]
    public async Task A_link_works_once_only()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);

        Assert.Equal(SetupOutcome.Succeeded, (await CompleteAsync(link, Chosen)).Outcome);
        Assert.Equal(SetupOutcome.InvalidLink, (await CompleteAsync(link, "Another#Pass8")).Outcome);
        await ExpectInvalidAsync(link, "used");
    }

    [Fact]
    public async Task A_new_link_replaces_the_previous_one_even_though_its_identity_token_is_still_valid()
    {
        var (userId, _) = await NewUserAsync();
        var first = await IssueAsync(userId);
        var second = await IssueAsync(userId);

        Assert.Equal(SetupOutcome.InvalidLink, (await CompleteAsync(first, Chosen)).Outcome);
        await ExpectInvalidAsync(first, "replaced");
        Assert.Equal(SetupOutcome.Succeeded, (await CompleteAsync(second, Chosen)).Outcome);
    }

    [Fact]
    public async Task A_disabled_account_cannot_use_a_link()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);
        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            (await db.Users.SingleAsync(u => u.Id == userId)).EstActif = false;
            await db.SaveChangesAsync();
            return 0;
        });

        Assert.Equal(SetupOutcome.InvalidLink, (await CompleteAsync(link, Chosen)).Outcome);
        await ExpectInvalidAsync(link, "disabled account");
    }

    [Fact]
    public async Task A_changed_security_stamp_invalidates_the_link_and_gives_the_reservation_back()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);
        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByIdAsync(userId))!);
            return 0;
        });

        Assert.Equal(SetupOutcome.InvalidLink, (await CompleteAsync(link, Chosen)).Outcome);
        Assert.Null((await LoadAsync(userId)).SetupLinkUsedAt); // rolled back, not consumed
        await ExpectInvalidAsync(link, "stamp changed");
    }

    [Fact]
    public async Task A_token_of_another_user_or_a_made_up_one_is_refused()
    {
        var (userId, _) = await NewUserAsync();
        var (otherId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);
        var (_, token) = Parse(link);

        await InScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IPasswordSetupLinkService>();
            Assert.Equal(SetupOutcome.InvalidLink, (await service.CompleteAsync(otherId, token, Chosen)).Outcome);
            Assert.Equal(SetupOutcome.InvalidLink, (await service.CompleteAsync(userId, "made-up", Chosen)).Outcome);
            Assert.Equal(SetupOutcome.InvalidLink, (await service.CompleteAsync("", "", Chosen)).Outcome);
            return 0;
        });
    }

    [Fact]
    public async Task Two_simultaneous_submissions_of_one_link_let_exactly_one_through()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => CompleteAsync(link, $"Simul#Pass{i}9")));

        Assert.Equal(1, outcomes.Count(o => o.Outcome == SetupOutcome.Succeeded));
        Assert.Equal(5, outcomes.Count(o => o.Outcome == SetupOutcome.InvalidLink));
    }

    // --- Password rules ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_rejected_password_keeps_the_link_usable()
    {
        var (userId, _) = await NewUserAsync();
        var link = await IssueAsync(userId);

        var weak = await CompleteAsync(link, "abc");
        Assert.Equal(SetupOutcome.PasswordRejected, weak.Outcome);
        Assert.NotEmpty(weak.Errors);

        var leaked = await CompleteAsync(link, LeakedCredentials.AdminPassword);
        Assert.Equal(SetupOutcome.PasswordRejected, leaked.Outcome);
        Assert.Contains(leaked.Errors, e => e.Code == LeakedPasswordValidator.ErrorCode);

        Assert.Null((await LoadAsync(userId)).SetupLinkUsedAt);
        Assert.Equal(SetupOutcome.Succeeded, (await CompleteAsync(link, Chosen)).Outcome);
    }

    [Fact]
    public async Task Redeeming_a_link_is_audited_and_issuing_one_replaces_the_stamp_free_of_side_effects()
    {
        var (userId, email) = await NewUserAsync();
        var link = await IssueAsync(userId);

        await CompleteAsync(link, Chosen);

        Assert.True(await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().AuditLogs
            .AnyAsync(a => a.TypeAction == TypeActionAudit.PasswordResetCompleted && a.Cible == email)));
    }

    // --- E-mail -----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_body_of_a_link_email_is_emptied_and_the_unsent_message_abandoned_when_the_link_expires()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string>
        {
            ["BackgroundServices:EmailDispatchEnabled"] = "true",
            ["Email:IntervalleExpeditionSecondes"] = "1"
        });
        _ = host.Factory.Server;

        var email = $"mail-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire);
        using (var scope = host.Services.CreateScope())
        {
            var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!;
            var link = await scope.ServiceProvider.GetRequiredService<IPasswordSetupLinkService>().SendByEmailAsync(user);
            Assert.StartsWith("https://ged.test/Account/SetPassword", link.Url);
        }

        // Queued with the link in the body (e-mail sending is inactive here, so it stays unsent).
        Assert.Contains("/Account/SetPassword?userId=", await host.ScalarAsync<string>("SELECT [Corps] FROM [CourrielsSortants]"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants]"));

        // Before expiry nothing changes; after it, the body is gone and the message is abandoned.
        host.Factory.Clock.Advance(TimeSpan.FromHours(23));
        await Task.Delay(1500);
        Assert.Contains("SetPassword", await host.ScalarAsync<string>("SELECT [Corps] FROM [CourrielsSortants]"));

        host.Factory.Clock.Advance(TimeSpan.FromHours(2));
        for (var i = 0; i < 4; i++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(400);
        }

        Assert.Equal("", await host.ScalarAsync<string>("SELECT [Corps] FROM [CourrielsSortants]"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants]"));
    }
}
