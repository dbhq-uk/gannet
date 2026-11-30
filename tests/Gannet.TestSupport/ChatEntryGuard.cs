using System.Reflection;

namespace Gannet.TestSupport;

/// <summary>
/// Finds code that builds a ChatEntry or ChatEntryLive anywhere except the ChatLog class (and the event types
/// themselves). The two events have the same shape, so picking the wrong one by hand would save page text, which
/// AGENTS.md rule 2 forbids. It reads the compiled IL of an assembly and every Gannet assembly it references, so it
/// catches namespace-qualified and target-typed <c>new</c> that a text search would miss.
/// It does not catch <c>Activator.CreateInstance</c> or other reflection, because those never name the
/// constructor in IL; nothing in gannet builds events that way, and a reviewer should refuse any change that does.
/// </summary>
public static class ChatEntryGuard
{
    private const string ChatLogName = "Gannet.Research.Workflow.ChatLog";
    private static readonly string[] GuardedNames = ["Gannet.Core.Events.ChatEntry", "Gannet.Core.Events.ChatEntryLive"];

    /// <summary>
    /// The root assemblies and every non-test Gannet assembly they reference. The compiler drops a reference a project
    /// never uses (the Cli stub is one), so a project's own assembly alone can hide the code that matters: name the
    /// other projects' assemblies as roots too.
    /// </summary>
    public static IReadOnlyList<Assembly> GannetAssemblies(params Assembly[] roots)
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            found[root.GetName().Name!] = root;
        }

        var queue = new Queue<Assembly>(roots);
        while (queue.Count > 0)
        {
            foreach (var reference in queue.Dequeue().GetReferencedAssemblies())
            {
                var name = reference.Name;
                if (name is null || !name.StartsWith("Gannet.", StringComparison.Ordinal) || name.EndsWith(".Tests", StringComparison.Ordinal) || name == "Gannet.TestSupport" || found.ContainsKey(name))
                {
                    continue;
                }

                var assembly = Assembly.Load(reference);
                found[name] = assembly;
                queue.Enqueue(assembly);
            }
        }

        return [.. found.Values];
    }

    /// <summary>Descriptions of every method that builds (or clones with a <c>with</c> expression) a guarded event outside the allowed types.</summary>
    public static IReadOnlyList<string> Offenders(IEnumerable<Assembly> assemblies) => Scan(assemblies).Offenders;

    /// <summary>How many method bodies were read, so a test can prove the scan was not looking at nothing.</summary>
    public static int MethodsScanned(IEnumerable<Assembly> assemblies) => Scan(assemblies).Scanned;

    /// <summary>True when the allowed types (ChatLog) build a guarded event: proves the scan can see a construction.</summary>
    public static bool ChatLogBuildsEntries(IEnumerable<Assembly> assemblies) => Scan(assemblies).AllowedConstructions > 0;

    private static bool IsGuarded(Type? type) => type?.FullName is { } name && GuardedNames.Contains(name);

    private static bool IsAllowed(Type? type)
    {
        for (; type is not null; type = type.DeclaringType)
        {
            if (type.FullName == ChatLogName || IsGuarded(type))
            {
                return true;
            }
        }

        return false;
    }

    private static (List<string> Offenders, int Scanned, int AllowedConstructions) Scan(IEnumerable<Assembly> assemblies)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var offenders = new List<string>();
        var scanned = 0;
        var allowedConstructions = 0;
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                var allowed = IsAllowed(type);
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
                            target = type.Module.ResolveMethod(
                                BitConverter.ToInt32(il, i + 1),
                                type.IsGenericType ? type.GetGenericArguments() : null,
                                method.IsGenericMethod ? method.GetGenericArguments() : null);
                        }
                        catch (Exception e) when (e is ArgumentException or BadImageFormatException)
                        {
                            continue;
                        }

                        // A constructor, or the clone method a "with" expression calls, on a guarded type.
                        if (target is null || !IsGuarded(target.DeclaringType) || !(target.IsConstructor || target.Name == "<Clone>$"))
                        {
                            continue;
                        }

                        if (allowed)
                        {
                            if (type.FullName?.StartsWith(ChatLogName, StringComparison.Ordinal) == true && target.IsConstructor)
                            {
                                allowedConstructions++;
                            }
                        }
                        else
                        {
                            offenders.Add($"{type.FullName}.{method.Name} -> {target.DeclaringType!.Name}.{target.Name}");
                        }
                    }
                }
            }
        }

        return (offenders, scanned, allowedConstructions);
    }
}
