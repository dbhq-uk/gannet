using System.Text.Encodings.Web;
using Gannet.Core.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Gannet.Web.Auth;

/// <summary>Authorization: Bearer gnt_... checked against the hashes in configuration.</summary>
internal sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AuthOptions auth)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var key = header["Bearer ".Length..].Trim();
        var entry = auth.ApiKeys.FirstOrDefault(e => ApiKeys.Matches(key, e.Sha256));
        return Task.FromResult(entry is null
            ? AuthenticateResult.Fail("The API key was not accepted.")
            : AuthenticateResult.Success(new AuthenticationTicket(Principals.For(entry.Name, auth.IsAdmin(entry.Name), Scheme.Name), Scheme.Name)));
    }
}
