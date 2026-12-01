namespace Gannet.Web.Auth;

public enum AuthMode
{
    None,
    ApiKey,
    Oidc,
}

/// <summary>Gannet:Auth. One mode covers the UI, the API, MCP and the CLI's --server.</summary>
public sealed class AuthOptions
{
    public AuthMode Mode { get; set; } = AuthMode.None;

    /// <summary>Lets None mode answer beyond loopback. Only for a container whose port is published on 127.0.0.1.</summary>
    public bool AllowUnauthenticatedNetwork { get; set; }

    public List<ApiKeyEntry> ApiKeys { get; set; } = [];

    /// <summary>Owners (emails or key names) who can see every user's runs.</summary>
    public List<string> Admins { get; set; } = [];

    public OidcSettings Oidc { get; set; } = new();

    public void Validate()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in ApiKeys)
        {
            var name = key.Name.Trim();
            if (name.Length == 0)
            {
                throw new InvalidOperationException("Every key under Gannet:Auth:ApiKeys needs a Name.");
            }

            if (string.Equals(name, "local", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("A key cannot be named 'local': that is the owner of runs started from the command line. Pick another name.");
            }

            if (!seen.Add(name))
            {
                throw new InvalidOperationException($"Two keys under Gannet:Auth:ApiKeys are named '{name}'. Names must be different, whatever their case.");
            }

            if (!IsSha256(key.Sha256))
            {
                throw new InvalidOperationException($"The key '{name}' needs a Sha256 of 64 hexadecimal characters. Make one with: gannet keys new <name>");
            }
        }

        switch (Mode)
        {
            case AuthMode.ApiKey when ApiKeys.Count == 0:
                throw new InvalidOperationException("ApiKey sign-in needs at least one key under Gannet:Auth:ApiKeys. Make one with: gannet keys new <name>");
            case AuthMode.Oidc when string.IsNullOrWhiteSpace(Oidc.Authority) || string.IsNullOrWhiteSpace(Oidc.ClientId):
                throw new InvalidOperationException("Oidc sign-in needs Gannet:Auth:Oidc:Authority and Gannet:Auth:Oidc:ClientId.");
        }
    }

    private static bool IsSha256(string value) => value.Trim().Length == 64 && value.Trim().All(char.IsAsciiHexDigit);

    public bool IsAdmin(string owner) => Mode == AuthMode.None || Admins.Contains(owner, StringComparer.OrdinalIgnoreCase);
}

public sealed class ApiKeyEntry
{
    public string Name { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class OidcSettings
{
    public string? Authority { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
}
