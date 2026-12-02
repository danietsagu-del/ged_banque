using System.Net;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.5: liveness is anonymous and dependency-free; readiness checks the database, the schema and the share.</summary>
public sealed class HealthEndpointTests
{
    [Fact]
    public async Task Liveness_and_readiness_are_anonymous_and_healthy_on_a_working_host()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/sante/vivant")).StatusCode);
        var ready = await client.GetAsync("/sante/pret");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("pret", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_answers_503_with_the_name_of_the_failing_check_when_the_share_is_unwritable()
    {
        // A file where the storage root should be: nothing can be written under it.
        var blocker = Path.Combine(Path.GetTempPath(), "ged_blocker_" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(blocker, "not a folder");
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["StockageFichiers:CheminRacine"] = blocker });
        var client = host.Factory.CreateAppClient();

        var response = await client.GetAsync("/sante/pret");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("partage", body);
        Assert.DoesNotContain(blocker, body); // never a path or an exception text
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/sante/vivant")).StatusCode); // liveness has no dependency
        File.Delete(blocker);
    }
}
