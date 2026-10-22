using System.Reflection;
using System.Text.RegularExpressions;
using Gannet.Core.Events;
using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

/// <summary>
/// ChatEntry and ChatEntryLive have the same shape, so choosing the wrong one by hand would save page text.
/// Only <see cref="ChatLog"/> may build either. Two independent checks: the compiled IL of every gannet assembly
/// the tests can load (catches target-typed new and any formatting a text search would miss), and a text scan
/// of every source file under src/ (covers projects the tests do not reference, such as Web and Cli).
/// </summary>
public partial class ChatEntryConstructionTests
{
    private static readonly Type[] Guarded = [typeof(ChatEntry), typeof(ChatEntryLive)];

    private static bool IsAllowed(Type? type)
    {
        for (; type is not null; type = type.DeclaringType)
        {
            if (type == typeof(ChatLog) || Guarded.Contains(type))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<Assembly> Assemblies() =>
        new[] { typeof(ChatLog).Assembly, typeof(RunEvent).Assembly, typeof(Gannet.Providers.ProvidersServiceCollectionExtensions).Assembly }.Distinct();

    [Fact]
    public void Only_ChatLog_builds_a_chat_entry_in_the_compiled_code()
    {
        var offenders = new List<string>();
        var scanned = 0;
        foreach (var assembly in Assemblies())
        {
            foreach (var type in assembly.GetTypes())
            {
                if (IsAllowed(type))
                {
                    continue;
                }

                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                {
                    var il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il is null)
                    {
                        continue;
                    }

                    scanned++;
                    for (var i = 0; i + 4 < il.Length; i++)
                    {
                        // newobj (0x73), call (0x28) and callvirt (0x6F), each followed by a 4-byte metadata token.
                        if (il[i] is not (0x73 or 0x28 or 0x6F))
                        {
                            continue;
                        }

                        MethodBase? target;
                        try
                        {
                            target = type.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1), type.IsGenericType ? type.GetGenericArguments() : null, method.IsGenericMethod ? method.GetGenericArguments() : null);
                        }
                        catch (Exception e) when (e is ArgumentException or BadImageFormatException)
                        {
                            continue;
                        }

                        // A constructor, or the clone method a "with" expression calls, on either guarded type.
                        if (target is not null && Guarded.Contains(target.DeclaringType!) && (target.IsConstructor || target.Name == "<Clone>$"))
                        {
                            offenders.Add($"{type.FullName}.{method.Name} -> {target.DeclaringType!.Name}.{target.Name}");
                        }
                    }
                }
            }
        }

        Assert.True(scanned > 100, "The scan found almost no code; it is not looking at the right assemblies.");
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_scan_does_find_a_construction_when_there_is_one()
    {
        // Guards the guard: ChatLog itself builds both types, so a scan that sees none is broken.
        var found = false;
        foreach (var type in typeof(ChatLog).Assembly.GetTypes().Where(IsAllowed).Where(t => !Guarded.Contains(t)))
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                for (var i = 0; il is not null && i + 4 < il.Length && !found; i++)
                {
                    if (il[i] == 0x73 && IsGuardedConstructor(type.Module, BitConverter.ToInt32(il, i + 1)))
                    {
                        found = true;
                    }
                }
            }
        }

        Assert.True(found);
    }

    private static bool IsGuardedConstructor(Module module, int token)
    {
        try
        {
            return module.ResolveMethod(token) is { IsConstructor: true } ctor && Guarded.Contains(ctor.DeclaringType!);
        }
        catch (Exception e) when (e is ArgumentException or BadImageFormatException)
        {
            return false;
        }
    }

    [Fact]
    public void Only_ChatLog_builds_a_chat_entry_in_the_source()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var allowed = new[] { Path.Combine("Gannet.Research", "Workflow", "ChatLog.cs"), Path.Combine("Gannet.Core", "Events", "RunEvents.cs") };
        var offenders = new List<string>();
        var files = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        foreach (var file in files)
        {
            if (allowed.Any(a => file.EndsWith(a, StringComparison.Ordinal)))
            {
                continue;
            }

            if (Construction().IsMatch(File.ReadAllText(file)))
            {
                offenders.Add(Path.GetRelativePath(src, file));
            }
        }

        Assert.True(files.Count > 50, "The scan found almost no source files.");
        Assert.Empty(offenders);
    }

    [GeneratedRegex(@"new\s+ChatEntry(Live)?\s*\(")]
    private static partial Regex Construction();

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Gannet.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Gannet.slnx was not found above the test output folder.");
    }
}
