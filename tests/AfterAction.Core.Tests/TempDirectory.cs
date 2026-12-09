namespace AfterAction.Core.Tests;

/// <summary>
/// Creates a unique temp directory per test and removes it on dispose, so
/// tests never touch the repo or ambient state (hermetic-tests rule).
/// </summary>
public sealed class TempDirectory : IDisposable
{
    public string RootPath { get; }

    public TempDirectory()
    {
        RootPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "afteraction-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootPath);
    }

    public string Combine(params string[] parts) =>
        System.IO.Path.Combine(new[] { RootPath }.Concat(parts).ToArray());

    public void Dispose()
    {
        try
        {
            Directory.Delete(RootPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; the OS temp dir reclaims it.
        }
    }
}