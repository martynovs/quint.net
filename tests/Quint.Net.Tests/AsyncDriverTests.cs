using System.Numerics;
using static Quint.Net.Tests.TestFiles;

namespace Quint.Net.Tests;

public sealed class AsyncDriverTests
{
    [Fact]
    public Task Replays_an_in_flight_operation_from_a_verifier_counterexample() =>
        ReplayAsync(TraceFiles.Read(Fixture("async-counter-verifier.itf.json")));

    internal static Task ReplayAsync(IAsyncEnumerable<QuintTrace> traces) =>
        QuintReplay.RunAsync(traces, () => new AsyncCounter(), DecodeSnapshot,
            decodeAction: ActionDecoders.TaggedRecord("event"));

    internal static CounterSnapshot DecodeSnapshot(ItfValue state) =>
        new(state.Field("count").AsInteger(), state.Field("pending").AsInteger());

    internal sealed record CounterSnapshot(BigInteger Count, BigInteger PendingAmount);

    internal sealed class AsyncCounter : IQuintDriver<CounterSnapshot>
    {
        private BigInteger _count;
        private BigInteger _pending;
        private TaskCompletionSource? _release;
        private Task? _transfer;

        public Action? BeforeApply { get; init; }
        public bool AddWrongAmount { get; init; }
        public bool Disposed { get; private set; }
        public int Steps { get; private set; }

        public async ValueTask ApplyAsync(QuintAction action, CancellationToken ct)
        {
            BeforeApply?.Invoke();
            ct.ThrowIfCancellationRequested();
            switch (action.Name)
            {
                case "Init" or "init" when _transfer is null:
                    _count = BigInteger.Zero;
                    break;
                case "Begin" or "begin" when _transfer is null:
                    var amount = action.Required("amount").AsInteger();
                    _pending = amount + (AddWrongAmount ? 1 : 0);
                    _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _transfer = AddAfterReleaseAsync(_pending, _release.Task);
                    break;
                case "Finish" or "finish" when _transfer is not null:
                    _release!.SetResult();
                    await _transfer.WaitAsync(ct);
                    _release = null;
                    _transfer = null;
                    _pending = BigInteger.Zero;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown or disabled action {action}.");
            }
            Steps++;
        }

        public ValueTask<CounterSnapshot> SnapshotAsync(CancellationToken ct) =>
            ValueTask.FromResult(new CounterSnapshot(_count, _pending));

        public async ValueTask DisposeAsync()
        {
            Disposed = true;
            _release?.TrySetCanceled();
            if (_transfer is not null)
            {
                try { await _transfer; }
                catch (OperationCanceledException) { }
            }
        }

        private async Task AddAfterReleaseAsync(BigInteger amount, Task release)
        {
            await release;
            _count += amount;
        }
    }
}
