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
            var key = ApiKeys.Generate();
            await app.Out.WriteLineAsync("Your new key (shown once; keep it in a password manager):");
            await app.Out.WriteLineAsync(key);
            await app.Out.WriteLineAsync();
            await app.Out.WriteLineAsync("Add this entry to Gannet:Auth:ApiKeys in configuration:");
            await app.Out.WriteLineAsync($"{{ \"Name\": \"{System.Text.Json.JsonEncodedText.Encode(parse.GetValue(name) ?? string.Empty)}\", \"Sha256\": \"{ApiKeys.Hash(key)}\" }}");
            return ExitCodes.Ok;
        });
        return new Command("keys", "API keys") { create };
    }
}
