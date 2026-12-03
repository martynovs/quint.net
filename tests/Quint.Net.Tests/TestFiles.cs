namespace Quint.Net.Tests;

internal static class TestFiles
{
    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    internal static string Example(string directory, string name) =>
        Path.Combine(AppContext.BaseDirectory, "Examples", directory, name);

    internal static string Scratch()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Quint.Net.slnx")))
            root = root.Parent ?? throw new InvalidOperationException("Solution directory not found.");
        return Directory.CreateDirectory(Path.Combine(root.FullName, "tmp", "tests", Guid.NewGuid().ToString("N"))).FullName;
    }
}
