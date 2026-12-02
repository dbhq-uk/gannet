using Xunit;

namespace Gannet.TestSupport;

/// <summary>A fact that runs only when an environment variable names a file that exists. Otherwise it is reported as skipped, never as passed.</summary>
public sealed class FileFactAttribute : FactAttribute
{
    public FileFactAttribute(string environmentVariable)
    {
        var path = Environment.GetEnvironmentVariable(environmentVariable);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Skip = $"Set {environmentVariable} to a file on this machine to run this test.";
        }
    }
}
