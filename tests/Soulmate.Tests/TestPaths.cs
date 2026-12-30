using System.Runtime.CompilerServices;
using Soulmate.Core;

namespace Soulmate.Tests;

internal static class TestPaths
{
    public static string Root { get; } = Path.GetFullPath(Path.Combine(Source(), "..", ".."));
    public static string Deno => Path.Combine(Root, "tools", "deno", "deno.exe");
    public static string BuiltIn => Path.Combine(Root, "tools", "vscodium", "extensions");
    public static string HostScript => Path.Combine(Root, "src", "Soulmate", "ExtensionHost", "host.mjs");

    private static string Source([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}

internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("soulmate-test-").FullName;

    public string Write(string name, string text)
    {
        string path = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(Path, true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A process that has just ended can still hold its working directory.
                Thread.Sleep(50);
            }
        }
    }
}
