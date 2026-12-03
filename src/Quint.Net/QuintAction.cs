using System.Collections.ObjectModel;

namespace Quint.Net;

public sealed class QuintAction
{
    public QuintAction(string name, IEnumerable<KeyValuePair<string, ItfValue>>? picks = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Action is anonymous. Name the model action or record it explicitly.");
        Name = name;
        Picks = new ReadOnlyDictionary<string, ItfValue>(
            new Dictionary<string, ItfValue>(picks ?? [], StringComparer.Ordinal));
    }

    public string Name { get; }
    public IReadOnlyDictionary<string, ItfValue> Picks { get; }

    public ItfValue Required(string name) =>
        Optional(name) ?? throw new InvalidDataException($"Action '{Name}' is missing required pick '{name}'.");

    public ItfValue? Optional(string name) => Picks.GetValueOrDefault(name);

    public override string ToString() =>
        Picks.Count == 0 ? Name : $"{Name} ({string.Join(", ", Picks.Select(p => $"{p.Key}={p.Value}"))})";
}

public static class ActionDecoders
{
    internal const string ActionTaken = "mbt::actionTaken";
    internal const string NondetPicks = "mbt::nondetPicks";

    /// <summary>Extract the experimental metadata emitted by quint run --mbt.</summary>
    public static QuintAction BuiltIn(ItfValue state)
    {
        var fields = state.AsRecord();
        if (!fields.TryGetValue(ActionTaken, out var action) || !fields.TryGetValue(NondetPicks, out var picks))
            throw new InvalidDataException(
                "Missing Quint MBT action metadata. Use quint run --mbt or configure a decoder for actions recorded by the model.");
        return new(action.AsString(), Unwrap(picks.AsRecord()));
    }

    /// <summary>Decode a model-owned ITF sum type whose payload is a record or unit tuple.</summary>
    public static Func<ItfValue, QuintAction> TaggedRecord(params string[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
            throw new ArgumentException("Supply the path to the model's tagged action.", nameof(path));
        var fields = path.ToArray();
        return state =>
        {
            var action = state.AtPath(fields);
            var payload = action.Field("value");
            if (payload.Kind == ItfKind.Tuple && payload.AsTuple().Count == 0)
                return new(action.Field("tag").AsString());
            return new(action.Field("tag").AsString(), Unwrap(payload.AsRecord()));
        };
    }

    private static IEnumerable<KeyValuePair<string, ItfValue>> Unwrap(IReadOnlyDictionary<string, ItfValue> picks)
    {
        foreach (var (name, value) in picks)
        {
            if (value.Kind == ItfKind.Record && value.AsRecord().TryGetValue("tag", out var tag)
                && tag.Kind == ItfKind.String)
            {
                switch (tag.AsString())
                {
                    case "Some":
                        yield return new(name, value.Field("value"));
                        continue;
                    case "None":
                        continue;
                }
            }
            yield return new(name, value);
        }
    }
}
