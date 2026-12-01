using System.CommandLine;

namespace Gannet.Cli.Commands;

internal static class ServerOption
{
    /// <summary>A new --server option. System.CommandLine options cannot be shared between commands, so each command gets its own.</summary>
    public static Option<Uri?> Create() => new("--server")
    {
        Description = "Use a running gannet at this address (the key comes from GANNET_API_KEY)",
        CustomParser = result =>
        {
            var text = result.Tokens.Count == 1 ? result.Tokens[0].Value : null;
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                return uri;
            }

            result.AddError("--server needs an address like https://gannet.example.com");
            return null;
        },
    };
}
