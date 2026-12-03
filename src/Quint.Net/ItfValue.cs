using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace Quint.Net;

public enum ItfKind { Boolean, String, Integer, Record, List, Tuple, Set, Map }

/// <summary>A read-only ITF value, independent of the underlying JSON document.</summary>
public sealed class ItfValue
{
    private readonly object _value;

    private ItfValue(ItfKind kind, object value, string path) =>
        (Kind, _value, Path) = (kind, value, path);

    public ItfKind Kind { get; }
    public string Path { get; }

    public bool AsBoolean() => Read<bool>(ItfKind.Boolean);
    public string AsString() => Read<string>(ItfKind.String);
    public BigInteger AsInteger() => Read<BigInteger>(ItfKind.Integer);
    public IReadOnlyDictionary<string, ItfValue> AsRecord() =>
        Read<IReadOnlyDictionary<string, ItfValue>>(ItfKind.Record);
    public IReadOnlyList<ItfValue> AsList() => Read<IReadOnlyList<ItfValue>>(ItfKind.List);
    public IReadOnlyList<ItfValue> AsTuple() => Read<IReadOnlyList<ItfValue>>(ItfKind.Tuple);
    public IReadOnlyList<ItfValue> AsSet() => Read<IReadOnlyList<ItfValue>>(ItfKind.Set);
    public IReadOnlyList<KeyValuePair<ItfValue, ItfValue>> AsMap() =>
        Read<IReadOnlyList<KeyValuePair<ItfValue, ItfValue>>>(ItfKind.Map);

    public ItfValue Field(string name) =>
        AsRecord().TryGetValue(name, out var value)
            ? value
            : throw Invalid(FieldPath(Path, name), "Required record field is missing.");

    public ItfValue AtPath(params string[] fields) =>
        fields.Aggregate(this, (value, field) => value.Field(field));

    private T Read<T>(ItfKind kind) => Kind == kind
        ? (T)_value
        : throw Invalid(Path, $"Expected {kind}, found {Kind}.");

    internal ItfValue Without(params string[] fields)
    {
        var original = AsRecord();
        if (!fields.Any(original.ContainsKey))
            return this;
        var record = new Dictionary<string, ItfValue>(original, StringComparer.Ordinal);
        foreach (var field in fields)
            record.Remove(field);
        return Record(record, Path);
    }

    private static ItfValue Record(Dictionary<string, ItfValue> fields, string path) =>
        new(ItfKind.Record, new ReadOnlyDictionary<string, ItfValue>(fields), path);

