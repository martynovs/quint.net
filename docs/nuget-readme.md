# Quint.Net

**Model-based testing for .NET.** Replay traces from [Quint](https://quint-lang.org/) against C# code and compare the model's expected state with the implementation's state after every action.

Quint.Net targets .NET 10, has no NuGet dependencies, and works from any async test framework. Add it to the **test project**, not the application.

## Replay a trace

```csharp
using Quint.Net;

await QuintReplay.RunAsync(
    TraceFiles.Read("scenario.itf.json"),
    () => new MyDriver(),
    modelState => new MySnapshot(modelState.Field("count").AsInteger()));
```

Implement `IQuintDriver<MySnapshot>` to apply recorded actions to your implementation and read back its state. Keep the driver's state read independent of the model projection. A new driver is created per trace, and a mismatch reports the trace, step, and action.

Saved ITF traces replay offline. To generate traces, install the upstream Quint CLI and put it on your PATH:

```sh
npm install --global @informalsystems/quint@0.35.0
```

Use `new QuintCli().Simulate(new("model.qnt"))` in place of `TraceFiles.Read(...)` to sample traces from the model. For traces with a model-owned tagged action at `event`, use `decodeAction: ActionDecoders.TaggedRecord("event")`.

Run `quint verify` separately to check model invariants. Passing a replay test means the implementation matched that trace; it does not prove correctness on untested executions.

[Project and examples](https://github.com/martynovs/quint.net) · License: MIT or Apache-2.0, at your option.
