# Quint.Net

[![CI](https://github.com/martynovs/quint.net/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/martynovs/quint.net/actions/workflows/ci.yml)

**Turn Quint model traces into tests for your .NET implementation.**

[Quint](https://quint-lang.org/) checks invariants on a model. Quint.Net takes a trace from that model, sends each recorded action and its inputs to your C# code, and compares the resulting state after every step. A failure identifies the trace, step, action, and expected versus observed state.

- **Replay offline** from a saved [Informal Trace Format (ITF)](https://apalache-mc.org/docs/adr/015adr-trace.html) file. No Quint installation required.
- **Generate fresh traces** with `quint run` or `quint test`, using the upstream executable directly.
- **Use your preferred test framework.** Quint.Net targets .NET 10 and has no NuGet dependencies.

## Get started

Add Quint.Net to your **test project**. It isn’t published to NuGet.org yet, so reference a clone:

```sh
dotnet add path/to/Your.Tests.csproj reference /path/to/quint.net/src/Quint.Net/Quint.Net.csproj
```

Alternatively, download the `quint-net-nuget` artifact from a successful [CI run](https://github.com/martynovs/quint.net/actions/workflows/ci.yml), extract it, and install the package from that directory:

```sh
dotnet add path/to/Your.Tests.csproj package Quint.Net --version 0.1.0 --source /path/to/extracted/artifact
```

If your tests generate traces, install Quint globally and make sure it is on your `PATH`:

```sh
npm install --global @informalsystems/quint@0.35.0
quint --version
```

On macOS and Linux, `new QuintCli()` finds it automatically. Set `ExpectedVersion` to enforce the version. Run `dotnet test` in your own project; the `QUINT_NET_TEST_*` variables below are only for running Quint.Net’s repository tests. If you only replay saved ITF traces, skip the npm install.

The [async counter example](examples/async_counter/async_counter.qnt) starts an increment, leaves it pending, and commits it in a later step. Its [C# driver](tests/Quint.Net.Tests/AsyncDriverTests.cs) uses a task gate rather than a timer. With that driver, a test looks like this:

```csharp
using Quint.Net;

[Fact]
public Task Async_counter_matches_Quint() =>
    QuintReplay.RunAsync(
        new QuintCli(new() { ExpectedVersion = "0.35.0" })
            .Simulate(new(specPath) { Seed = "42", Samples = 4, MaxSteps = 10 }),
        () => new AsyncCounter(),
        state => new CounterSnapshot(state.Field("count").AsInteger(), state.Field("pending").AsInteger()));
```

Here `specPath` points to the Quint spec. The driver implements `IQuintDriver<TSnapshot>`: `ApplyAsync` receives the action and inputs, and `SnapshotAsync` reads the real implementation state. The driver never sees the expected model state. A fresh driver is created per trace, and initialization is checked too. If your snapshots contain collections, provide an equality comparer or project them to values with structural equality.

## Choose a trace source

| Source | How to replay |
|---|---|
| Fresh simulation | `QuintCli.Simulate` calls `quint run --mbt`. The built-in action decoder is used by default. |
| Saved simulation | Use `TraceFiles.Read(path)` instead. |
| Named test | `QuintCli.Test` calls `quint test`. Record the action and inputs in the model and configure a decoder. |
| Verifier counterexample | Run `quint verify` separately, save the ITF file, and replay via `TraceFiles.Read(path)` with a decoder for model-recorded actions. |

For a tagged Quint action stored in a state field called `event`, pass `decodeAction: ActionDecoders.TaggedRecord("event")`. See the [async example](tests/Quint.Net.Tests/AsyncDriverTests.cs) for a complete test. Replay does not prove that the implementation is correct on untested executions, and successfully replaying a counterexample does not make the violated invariant pass.

Generated traces go into a unique directory under the system temporary directory. Set `ArtifactRoot` to choose another parent, or `KeepArtifacts = false` to clean up after the run. For Windows npm installations, set `Executable = "node.exe"` and give the absolute path to the Quint CLI script as the first entry in `PrefixArguments`; Quint.Net does not run npm's `.cmd` shim through a shell.

## Examples

| Model | What it exercises |
|---|---|
| [Lease queue](examples/lease_queue/lease_queue.qnt) | Expiry, reacquisition, and rejection of stale fencing tokens. |
| [Escrow](examples/escrow/escrow.qnt) | Partial settlement, idempotent retries, and key conflicts. |
| [Async counter](examples/async_counter/async_counter.qnt) | An operation that remains in flight across replay steps. |

See the [example guide](examples/README.md) for running the models and the [design notes](docs/design/quint-net.md) for how replay works.

## Develop

```sh
dotnet test Quint.Net.slnx
```

To also run live integration tests on macOS/Linux:

```sh
npm install --global @informalsystems/quint@0.35.0
QUINT_NET_TEST_EXECUTABLE=quint dotnet test Quint.Net.slnx
```

CI runs the test suite with Quint 0.35.0 on Linux, macOS, and Windows. On Linux it also checks the lease and escrow invariants and uploads a NuGet package as a workflow artifact. Publishing to NuGet.org is a separate, [manual release workflow](docs/publishing.md).

## License

Quint.Net is dual-licensed under the [MIT License](LICENSE-MIT) or [Apache License 2.0](LICENSE-APACHE), at your option.
