using System.Numerics;
using static Quint.Net.Tests.AsyncDriverTests;
using static Quint.Net.Tests.TestFiles;

namespace Quint.Net.Tests;

public sealed class ReplayTests
{
    private const string Simulation = "async-counter-simulation.itf.json";

    [Fact]
    public async Task Replays_real_simulation_and_creates_and_disposes_each_driver()
    {
        var drivers = new List<AsyncCounter>();
        var path = Fixture(Simulation);
        await QuintReplay.RunAsync(
            TraceFiles.Read([path, path]),
            () =>
            {
                var driver = new AsyncCounter();
                drivers.Add(driver);
                return driver;
            },
            state =>
            {
                Assert.DoesNotContain("mbt::actionTaken", state.AsRecord().Keys);
                Assert.DoesNotContain("#meta", state.AsRecord().Keys);
                return DecodeSnapshot(state);
            });

        Assert.Equal(2, drivers.Count);
        Assert.All(drivers, driver =>
        {
            Assert.True(driver.Disposed);
            Assert.Equal(5, driver.Steps);
        });
    }

    [Fact]
    public async Task Reports_mismatch_and_disposes_driver()
    {
        var driver = new AsyncCounter { AddWrongAmount = true };
        var error = await Assert.ThrowsAsync<QuintReplayException>(() => QuintReplay.RunAsync(
            TraceFiles.Read(Fixture(Simulation)), () => driver, DecodeSnapshot));

        Assert.True(error.IsMismatch);
        Assert.Equal(ReplayStage.Compare, error.Stage);
        Assert.Equal(1, error.StateIndex);
        Assert.Equal("begin", error.Action?.Name);
        var amount = error.Action!.Required("amount").AsInteger();
        Assert.Equal(new CounterSnapshot(0, amount), error.Expected);
        Assert.Equal(new CounterSnapshot(0, amount + 1), error.Observed);
        Assert.Contains("amount", error.Message);
        Assert.EndsWith(Simulation, error.TracePath);
        Assert.True(driver.Disposed);
        Assert.Equal(2, driver.Steps);
    }

    [Fact]
    public async Task Checks_state_zero()
    {
        var error = await Assert.ThrowsAsync<QuintReplayException>(() => QuintReplay.RunAsync(
            TraceFiles.Read(Fixture(Simulation)), () => new AsyncCounter(),
            state => DecodeSnapshot(state) with { Count = BigInteger.One }));
        Assert.Equal(0, error.StateIndex);
        Assert.Equal("init", error.Action?.Name);
    }

    [Fact]
    public async Task Does_not_wrap_requested_cancellation_and_disposes_driver()
    {
        using var cts = new CancellationTokenSource();
        var driver = new AsyncCounter { BeforeApply = cts.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => QuintReplay.RunAsync(
            TraceFiles.Read(Fixture(Simulation)), () => driver, DecodeSnapshot, ct: cts.Token));
        Assert.True(driver.Disposed);
    }

    [Fact]
    public async Task Rejects_empty_trace_source()
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            QuintReplay.RunAsync(TraceFiles.Read(Array.Empty<string>()), () => new AsyncCounter(), DecodeSnapshot));
        Assert.Contains("No Quint traces", error.Message);
    }

    [Theory]
    [InlineData("""{"states":[]}""", "no states")]
    [InlineData("""{"states":[{"data":{"#foo":[]}}]}""", "#foo")]
    [InlineData("""{"states":[{"data":{"#map":[["bad"]]}}]}""", "exactly two")]
    [InlineData("""{"states":[{"data":{"#bigint":"1.0"}}]}""", "exact integer")]
    [InlineData("""{"states":[{"data":false,"data":true}]}""", "Duplicate record field")]
    [InlineData("""{"states":[{"data":null}]}""", "Unsupported ITF value")]
    [InlineData("""{"states":["not a state"]}""", "$.states[0]")]
    [InlineData("""{"states":[""", "Unable to read ITF trace")]
    public async Task Rejects_bad_trace_with_path(string contents, string message)
    {
        var scratch = Scratch();
        var path = Path.Combine(scratch, "bad.itf.json");
        try
        {
            await File.WriteAllTextAsync(path, contents);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                QuintReplay.RunAsync(TraceFiles.Read(path), () => new AsyncCounter(), DecodeSnapshot));
            Assert.Contains(message, error.Message);
            Assert.Contains(path, error.Message);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Theory]
    [InlineData("""{"count":0,"pending":0}""", ReplayStage.DecodeAction, "recorded by the model")]
    [InlineData("""{"mbt::actionTaken":"","mbt::nondetPicks":{}}""", ReplayStage.DecodeAction, "anonymous")]
    [InlineData("""{"mbt::actionTaken":"missing","mbt::nondetPicks":{}}""", ReplayStage.ApplyAction, "Unknown or disabled action")]
    [InlineData("""{"mbt::actionTaken":"begin","mbt::nondetPicks":{}}""", ReplayStage.ApplyAction, "missing required pick")]
    [InlineData("""{"mbt::actionTaken":"begin","mbt::nondetPicks":{"amount":{"tag":"Some"}}}""",
        ReplayStage.DecodeAction, "Required record field")]
    [InlineData("""{"mbt::actionTaken":"begin","mbt::nondetPicks":{"amount":{"tag":"Some","value":"oops"}}}""",
        ReplayStage.ApplyAction, "Expected Integer")]
    public async Task Rejects_invalid_actions(string state, ReplayStage stage, string message)
    {
        var scratch = Scratch();
        var path = Path.Combine(scratch, "bad-action.itf.json");
        try
        {
            await File.WriteAllTextAsync(path, "{\"states\":[" + state + "]}");
            var error = await Assert.ThrowsAsync<QuintReplayException>(() =>
                QuintReplay.RunAsync(TraceFiles.Read(path), () => new AsyncCounter(), DecodeSnapshot));
            Assert.Equal(stage, error.Stage);
            Assert.Equal(0, error.StateIndex);
            Assert.Contains(message, error.Message);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public async Task Reads_exact_integers_and_preserves_distinct_collection_kinds()
    {
        var scratch = Scratch();
        var path = Path.Combine(scratch, "values.itf.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {"states":[{"data":{"#map":[[{"#bigint":"-999999999999999999999999999"},[true,{"#tup":[]},{"#set":["one"]},123]]]}}]}
                """);
            await using var traces = TraceFiles.Read(path).GetAsyncEnumerator();
            Assert.True(await traces.MoveNextAsync());
            var entry = Assert.Single(traces.Current.States[0].Field("data").AsMap());
            Assert.Equal(BigInteger.Parse("-999999999999999999999999999"), entry.Key.AsInteger());
            var list = entry.Value.AsList();
            Assert.True(list[0].AsBoolean());
            Assert.Empty(list[1].AsTuple());
            Assert.Equal("one", Assert.Single(list[2].AsSet()).AsString());
            Assert.Equal(new BigInteger(123), list[3].AsInteger());
            Assert.Throws<InvalidDataException>(() => list[1].AsList());
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

}
