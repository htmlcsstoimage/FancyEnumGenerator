using BenchmarkDotNet.Attributes;
using EnumsNET;

namespace FancyEnumGenerator.Benchmarks;

/// <summary>
/// Parsing a shuffled mix of inputs rather than one input over and over. With a single repeated input the CPU learns
/// every branch a parser takes, which flatters anything that branches on the input (a binary search, an if-chain);
/// real traffic varies. Each operation is one parse; every iteration walks the same 1,024 inputs, about 1 in 8 a miss
/// of the same length as a real name, so it gets past any length check.
/// </summary>
[Config(typeof(BenchmarkConfig))]
public class VariedParseBenchmarks
{
    private const int Count = 1024;
    private string[] _medium = [];
    private string[] _large = [];
    private string[] _prefixed = [];

    [GlobalSetup]
    public void Setup()
    {
        _medium = Inputs.Varied<Medium>(Count, seed: 3);
        _large = Inputs.Varied<Large>(Count, seed: 1);
        _prefixed = Inputs.Varied<Prefixed>(Count, seed: 2);
        Inputs.AssertAgree("Medium", Bcl_Medium(), FancyEnum_Medium(), NetEscapades_Medium(), EnumsNet_Medium());
        Inputs.AssertAgree("Large", Bcl_Large(), FancyEnum_Large(), NetEscapades_Large(), EnumsNet_Large());
        Inputs.AssertAgree("Prefixed", Bcl_Prefixed(), FancyEnum_Prefixed(), NetEscapades_Prefixed(), EnumsNet_Prefixed());
    }

    // Each returns the sum of what it parsed (-1 for a miss), so the libraries can be checked against each other.
    [Benchmark(Baseline = true, OperationsPerInvoke = Count), BenchmarkCategory("Medium")]
    public int Bcl_Medium() { var sum = 0; foreach (var input in _medium) { sum += Enum.TryParse<Medium>(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Medium")]
    public int FancyEnum_Medium() { var sum = 0; foreach (var input in _medium) { sum += Medium.TryParseFancy(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Medium")]
    public int NetEscapades_Medium() { var sum = 0; foreach (var input in _medium) { sum += NeMediumExtensions.TryParse(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Medium")]
    public int EnumsNet_Medium() { var sum = 0; foreach (var input in _medium) { sum += Enums.TryParse<Medium>(input, false, out var result) ? (int)result : -1; } return sum; }

    [Benchmark(Baseline = true, OperationsPerInvoke = Count), BenchmarkCategory("Large")]
    public int Bcl_Large() { var sum = 0; foreach (var input in _large) { sum += Enum.TryParse<Large>(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Large")]
    public int FancyEnum_Large() { var sum = 0; foreach (var input in _large) { sum += Large.TryParseFancy(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Large")]
    public int NetEscapades_Large() { var sum = 0; foreach (var input in _large) { sum += NeLargeExtensions.TryParse(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Large")]
    public int EnumsNet_Large() { var sum = 0; foreach (var input in _large) { sum += Enums.TryParse<Large>(input, false, out var result) ? (int)result : -1; } return sum; }

    [Benchmark(Baseline = true, OperationsPerInvoke = Count), BenchmarkCategory("Prefixed")]
    public int Bcl_Prefixed() { var sum = 0; foreach (var input in _prefixed) { sum += Enum.TryParse<Prefixed>(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Prefixed")]
    public int FancyEnum_Prefixed() { var sum = 0; foreach (var input in _prefixed) { sum += Prefixed.TryParseFancy(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Prefixed")]
    public int NetEscapades_Prefixed() { var sum = 0; foreach (var input in _prefixed) { sum += NePrefixedExtensions.TryParse(input, out var result) ? (int)result : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("Prefixed")]
    public int EnumsNet_Prefixed() { var sum = 0; foreach (var input in _prefixed) { sum += Enums.TryParse<Prefixed>(input, false, out var result) ? (int)result : -1; } return sum; }
}
