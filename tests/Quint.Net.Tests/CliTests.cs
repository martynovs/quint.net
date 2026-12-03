using static Quint.Net.Tests.AsyncDriverTests;
using static Quint.Net.Tests.TestFiles;

namespace Quint.Net.Tests;

public sealed class QuintCliFactAttribute : FactAttribute
{
    internal const string ExecutableVariable = "QUINT_NET_TEST_EXECUTABLE";
    internal const string ScriptVariable = "QUINT_NET_TEST_SCRIPT";

    public QuintCliFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ExecutableVariable)))
            Skip = $"Set {ExecutableVariable} to run live Quint integration tests.";
    }
}

public sealed class CliTests
{
    private static string CounterSpec => Example("async_counter", "async_counter.qnt");

    [QuintCliFact]
    public async Task Simulates_and_replays_with_version_seed_and_spaces_in_paths()
    {
        var scratch = Scratch();
        try
        {
            var cli = CreateCli(Path.Combine(scratch, "artifact directory"));
            var specWithSpaces = Path.Combine(scratch, "async counter.qnt");
            File.Copy(CounterSpec, specWithSpaces);
            int drivers = 0;
            await QuintReplay.RunAsync(
                cli.Simulate(new(specWithSpaces)
                {
                    MainModule = "async_counter",
                    Seed = "42",
                    Samples = 2,
                    MaxSteps = 4
                }),
                () =>
                {
                    drivers++;
                    return new AsyncCounter();
                },
                DecodeSnapshot);

            Assert.Equal(2, drivers);
            Assert.Equal(2, Directory.GetFiles(scratch, "*.itf.json", SearchOption.AllDirectories).Length);

            var mismatch = await Assert.ThrowsAsync<QuintReplayException>(() => QuintReplay.RunAsync(
                cli.Simulate(new(specWithSpaces)
                {
                    MainModule = "async_counter",
                    Seed = "42",
                    Samples = 1,
                    MaxSteps = 4
                }),
                () => new AsyncCounter { AddWrongAmount = true },
                DecodeSnapshot));

            Assert.Equal("42", mismatch.Seed);
            Assert.Equal("0.35.0", mismatch.QuintVersion);
            Assert.True(File.Exists(mismatch.TracePath));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Generates_named_test_traces_and_can_clean_up()
    {
        var scratch = Scratch();
        try
        {
            var cli = CreateCli(scratch, keep: false);
            var count = 0;
            await foreach (var trace in cli.Test(new(CounterSpec, "roundTripTest")
            {
                Seed = "42",
                Samples = 1
            }))
            {
                count++;
                Assert.Equal(3, trace.States.Count);
                Assert.False(trace.States[0].AsRecord().ContainsKey("mbt::actionTaken"));
                Assert.True(File.Exists(trace.Path));
            }

            Assert.Equal(1, count);
            Assert.Empty(Directory.GetDirectories(scratch));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Replays_named_test_with_explicit_actions()
    {
        var scratch = Scratch();
        try
        {
            await ReplayAsync(CreateCli(scratch).Test(new(CounterSpec, "roundTripTest")
            {
                Seed = "42",
                Samples = 1
            }));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Replays_seeded_simulations_for_both_original_models()
    {
        var scratch = Scratch();
        try
        {
            var cli = CreateCli(scratch, keep: false);
            await ExampleReplayTests.ReplayLeaseQueueAsync(cli.Simulate(
                new(Example("lease_queue", "lease_queue.qnt"))
                {
                    Seed = "42",
                    Samples = 6,
                    MaxSteps = 10
                }));
            await ExampleReplayTests.ReplayEscrowAsync(cli.Simulate(
                new(Example("escrow", "escrow.qnt"))
                {
                    Seed = "42",
                    Samples = 6,
                    MaxSteps = 10
                }));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Times_out_and_cleans_up_the_trace_directory()
    {
        var scratch = Scratch();
        try
        {
            // A controllable CLI stand-in: version returns immediately; generation never exits.
            var cli = new QuintCli(new()
            {
                Executable = "node",
                PrefixArguments = ["-e", "if (process.argv[1] === '--version') console.log('0.35.0'); else setInterval(() => {}, 100);", "--"],
                ArtifactRoot = scratch,
                Timeout = TimeSpan.FromSeconds(2),
                KeepArtifacts = false
            });
            var error = await Assert.ThrowsAsync<QuintCliException>(() => QuintReplay.RunAsync(
                cli.Simulate(new(CounterSpec)), () => new AsyncCounter(), DecodeSnapshot));
            Assert.Contains("'run' timed out", error.Message);
            Assert.Empty(Directory.GetDirectories(scratch));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Does_not_replay_when_quint_fails()
    {
        var scratch = Scratch();
        try
        {
            var cli = CreateCli(scratch);
            var error = await Assert.ThrowsAsync<QuintCliException>(() => QuintReplay.RunAsync(
                cli.Simulate(new(Path.Combine(scratch, "missing.qnt"))),
                () => throw new InvalidOperationException("Driver should not be constructed."),
                DecodeSnapshot));
            Assert.NotEqual(0, error.ExitCode);
            Assert.True(Directory.Exists(error.ArtifactDirectory));
            Assert.False(string.IsNullOrEmpty(error.StandardError) && string.IsNullOrEmpty(error.StandardOutput));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [QuintCliFact]
    public async Task Enforces_the_configured_quint_version()
    {
        var scratch = Scratch();
        try
        {
            var cli = CreateCli(scratch, expected: "99.99.99");
            var error = await Assert.ThrowsAsync<QuintCliException>(() => QuintReplay.RunAsync(
                cli.Simulate(new(CounterSpec)), () => new AsyncCounter(), DecodeSnapshot));
            Assert.Contains("Expected Quint 99.99.99, found 0.35.0", error.Message);
            Assert.Empty(Directory.GetDirectories(scratch));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private static QuintCli CreateCli(string root, bool keep = true, string expected = "0.35.0") => new(new()
    {
        Executable = Environment.GetEnvironmentVariable(QuintCliFactAttribute.ExecutableVariable)!,
        PrefixArguments = Environment.GetEnvironmentVariable(QuintCliFactAttribute.ScriptVariable) is { } script
            ? [script]
            : [],
        ExpectedVersion = expected,
        ArtifactRoot = root,
        KeepArtifacts = keep
    });
}
