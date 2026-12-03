using static Quint.Net.Tests.TestFiles;

namespace Quint.Net.Tests;

public sealed class ExampleReplayTests
{
    [Fact]
    public Task Replays_expiry_and_stale_completion_after_reacquisition() =>
        ReplayLeaseQueueAsync(TraceFiles.Read(Fixture("lease-queue.itf.json")));

    [Fact]
    public Task Replays_partial_settlement_and_duplicate_or_conflicting_receipts() =>
        ReplayEscrowAsync(TraceFiles.Read(Fixture("escrow.itf.json")));

    internal static Task ReplayLeaseQueueAsync(IAsyncEnumerable<QuintTrace> traces) =>
        QuintReplay.RunAsync(traces, () => new LeaseQueueDriver(), state => new JobSnapshot(
                Enum.Parse<JobPhase>(state.Field("phase").AsString()),
                state.Field("owner").AsString(),
                (int)state.Field("epoch").AsInteger(),
                state.Field("completedBy").AsString(),
                (int)state.Field("completedFence").AsInteger()),
            decodeAction: ActionDecoders.TaggedRecord("event"));

    internal static Task ReplayEscrowAsync(IAsyncEnumerable<QuintTrace> traces) =>
        QuintReplay.RunAsync(traces, () => new EscrowDriver(), state => new EscrowSnapshot(
                (int)state.Field("available").AsInteger(),
                (int)state.Field("reserved").AsInteger(),
                (int)state.Field("captured").AsInteger(),
                Enum.Parse<Outcome>(state.Field("outcome").AsString()),
                FormatReceipts(state.Field("receipts").AsMap().Select(entry =>
                {
                    var receipt = entry.Value.AsTuple();
                    return new KeyValuePair<int, Request>((int)entry.Key.AsInteger(),
                        new(Enum.Parse<Operation>(receipt[0].AsString()), (int)receipt[1].AsInteger()));
                }))),
            decodeAction: ActionDecoders.TaggedRecord("event"));

    private enum JobPhase { Ready, Leased, Done }
    private sealed record Lease(string Worker, int Fence);
    private sealed record JobSnapshot(JobPhase Phase, string Owner, int Epoch, string CompletedBy, int CompletedFence);

    private sealed class LeaseQueue
    {
        private Lease? _active;
        private Lease? _completed;
        private int _epoch;

        public void Claim(string worker)
        {
            if (_active is not null || _completed is not null)
                throw new InvalidOperationException("The job is not ready.");
            _active = new(worker, ++_epoch);
        }

        public void Expire() => _active = null;

        public void Complete(string worker, int fence)
        {
            if (_active == new Lease(worker, fence))
            {
                _completed = _active;
                _active = null;
            }
        }

        public JobSnapshot Snapshot() => new(
            _completed is not null ? JobPhase.Done : _active is not null ? JobPhase.Leased : JobPhase.Ready,
            (_active ?? _completed)?.Worker ?? "",
            _epoch,
            _completed?.Worker ?? "",
            _completed?.Fence ?? 0);
    }

    private sealed class LeaseQueueDriver : IQuintDriver<JobSnapshot>
    {
        private LeaseQueue _queue = new();

        public ValueTask ApplyAsync(QuintAction action, CancellationToken ct)
        {
            switch (action.Name)
            {
                case "Init":
                    _queue = new();
                    break;
                case "Claim":
                    _queue.Claim(action.Required("worker").AsString());
                    break;
                case "Expire":
                    _queue.Expire();
                    break;
                case "Complete":
                    _queue.Complete(action.Required("worker").AsString(), (int)action.Required("fence").AsInteger());
                    break;
                default:
                    throw new InvalidOperationException($"Unknown action {action.Name}.");
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<JobSnapshot> SnapshotAsync(CancellationToken ct) => ValueTask.FromResult(_queue.Snapshot());
    }

    private enum Operation { Reserve, Capture, Release }
    private enum Outcome { Opened, Applied, Replay, Conflict, Insufficient }
    private sealed record Request(Operation Operation, int Amount);
    private sealed record EscrowSnapshot(int Available, int Reserved, int Captured, Outcome Outcome, string Receipts);

    private static string FormatReceipts(IEnumerable<KeyValuePair<int, Request>> entries) =>
        string.Join(";", entries.OrderBy(entry => entry.Key)
            .Select(entry => $"{entry.Key}:{entry.Value.Operation}:{entry.Value.Amount}"));

    private sealed class Escrow(int balance)
    {
        private int _available = balance;
        private int _reserved;
        private int _captured;
        private readonly Dictionary<int, Request> _receipts = new();

        public Outcome Submit(int key, Request request)
        {
            if (_receipts.TryGetValue(key, out var previous))
                return previous == request ? Outcome.Replay : Outcome.Conflict;

            var amount = request.Amount;
            switch (request.Operation)
            {
                case Operation.Reserve when _available >= amount:
                    _available -= amount;
                    _reserved += amount;
                    break;
                case Operation.Capture when _reserved >= amount:
                    _reserved -= amount;
                    _captured += amount;
                    break;
                case Operation.Release when _reserved >= amount:
                    _reserved -= amount;
                    _available += amount;
                    break;
                default:
                    return Outcome.Insufficient;
            }

            _receipts.Add(key, request);
            return Outcome.Applied;
        }

        public EscrowSnapshot Snapshot(Outcome outcome) =>
            new(_available, _reserved, _captured, outcome, FormatReceipts(_receipts));
    }

    private sealed class EscrowDriver : IQuintDriver<EscrowSnapshot>
    {
        private Escrow _escrow = new(10);
        private Outcome _outcome;

        public ValueTask ApplyAsync(QuintAction action, CancellationToken ct)
        {
            switch (action.Name)
            {
                case "Init":
                    _escrow = new(10);
                    _outcome = Outcome.Opened;
                    break;
                case "Command":
                    var operation = Enum.Parse<Operation>(action.Required("kind").AsString());
                    var key = (int)action.Required("key").AsInteger();
                    var amount = (int)action.Required("amount").AsInteger();
                    _outcome = _escrow.Submit(key, new(operation, amount));
                    break;
                default:
                    throw new InvalidOperationException($"Unknown action {action.Name}.");
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<EscrowSnapshot> SnapshotAsync(CancellationToken ct) =>
            ValueTask.FromResult(_escrow.Snapshot(_outcome));
    }
}
