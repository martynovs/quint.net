namespace Quint.Net;

public interface IQuintDriver<TSnapshot> : IAsyncDisposable
{
    ValueTask ApplyAsync(QuintAction action, CancellationToken ct);
    ValueTask<TSnapshot> SnapshotAsync(CancellationToken ct);

    ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;
}

public enum ReplayStage { DecodeAction, ApplyAction, DecodeExpected, ReadSnapshot, Compare }

public sealed class QuintReplayException : Exception
{
    internal QuintReplayException(
        QuintTrace trace, int stateIndex, ReplayStage stage, QuintAction? action, Exception cause)
        : this(trace, stateIndex, stage, action, false, null, null, cause) { }

    internal QuintReplayException(
        QuintTrace trace, int stateIndex, QuintAction action, object? expected, object? observed)
        : this(trace, stateIndex, ReplayStage.Compare, action, true, expected, observed, null) { }

    private QuintReplayException(
        QuintTrace trace, int stateIndex, ReplayStage stage, QuintAction? action,
        bool isMismatch, object? expected, object? observed, Exception? cause)
        : base(Describe(trace, stateIndex, stage, action, isMismatch, expected, observed, cause), cause)
    {
        TracePath = trace.Path;
        StateIndex = stateIndex;
        Stage = stage;
        Action = action;
        IsMismatch = isMismatch;
        Expected = expected;
        Observed = observed;
        Seed = trace.Seed;
        QuintVersion = trace.QuintVersion;
    }

    public string TracePath { get; }
    public int StateIndex { get; }
    public ReplayStage Stage { get; }
    public QuintAction? Action { get; }
    public bool IsMismatch { get; }
    public object? Expected { get; }
    public object? Observed { get; }
    public string? Seed { get; }
    public string? QuintVersion { get; }

    private static string Describe(
        QuintTrace trace, int index, ReplayStage stage, QuintAction? action, bool mismatch,
        object? expected, object? observed, Exception? cause)
    {
        var source = $"'{trace.Path}', state {index}";
        if (trace.QuintVersion is not null)
            source += $", Quint {trace.QuintVersion}";
        if (trace.Seed is not null)
            source += $", seed {trace.Seed}";
        var actionText = action is null ? "" : $", action {action}";
        var details = mismatch
            ? $"Expected: {expected ?? "<null>"}{Environment.NewLine}Observed: {observed ?? "<null>"}"
            : cause!.Message;
        return $"{source}{actionText} [{stage}]: {details}";
    }
}

public static class QuintReplay
{
    public static Task RunAsync<TSnapshot>(
        IAsyncEnumerable<QuintTrace> traces,
        Func<IQuintDriver<TSnapshot>> createDriver,
        Func<ItfValue, TSnapshot> decodeExpected,
        Func<ItfValue, QuintAction>? decodeAction = null,
        IEqualityComparer<TSnapshot>? comparer = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(createDriver);
        return RunAsync(traces, _ => ValueTask.FromResult(createDriver()), decodeExpected, decodeAction, comparer, ct);
    }

    public static async Task RunAsync<TSnapshot>(
        IAsyncEnumerable<QuintTrace> traces,
        Func<CancellationToken, ValueTask<IQuintDriver<TSnapshot>>> createDriver,
        Func<ItfValue, TSnapshot> decodeExpected,
        Func<ItfValue, QuintAction>? decodeAction = null,
        IEqualityComparer<TSnapshot>? comparer = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(traces);
        ArgumentNullException.ThrowIfNull(createDriver);
        ArgumentNullException.ThrowIfNull(decodeExpected);
        decodeAction ??= ActionDecoders.BuiltIn;
        comparer ??= EqualityComparer<TSnapshot>.Default;
        var sawTrace = false;

        await foreach (var trace in traces.WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            sawTrace = true;

            var driver = await createDriver(ct).ConfigureAwait(false);
            await using (driver.ConfigureAwait(false))
                await ReplayTraceAsync(trace, driver, decodeAction, decodeExpected, comparer, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        if (!sawTrace)
            throw new InvalidDataException("No Quint traces to replay.");
    }

    private static async Task ReplayTraceAsync<TSnapshot>(
        QuintTrace trace,
        IQuintDriver<TSnapshot> driver,
        Func<ItfValue, QuintAction> decodeAction,
        Func<ItfValue, TSnapshot> decodeExpected,
        IEqualityComparer<TSnapshot> comparer,
        CancellationToken ct)
    {
        for (var index = 0; index < trace.States.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var state = trace.States[index];
            QuintAction? action = null;
            var stage = ReplayStage.DecodeAction;
            TSnapshot expected, observed;
            bool matches;
            try
            {
                action = decodeAction(state) ?? throw new InvalidDataException("Action decoder returned no action.");
                stage = ReplayStage.ApplyAction;
                await driver.ApplyAsync(action, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                stage = ReplayStage.DecodeExpected;
                expected = decodeExpected(state.Without(ActionDecoders.ActionTaken, ActionDecoders.NondetPicks));
                stage = ReplayStage.ReadSnapshot;
                observed = await driver.SnapshotAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                stage = ReplayStage.Compare;
                matches = comparer.Equals(expected, observed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                throw new QuintReplayException(trace, index, stage, action, ex);
            }

            if (!matches)
                throw new QuintReplayException(trace, index, action, expected, observed);
        }
    }
}
