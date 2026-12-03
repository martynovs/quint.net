using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Quint.Net;

public sealed class QuintTrace
{
    internal QuintTrace(string path, IReadOnlyList<ItfValue> states, string? seed, string? quintVersion) =>
        (Path, States, Seed, QuintVersion) = (path, states, seed, quintVersion);

    public string Path { get; }
    public IReadOnlyList<ItfValue> States { get; }
    public string? Seed { get; }
    public string? QuintVersion { get; }
}

/// <summary>Read saved ITF files without launching Quint.</summary>
public static class TraceFiles
{
    public static IAsyncEnumerable<QuintTrace> Read(string path) => Read(new[] { path });

    public static async IAsyncEnumerable<QuintTrace> Read(
        IEnumerable<string> paths,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
            yield return await ReadOneAsync(path, null, null, ct).ConfigureAwait(false);
    }

    internal static async Task<QuintTrace> ReadOneAsync(
        string path, string? seed, string? quintVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        try
        {
            await using var stream = File.OpenRead(fullPath);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = json.RootElement;
            ItfValue.RequireKind(root, JsonValueKind.Object, "$");
            if (!root.TryGetProperty("states", out var states))
                throw new InvalidDataException("Missing ITF states array.");
            ItfValue.RequireKind(states, JsonValueKind.Array, "$.states");
            if (states.GetArrayLength() == 0)
                throw new InvalidDataException("The ITF trace has no states.");

            var values = new List<ItfValue>(states.GetArrayLength());
            foreach (var state in states.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                values.Add(ItfValue.DecodeRecord(state, $"$.states[{values.Count}]", state: true));
            }
            return new(fullPath, values.AsReadOnly(), seed, quintVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"Unable to read ITF trace '{fullPath}': {ex.Message}", ex);
        }
    }
}