    internal static ItfValue DecodeRecord(JsonElement element, string path, bool state = false)
    {
        RequireKind(element, JsonValueKind.Object, path);
        var fields = new Dictionary<string, ItfValue>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (state && property.NameEquals("#meta"))
                continue;
            var fieldPath = FieldPath(path, property.Name);
            if (property.Name.StartsWith('#'))
                throw Invalid(fieldPath, "Unexpected ITF marker in a record.");
            if (!fields.TryAdd(property.Name, Decode(property.Value, fieldPath)))
                throw Invalid(fieldPath, "Duplicate record field.");
        }
        return Record(fields, path);
    }

    private static ItfValue Decode(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.True:
            case JsonValueKind.False:
                return new(ItfKind.Boolean, element.GetBoolean(), path);
            case JsonValueKind.String:
                return new(ItfKind.String, element.GetString()!, path);
            case JsonValueKind.Number:
                return new(ItfKind.Integer, Integer(element.GetRawText(), path), path);
            case JsonValueKind.Array:
                return Sequence(element, ItfKind.List, path);
            case JsonValueKind.Object:
                var properties = element.EnumerateObject();
                if (properties.MoveNext() && properties.Current.Name.StartsWith('#'))
                {
                    var marker = properties.Current;
                    if (properties.MoveNext())
                        throw Invalid(path, $"An ITF {marker.Name} value must have exactly one property.");
                    var payloadPath = FieldPath(path, marker.Name);
                    var payload = marker.Value;
                    return marker.Name switch
                    {
                        "#bigint" when payload.ValueKind == JsonValueKind.String =>
                            new(ItfKind.Integer, Integer(payload.GetString()!, payloadPath), path),
                        "#bigint" => throw Invalid(payloadPath, "Expected an integer string."),
                        "#tup" => Sequence(payload, ItfKind.Tuple, path, payloadPath),
                        "#set" => Sequence(payload, ItfKind.Set, path, payloadPath),
                        "#map" => Map(payload, path, payloadPath),
                        _ => throw Invalid(payloadPath, "Unsupported ITF marker.")
                    };
                }
                return DecodeRecord(element, path);
            default:
                throw Invalid(path, $"Unsupported ITF value {element.ValueKind}.");
        }
    }

    private static BigInteger Integer(string text, string path)
    {
        var digits = text.AsSpan();
        if (digits.StartsWith("-"))
            digits = digits[1..];
        if (digits.IsEmpty || digits.IndexOfAnyExceptInRange('0', '9') >= 0 ||
            !BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            throw Invalid(path, "Expected an exact integer.");
        return value;
    }

    private static ItfValue Sequence(JsonElement element, ItfKind kind, string path, string? payloadPath = null)
    {
        payloadPath ??= path;
        RequireKind(element, JsonValueKind.Array, payloadPath);
        var values = element.EnumerateArray().Select((value, index) => Decode(value, $"{payloadPath}[{index}]"));
        return new(kind, Array.AsReadOnly(values.ToArray()), path);
    }

    private static ItfValue Map(JsonElement element, string path, string payloadPath)
    {
        RequireKind(element, JsonValueKind.Array, payloadPath);
        var entries = new List<KeyValuePair<ItfValue, ItfValue>>();
        foreach (var pair in element.EnumerateArray())
        {
            var pairPath = $"{payloadPath}[{entries.Count}]";
            if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2)
                throw Invalid(pairPath, "Expected a map entry with exactly two items.");
            entries.Add(new(Decode(pair[0], $"{pairPath}[0]"), Decode(pair[1], $"{pairPath}[1]")));
        }
        return new(ItfKind.Map, entries.AsReadOnly(), path);
    }

    internal static void RequireKind(JsonElement element, JsonValueKind kind, string path)
    {
        if (element.ValueKind != kind)
            throw Invalid(path, $"Expected JSON {kind}, found {element.ValueKind}.");
    }

    private static string FieldPath(string path, string name) =>
        $"{path}[{JsonSerializer.Serialize(name)}]";

    private static InvalidDataException Invalid(string path, string message) => new($"{path}: {message}");

    public override string ToString() => Kind switch
    {
        ItfKind.Boolean => AsBoolean() ? "true" : "false",
        ItfKind.String => JsonSerializer.Serialize(AsString()),
        ItfKind.Integer => $"{{\"#bigint\":\"{AsInteger().ToString(CultureInfo.InvariantCulture)}\"}}",
        ItfKind.Record => "{" + string.Join(", ", AsRecord().Select(p => $"{JsonSerializer.Serialize(p.Key)}: {p.Value}")) + "}",
        ItfKind.List => FormatSequence(AsList()),
        ItfKind.Tuple => "{\"#tup\":" + FormatSequence(AsTuple()) + "}",
        ItfKind.Set => "{\"#set\":" + FormatSequence(AsSet()) + "}",
        ItfKind.Map => "{\"#map\":[" + string.Join(", ", AsMap().Select(p => $"[{p.Key}, {p.Value}]")) + "]}",
        _ => throw new InvalidOperationException($"Unknown ITF kind {Kind}.")
    };

    private static string FormatSequence(IReadOnlyList<ItfValue> values) => "[" + string.Join(", ", values) + "]";
}
