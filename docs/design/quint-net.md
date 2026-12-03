# Quint.Net — library design draft

## Goal

A reusable, test-framework-neutral .NET library for testing implementations against Quint traces. Take the useful contract from [Quint Connect](https://github.com/quint-co/quint-connect): generate traces, apply each action to the implementation, then check its state. Keep Quint's evaluator and model checker out of the library. Model checking is a separate workflow; replay can consume its counterexample files when they record actions and inputs.

## Consumer experience

The primary use case is one ordinary async test. An xUnit consumer should be able to write something like this (illustrative API):

```csharp
[Fact]
public Task Counter_matches_Quint() =>
    QuintReplay.RunAsync(
        traces: new QuintCli().Simulate(new("examples/async_counter/async_counter.qnt")
        {
            Seed = "42", Samples = 20, MaxSteps = 10
        }),
        createDriver: () => new AsyncCounter(),
        decodeExpected: state => new CounterSnapshot(state.Field("count").AsInteger(), state.Field("pending").AsInteger()));
```

Swap `new QuintCli().Simulate(...)` for `TraceFiles.Read(path)` to replay the same case without a Quint installation. The assertion mechanism doesn't depend on xUnit, NUnit, or MSTest; a structured replay exception is enough. An xUnit `[Theory]` over saved paths is an ordinary consumer choice, not a feature the library needs to generate.

The driver interface is intentionally narrow:

```csharp
public interface IQuintDriver<TSnapshot> : IAsyncDisposable
{
    ValueTask ApplyAsync(QuintAction action, CancellationToken ct);
    ValueTask<TSnapshot> SnapshotAsync(CancellationToken ct);
}
```

A driver receives the action name and input values, **not** the expected state. It creates or resets implementation state on init and snapshots implementation state independently; `decodeExpected` projects the corresponding model state into the same snapshot type. Give `QuintAction` explicit required/optional pick accessors. `ApplyAsync` should use a switch or dispatch table and reject unbound actions. Offer default equality for small scalar records and an explicit comparer for snapshots with collections, order-insensitive fields, or custom normalization. Don't pretend that default record equality compares collection members structurally.

## Replay contract

- A trace has ordered states. A step consists of the action and inputs that **produced that state**, plus the expected state. Apply and compare at state zero too. Only compare after the driver's action returns; the adapter owns orchestration of any underlying concurrent work and must give `SnapshotAsync` a consistent view.
- Create and dispose a fresh driver per trace, including on failure or cancellation. Replay serially by default. Per-trace parallelism is a future opt-in; xUnit may already run separate tests concurrently.
- Missing/malformed metadata, unsupported encodings, empty traces, and unhandled actions fail explicitly. Fail fast with trace ID/path, state index, action, picks, expected/observed data (or the underlying exception), and seed/Quint version if available. Preserve the exact input trace for debugging; a seed is not a portable reproduction artifact. Drive from inputs, not inferred state differences.
- Keep file reading, metadata extraction, C# dispatch, and comparison separate internally. Avoid exposing a new extension point for each stage; there are two proven ways to supply actions and two proven ways to supply trace files.

## Trace inputs and metadata

| Source | Action decoder | Policy |
|---|---|---|
| `quint run --mbt` or a saved simulation trace | Built-in `mbt::actionTaken` and `mbt::nondetPicks`; unwrap picks' `Some`/`None` and exclude MBT metadata from projections. | Default; pin and test against actual Quint output. |
| Saved trace with explicit action, including `quint test`/`quint verify` output | Configured path(s) into the post-state. Supply a tagged-record decoder; allow a decoder delegate for other schemas. | Explicit opt-in; if extraction fails, don't silently fall back to the built-in decoder. |
| Trace that has no recorded action | None. | Explain why it cannot be replayed and how the model can record actions. Don't guess transitions from state differences. |

Simulation and named `quint test` generation are supported. Keep `quint verify` as a separate CLI job that fails on a counterexample. Reading that file is a separate library operation, so a replay pass cannot turn a failed invariant into a pass. These trace formats are exercised by the [fixtures and tests](../../tests/Quint.Net.Tests/Fixtures/README.md).

The ITF reader should present values with exact integers (`BigInteger`), records, lists, tuples, sets, and maps with non-string keys. Keep the public representation read-only and protect consumers from JSON document lifetime issues. Use strict typed accessors with value-path diagnostics; make missing picks distinct from present malformed values. Support ITF types against fixtures before advertising compatibility. Decode into consumer-owned snapshots rather than adding reflection-based model-to-object magic in v1. The CLI module invokes a pinned executable via argument lists (no shell interpolation), handles cancellation and stderr/stdout, and uses an isolated artifact directory with configurable retention. It does not expose a CLI or parse user arguments.

## Where compile-time generation could earn its keep

| Approach | What it buys | Decision |
|---|---|---|
| Handwritten switch and xUnit methods | Transparent action mapping and breakpoints; no build tooling. A renaming mismatch is detected at replay time. | Default. This provides the same capabilities as the Rust macros. |
| Generate wrappers from C# attributes | Less repetitive C# test setup and dispatch. No check that Quint actually emits those actions. | Defer; a helper or `[Theory]` is cheaper until repetition is measured. |
| Generate typed actions and snapshot shapes from a **model-derived replay contract** | Can catch renamed cases or changed payload types during builds, provided the contract is regenerated and checked against the model. | Consider as a separate tool if real adopters need it. Start with an explicit generate/check command. Don't infer the contract from sampled traces or assume top-level Quint operator names are the emitted names. |

If a Roslyn incremental generator is later warranted, feed it a deterministic manifest via `AdditionalFiles`. The manifest must come from an explicitly modeled, typed action contract or a stable upstream schema—not a generator subprocess running Quint. Generating dispatch/decoding is reasonable; generating the adapter that drives the implementation would remove the independent mapping the test is meant to validate. No build-time dependency on Node, Quint, Java, or network access.

## Release scope and validation

1. **Replay-first:** a single package (`Quint.Net`, availability not checked). Saved ITF, async driver, per-step comparisons, diagnostics. Use original [lease and escrow examples](../../examples/README.md) to exercise tagged actions, per-step checks, and integer-keyed maps with tuple values. Test unknown actions, malformed/empty input, mismatch, disposal, and cancellation. Start on .NET 10; decide additional target frameworks from consumer needs.
2. **CLI parity:** add pinned simulation and a custom tagged-action decoder. Validate with seeded simulations of both original models and one verifier counterexample containing explicit events. Contract-test CLI on supported platforms, particularly Windows launcher behavior, and document compatible Quint versions. Keep CI jobs for CLI acceptance separate from unit tests of offline replay.
3. **Practical proof:** run one stateful .NET example with in-flight operations and one simple example with no external services. A transaction-backed application can exercise the hard cases (durable state and deterministic barriers). The library must not prescribe fixture lifecycle beyond one driver per trace. Let the examples determine whether additional packages or a generator are warranted.

Non-goals for the first release: a Quint compiler, exhaustive implementation scheduling, custom trace minimization, production/runtime instrumentation, automatic schema inference, and framework-specific test discovery.
