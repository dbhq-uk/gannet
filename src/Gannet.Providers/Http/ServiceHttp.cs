using System.Text.Json;
using Gannet.Core.Configuration;
using Gannet.Core.Services;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;

namespace Gannet.Providers.Http;

/// <summary>The request and status handling that search providers and remote readers share.</summary>
internal static class ServiceHttp
{
    private const int MaxErrorBodyBytes = 64 * 1024;

    /// <summary>
    /// Sends with the headers read first, so the body cap applies before anything is buffered. Polly's rejections (timeout, open circuit, rate limiter, from the resilience handler) are
    /// mapped to a typed failure here, so nothing above Providers needs to know about Polly. The caller disposes the response.
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage request, string service, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (TimeoutRejectedException)
        {
            throw new ServiceFailedException(service, $"{service} timed out.");
        }
        catch (BrokenCircuitException)
        {
            throw new ServiceFailedException(service, $"{service} is failing repeatedly, so gannet is pausing calls to it.");
        }
        catch (RateLimiterRejectedException)
        {
            throw new ServiceFailedException(service, $"{service} is being called too fast, so gannet is slowing down.");
        }
    }

    /// <summary>
    /// Sends with the headers read first, so the body cap applies before anything is buffered, then maps the status. The quota check runs before the
    /// standard mapping: <paramref name="isQuota"/> sees the response and says whether it is a plan or credit limit. The caller disposes the response.
    /// </summary>
    public static async Task<HttpResponseMessage> SendCheckedAsync(
        HttpClient http,
        HttpRequestMessage request,
        string service,
        Func<HttpResponseMessage, CancellationToken, Task<bool>> isQuota,
        CancellationToken ct,
        AuthHint? hint = null)
    {
        var response = await SendAsync(http, request, service, ct);
        try
        {
            if (await isQuota(response, ct))
            {
                throw new QuotaExhaustedException(service, $"{service} says the plan or credit limit is reached ({(int)response.StatusCode}).");
            }

            await HttpErrors.EnsureSuccessAsync(response, service, website: false, ct, hint);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Says what the request did about authentication, from the request itself: a request that carries a credential header is authenticated. Without one, a
    /// configured key means Keyless dropped it. Returns null when the service takes no key, so the standard text stays.
    /// </summary>
    public static AuthHint? HintFor(HttpRequestMessage request, ServiceOptions options, string credentialSetting, string freeModeSetting)
    {
        var sent = request.Headers.Authorization is not null
            || request.Headers.Contains("x-api-key")
            || request.Headers.Contains("X-Subscription-Token");
        if (sent)
        {
            return new AuthHint(AuthState.Authenticated, credentialSetting, freeModeSetting);
        }

        return new AuthHint(
            options.Keyless && !string.IsNullOrWhiteSpace(options.ApiKey) ? AuthState.KeylessDroppedKey : AuthState.Unauthenticated,
            credentialSetting,
            freeModeSetting);
    }

    /// <summary>
    /// Reads a small JSON error body and returns what the predicate says about it. Anything wrong with the body (missing, too large, not JSON, bad UTF-8
    /// in a field the predicate reads) gives false, so the standard status mapping applies and nothing escapes.
    /// </summary>
    public static async Task<bool> ReadErrorBodyAsync(HttpResponseMessage response, string service, Func<JsonElement, bool> check, CancellationToken ct)
    {
        try
        {
            using var body = await JsonRead.ParseAsync(response, service, MaxErrorBodyBytes, ct);
            return check(body.RootElement);
        }
        catch (Exception e) when (e is ServiceFailedException or InvalidOperationException or JsonException or HttpRequestException or IOException)
        {
            return false;
        }
    }
}
