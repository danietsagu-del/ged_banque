using ged_banque.Options;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>Builds every absolute link sent to a user (e-mails, notifications).</summary>
public interface IPublicLinkBuilder
{
    string Build(string path, IReadOnlyDictionary<string, string?>? query = null);
}

/// <summary>
/// Links are built from <c>Email:PublicBaseUrl</c> only, never from the Host header of the request (which a
/// caller controls): a forged Host header must not be able to turn a reset link into a link to another site.
/// </summary>
public sealed class PublicLinkBuilder(IOptions<EmailOptions> options) : IPublicLinkBuilder
{
    public string Build(string path, IReadOnlyDictionary<string, string?>? query = null)
    {
        if (!Uri.TryCreate(options.Value.PublicBaseUrl, UriKind.Absolute, out var baseUri))
            throw new InvalidOperationException("Email:PublicBaseUrl must be set to an absolute URL to build links.");

        var url = new Uri(baseUri, path.TrimStart('/')).ToString();
        return query is null || query.Count == 0 ? url : QueryHelpers.AddQueryString(url, query);
    }
}
