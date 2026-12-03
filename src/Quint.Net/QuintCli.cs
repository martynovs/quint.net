using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Quint.Net;

public sealed record QuintCliOptions
{
    public string Executable { get; init; } = "quint";
    public IReadOnlyList<string> PrefixArguments { get; init; } = [];
    public string? ExpectedVersion { get; init; }
    /// <summary>Optional parent directory for trace runs. Defaults to the system temporary directory.</summary>
    public string? ArtifactRoot { get; init; }
    public bool KeepArtifacts { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
}

public enum QuintBackend { Rust, TypeScript }

public abstract record QuintRunOptions(string SpecPath)
{
    public string? MainModule { get; init; }
    public string? Seed { get; init; }
    public int Samples { get; init; } = 20;
    public QuintBackend Backend { get; init; } = QuintBackend.Rust;
}

public sealed record QuintSimulationOptions(string SpecPath) : QuintRunOptions(SpecPath)
{
    public string? Init { get; init; }
    public string? Step { get; init; }
    public int MaxSteps { get; init; } = 20;
    public int? TraceCount { get; init; }
    public int Threads { get; init; } = 1;
}

public sealed record QuintTestOptions(string SpecPath, string TestName) : QuintRunOptions(SpecPath);

public sealed class QuintCliException : Exception
{
    internal QuintCliException(string message, int? exitCode = null, string? standardOutput = null,
        string? standardError = null, string? artifactDirectory = null, Exception? inner = null)
        : base(artifactDirectory is null ? message : $"{message}{Environment.NewLine}Artifacts: {artifactDirectory}", inner)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
        ArtifactDirectory = artifactDirectory;
    }

    public int? ExitCode { get; }
    public string? StandardOutput { get; }
    public string? StandardError { get; }
    public string? ArtifactDirectory { get; }
}

/// <summary>Generate replay input through the Quint command-line executable.</summary>
public sealed class QuintCli
{
    private readonly QuintCliOptions _options;

    public QuintCli(QuintCliOptions? options = null)
    {
        _options = options ?? new();
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.Executable);
        if (_options.ArtifactRoot is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(_options.ArtifactRoot, nameof(QuintCliOptions.ArtifactRoot));
        if (_options.Timeout <= TimeSpan.Zero || _options.Timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout must be positive and supported by a .NET timer.");
        _options = _options with { PrefixArguments = _options.PrefixArguments.ToArray() };
    }

    public IAsyncEnumerable<QuintTrace> Simulate(QuintSimulationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSteps);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Threads);
        var count = options.TraceCount ?? options.Samples;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        if (count > options.Samples)
            throw new ArgumentOutOfRangeException(nameof(options), "Trace count cannot exceed samples.");
        List<string> args = ["--mbt", "--max-steps", Number(options.MaxSteps), "--n-traces", Number(count)];
        if (options.Backend == QuintBackend.Rust)
            args.AddRange(["--n-threads", Number(options.Threads)]);
        AddOption(args, "--init", options.Init);
        AddOption(args, "--step", options.Step);
        return Generate("run", options, args, "run_{seq}.itf.json");
    }

    /// <summary>Generate traces for a named Quint test. The model must record its own replay actions.</summary>
    public IAsyncEnumerable<QuintTrace> Test(QuintTestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.TestName);
        return Generate("test", options, ["--match", $"^{Regex.Escape(options.TestName)}$"], "test_{seq}.itf.json");
    }

    private async IAsyncEnumerable<QuintTrace> Generate(
        string command, QuintRunOptions options, IReadOnlyList<string> extra, string fileTemplate,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.Samples);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.SpecPath);
        var spec = Path.GetFullPath(options.SpecPath);
        var backend = options.Backend switch
        {
            QuintBackend.Rust => "rust",
            QuintBackend.TypeScript => "typescript",
            _ => throw new ArgumentOutOfRangeException(nameof(options), "Unknown Quint backend.")
        };
        var version = (await ExecuteAsync(["--version"], null, ct).ConfigureAwait(false)).Trim();
        if (version.Length == 0)
            throw new QuintCliException("Quint returned an empty version.");
        if (_options.ExpectedVersion is { } expected && version != expected)
            throw new QuintCliException($"Expected Quint {expected}, found {version}.");

        var seed = options.Seed ?? $"0x{Convert.ToHexString(RandomNumberGenerator.GetBytes(4))}";
        var directory = _options.ArtifactRoot is { } root
            ? Directory.CreateDirectory(Path.Combine(Path.GetFullPath(root), Guid.NewGuid().ToString("N")))
            : Directory.CreateTempSubdirectory("quint-net-");
        try
        {
            List<string> args =
            [
                command, spec, "--seed", seed, "--backend", backend, "--max-samples", Number(options.Samples),
                "--out-itf", Path.Combine(directory.FullName, fileTemplate), "--verbosity", "0"
            ];
            args.AddRange(extra);
            AddOption(args, "--main", options.MainModule);
            await ExecuteAsync(args, directory.FullName, ct).ConfigureAwait(false);

            var paths = directory.GetFiles($"{command}_*.itf.json").OrderBy(f => TraceNumber(f.Name))
                .ThenBy(f => f.Name, StringComparer.Ordinal).ToArray();
            if (paths.Length == 0)
                throw new QuintCliException("Quint completed without emitting any trace files.", artifactDirectory: directory.FullName);
            foreach (var path in paths)
                yield return await TraceFiles.ReadOneAsync(path.FullName, seed, version, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!_options.KeepArtifacts)
                directory.Delete(recursive: true);
        }
    }

    private async Task<string> ExecuteAsync(IReadOnlyList<string> args, string? artifacts, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_options.Timeout);
        ct.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new(_options.Executable)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        foreach (var arg in _options.PrefixArguments.Concat(args))
            process.StartInfo.ArgumentList.Add(arg);

        try
        {
            if (!process.Start())
                throw new QuintCliException($"Could not start '{_options.Executable}'.", artifactDirectory: artifacts);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            var windowsHint = OperatingSystem.IsWindows()
                ? " For an npm installation, configure node.exe and the Quint CLI script as a prefix argument."
                : "";
            throw new QuintCliException($"Could not start '{_options.Executable}'.{windowsHint}",
                artifactDirectory: artifacts, inner: ex);
        }

        var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
        var stderr = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            throw new QuintCliException($"Quint command '{args[0]}' timed out after {_options.Timeout}.",
                artifactDirectory: artifacts, inner: ex);
        }

        if (process.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(stderr.Result) ? stdout.Result : stderr.Result;
            throw new QuintCliException($"Quint command '{args[0]}' exited with code {process.ExitCode}: {details.Trim()}",
                process.ExitCode, stdout.Result, stderr.Result, artifacts);
        }
        return stdout.Result;
    }

    private static void AddOption(List<string> args, string name, string? value)
    {
        if (value is not null)
            args.AddRange([name, value]);
    }

    private static string Number(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static int TraceNumber(string filename)
    {
        const string suffix = ".itf.json";
        var stem = filename.AsSpan(0, filename.Length - suffix.Length);
        return int.TryParse(stem[(stem.IndexOf('_') + 1)..], System.Globalization.CultureInfo.InvariantCulture,
            out var number) ? number : int.MaxValue;
    }
}
