using System.Reflection;
using Gannet.TestSupport;

namespace Gannet.Web.Tests;

public class ChatEntryConstructionTests
{
    // Not caught: Activator.CreateInstance and other reflection, which never name the constructor in IL.
    [Fact]
    public void Only_ChatLog_builds_a_chat_entry_in_the_web_assembly_and_what_it_references()
    {
        var assemblies = ChatEntryGuard.GannetAssemblies(typeof(Program).Assembly, Assembly.Load("Gannet.Research"), Assembly.Load("Gannet.Providers"));

        Assert.Contains(assemblies, a => a.GetName().Name == "Gannet.Web");
        Assert.True(ChatEntryGuard.MethodsScanned(assemblies) > 100, "The scan found almost no code.");
        Assert.Empty(ChatEntryGuard.Offenders(assemblies));
    }
}
