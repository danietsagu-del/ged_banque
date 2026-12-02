using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// Sign-in helpers for the account security tests: a client address chosen per request (header X-Test-Ip), the anti-forgery
/// token of a page, the password step, the second step, and the TOTP code an authenticator application would show.
/// </summary>
public static class AuthTestSupport
{
    public const string IpHeader = "X-Test-Ip";

    /// <summary>Sets the connection's remote address from the X-Test-Ip header, before the application's own middleware.</summary>
    public sealed class TestAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                if (context.Request.Headers.TryGetValue(IpHeader, out var ip) && IPAddress.TryParse(ip, out var address))
                    context.Connection.RemoteIpAddress = address;
                await continuation();
            });
            next(app);
        };
    }

    /// <summary>A test host whose requests take their client address from the X-Test-Ip header; <paramref name="more"/> adds test services.</summary>
    public static Task<IsolatedHost> HostAsync(Dictionary<string, string>? settings = null, Action<IServiceCollection>? more = null) =>
        IsolatedHost.CreateAsync(settings ?? [], services =>
        {
            services.AddTransient<IStartupFilter, TestAddressFilter>();
            more?.Invoke(services);
        });

    public static async Task<(string Email, string UserId, Guid EmployeId)> UserAsync(IsolatedHost host, string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var id = await GedFixture.CreateUserAsync(host.Services, email, role);
        using var scope = host.Services.CreateScope();
        var employe = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.UtilisateurId == id).Select(e => e.Id).SingleAsync();
        return (email, id, employe);
    }

    public static async Task<ApplicationUser> LoadAsync(IsolatedHost host, string userId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    public static async Task UpdateAsync(IsolatedHost host, string userId, Action<ApplicationUser> change)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        change(await db.Users.SingleAsync(u => u.Id == userId));
        await db.SaveChangesAsync();
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string ip, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add(IpHeader, ip);
        return await client.SendAsync(request);
    }

    public static async Task<string> TokenAsync(HttpClient client, string url, string ip = "10.0.0.1")
    {
        var html = await (await SendAsync(client, HttpMethod.Get, url, ip)).Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        if (!match.Success) throw new InvalidOperationException($"No anti-forgery token on {url}.");
        return match.Groups[1].Value;
    }

    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, Dictionary<string, string> fields, string tokenPage, string ip = "10.0.0.1")
    {
        fields["__RequestVerificationToken"] = await TokenAsync(client, tokenPage, ip);
        return await SendAsync(client, HttpMethod.Post, url, ip, new FormUrlEncodedContent(fields));
    }

    public static Task<HttpResponseMessage> PasswordLoginAsync(HttpClient client, string email, string ip = "10.0.0.1", string password = GedFixture.TestPassword) =>
        PostFormAsync(client, "/Account/Login", new() { ["Email"] = email, ["MotDePasse"] = password }, "/Account/Login", ip);

    /// <summary>RFC 6238 (SHA-1, 30 s, 6 digits) from the base32 key, as an authenticator application would.</summary>
    public static string Totp(string base32Key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32Key.Replace(" ", "").ToUpperInvariant().TrimEnd('=').Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0xF;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    public static async Task<string> SharedKeyAsync(IServiceProvider services, string userId)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GetAuthenticatorKeyAsync((await users.FindByIdAsync(userId))!))!;
    }

    /// <summary>The stored recovery codes (hashed), to tell whether they were renewed.</summary>
    public static async Task<string?> StoredRecoveryCodesAsync(IServiceProvider services, string userId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.UserTokens.AsNoTracking().Where(t => t.UserId == userId && t.Name == "RecoveryCodes").Select(t => t.Value).SingleOrDefaultAsync();
    }

    /// <summary>Enrols the signed-in account through the real page; returns the recovery codes shown once.</summary>
    public static async Task<List<string>> EnrollAsync(IServiceProvider services, HttpClient client, string userId, string ip = "10.0.0.1")
    {
        var token = await TokenAsync(client, "/Account/EnrollMfa", ip); // the page creates the key: read it only afterwards
        var code = Totp(await SharedKeyAsync(services, userId));
        var done = await SendAsync(client, HttpMethod.Post, "/Account/EnrollMfa", ip,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["Code"] = code, ["__RequestVerificationToken"] = token }));
        var html = WebUtility.HtmlDecode(await done.Content.ReadAsStringAsync());
        return Regex.Matches(html, "<code>([A-Z0-9]{5,}-?[A-Z0-9]*)</code>").Select(m => m.Groups[1].Value).ToList();
    }
}
