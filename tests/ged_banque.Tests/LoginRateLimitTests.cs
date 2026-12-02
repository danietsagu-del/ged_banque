using System.Net;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.pre, PR 1: the sign-in limiter answers 429 with a French page once the limit is reached.</summary>
public sealed class LoginRateLimitTests
{
    [Fact]
    public async Task The_login_post_is_limited_per_client_address_and_answers_429()
    {
        var database = await TestDatabase.CreateAsync();
        var storage = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storage);
        try
        {
            using var factory = new GedWebApplicationFactory(
                TestDatabase.ConnectionString(database), storage,
                new Dictionary<string, string> { ["RateLimiting:LoginPermitLimit"] = "3" });
            var client = factory.CreateAppClient();

            var statuses = new List<HttpStatusCode>();
            HttpResponseMessage? last = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                last = await AccessByDefaultTests.PostLoginAsync(client, "inconnu@africagoldenbank.com", "Mauvais-Mdp_1");
                statuses.Add(last.StatusCode);
            }

            // The first three attempts reach the controller (wrong credentials: the login page is shown again).
            Assert.All(statuses.Take(3), s => Assert.Equal(HttpStatusCode.OK, s));
            Assert.All(statuses.Skip(3), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
            Assert.Contains("Trop de tentatives", await last!.Content.ReadAsStringAsync());

            // Reading the login page is not limited.
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Login")).StatusCode);
        }
        finally
        {
            await TestDatabase.DropAsync(database);
            try { Directory.Delete(storage, recursive: true); } catch (IOException) { }
        }
    }
}
