using BenchmarkDotNet.Attributes;
using EnumsNET;

namespace FancyEnumGenerator.Benchmarks;

/// <summary>
/// Formatting a shuffled mix of values rather than one value over and over (see <see cref="VariedParseBenchmarks"/> for why).
/// Each operation formats one value; every iteration walks the same 16,384 declared members, and returns the total length.
/// That many because an M1 Max can learn the order of 1,024: a <c>switch</c> then measures about three times faster than with these.
/// </summary>
[Config(typeof(BenchmarkConfig))]
public class VariedFormatBenchmarks
{
    private const int Count = 16_384;
    private readonly char[] _buffer = new char[64];
    private Large[] _large = [];
    private NeLarge[] _neLarge = [];
    private LargeCached[] _largeCached = [];

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(4);
        _large = [.. Enumerable.Range(0, Count).Select(_ => (Large)random.Next(1, Large.Length))];
        _neLarge = [.. _large.Select(static value => (NeLarge)value)];
        _largeCached = [.. _large.Select(static value => (LargeCached)value)];
        Inputs.AssertAgree("ToString", Bcl_ToString(), FancyEnum_ToString(), FancyEnum_ToString_Cached(), NetEscapades_ToString(), EnumsNet_ToString());
        Inputs.AssertAgree("TryFormat", Bcl_TryFormat(), FancyEnum_TryFormat());
    }

    [Benchmark(Baseline = true, OperationsPerInvoke = Count), BenchmarkCategory("ToString")]
    public int Bcl_ToString() { var sum = 0; foreach (var value in _large) { sum += value.ToString().Length; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("ToString")]
    public int FancyEnum_ToString() { var sum = 0; foreach (var value in _large) { sum += value.ToStringFancy().Length; } return sum; }
    /// <summary>With the opt-in EnableToStringFancyCache, whose one-time array the Allocated column doesn't count.</summary>
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("ToString")]
    public int FancyEnum_ToString_Cached() { var sum = 0; foreach (var value in _largeCached) { sum += value.ToStringFancy().Length; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("ToString")]
    public int NetEscapades_ToString() { var sum = 0; foreach (var value in _neLarge) { sum += value.ToStringFast().Length; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("ToString")]
    public int EnumsNet_ToString() { var sum = 0; foreach (var value in _large) { sum += value.AsString().Length; } return sum; }

    [Benchmark(Baseline = true, OperationsPerInvoke = Count), BenchmarkCategory("TryFormat")]
    public int Bcl_TryFormat() { var sum = 0; foreach (var value in _large) { sum += Enum.TryFormat(value, _buffer, out var written) ? written : -1; } return sum; }
    [Benchmark(OperationsPerInvoke = Count), BenchmarkCategory("TryFormat")]
    public int FancyEnum_TryFormat() { var sum = 0; foreach (var value in _large) { sum += value.TryFormat(_buffer, out var written) ? written : -1; } return sum; }
}

/// <summary>
/// Listing the flags set on a value, for a shuffled mix of 16,384 combinations of 8 flags. The BCL has nothing for this, so
/// Enums.NET is the baseline.
/// </summary>
[Config(typeof(BenchmarkConfig))]
public class ListFlagsBenchmarks
{
    private const int Count = 16_384;
    private Permissions[] _values = [];

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(5);
        _values = [.. Enumerable.Range(0, Count).Select(_ => (Permissions)random.Next(256))];
        Inputs.AssertAgree("ListFlags", EnumsNet(), FancyEnum());
    }

    // Each returns the sum of the flags it listed.
    [Benchmark(Baseline = true, OperationsPerInvoke = Count)]
    public int EnumsNet() { var sum = 0; foreach (var value in _values) { foreach (var flag in value.GetFlags()) { sum += (int)flag; } } return sum; }
    [Benchmark(OperationsPerInvoke = Count)]
    public int FancyEnum()
    {
        var sum = 0;
        foreach (var value in _values)
        {
            value.ListFlagMembers(out var flags, out var length);
            for (var index = 0; index < length; index++) { sum += (int)flags[index]; }
        }
        return sum;
    }
}
