using System.Net;
using Gannet.Core.Services;
using Gannet.Providers.Http;

namespace Gannet.Providers.Tests.Http;

public class NoCredentialRefusalTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_service_that_takes_no_credentials_gets_a_refusal_with_no_key_advice(HttpStatusCode status)
    {
        using var response = new HttpResponseMessage(status);
        var hint = new AuthHint(AuthState.NoCredentials, string.Empty, null);

        var error = await Assert.ThrowsAsync<AuthRequiredException>(() => HttpErrors.EnsureSuccessAsync(response, "SearXNG", website: false, CancellationToken.None, hint));

        Assert.Contains($"refused the request ({(int)status})", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Check its API key", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Keyless", error.Message, StringComparison.Ordinal);
    }
}
