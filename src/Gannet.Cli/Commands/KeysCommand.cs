using System.CommandLine;
using Gannet.Core.Security;

namespace Gannet.Cli.Commands;

internal static class KeysCommand
{
    // The deploy step reads this output by line: the key on line 2, the JSON entry on line 5. Do not add or move lines.
    public static Command Create(CliApp app)
    {
        var name = new Argument<string>("name") { Description = "A name for whoever will use the key, like laptop or claude-code" };
        var create = new Command("new", "Make an API key for the ApiKey sign-in mode") { name };
        create.SetAction(async (parse, _) =>
        {
            // The same rules as AuthOptions.Validate, so a key made here is never refused when the server starts.
            var owner = (parse.GetValue(name) ?? string.Empty).Trim();
            if (owner.Length == 0)
            {
                await app.Err.WriteLineAsync("gannet: give the key a name, like laptop or claude-code.");
                return ExitCodes.BadInput;
            }

            if (string.Equals(owner, "local", StringComparison.OrdinalIgnoreCase))
            {
                await app.Err.WriteLineAsync("gannet: a key cannot be named 'local': that is the owner of runs started from the command line. Pick another name.");
                return ExitCodes.BadInput;
            }

            var key = ApiKeys.Generate();
            await app.Out.WriteLineAsync("Your new key (shown once; keep it in a password manager):");
            await app.Out.WriteLineAsync(key);
            await app.Out.WriteLineAsync();
            await app.Out.WriteLineAsync("Add this entry to Gannet:Auth:ApiKeys in configuration:");
            await app.Out.WriteLineAsync($"{{ \"Name\": \"{System.Text.Json.JsonEncodedText.Encode(owner)}\", \"Sha256\": \"{ApiKeys.Hash(key)}\" }}");
            return ExitCodes.Ok;
        });
        return new Command("keys", "API keys") { create };
    }
}
