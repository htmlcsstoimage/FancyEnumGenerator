using System.Globalization;

namespace FancyEnumGenerator.Tests;

/// <summary>
/// Compiles and runs the numeric checks (<c>IsUnknown</c>, <c>FromUnderlying</c>, <c>FromUnderlyingNonUnknown</c>) of enums with gaps
/// in their values, against <c>Enum.IsDefined</c>: on every underlying type, at the ends of its range, and at every number
/// around the declared ones.
/// </summary>
public class NumericExecutionTests
{
    public static TheoryData<string, string, string> Shapes => new()
    {
        // Underlying type, declared values, and how the check should be written: a constant, a table, a pattern or a range.
        { "int", "3 10 17 24 31 38 45 52 59 66", "constant" },
        { "int", "100 101 102 103 200 201 202 204 206 226 300 301 304 400 401 403 404 409 418 429 451 500 502 503 511", "table" },
        { "int", "-300 -200 -7 -1 1 5 90 200", "table" },
        { "int", "-2147483648 -2147483646 -2147483640 -2147483600", "constant" },
        { "int", "2147483400 2147483600 2147483640 2147483645 2147483647", "table" },
        { "int", "-2147483648 5 9 2147483647", "pattern" },
        { "int", "5 7 9", "pattern" },
        { "int", "1 1000 2000 3000 4000", "pattern" },
        { "int", "100 101 102 103 104", "range" },
        { "int", "1 3 5 64", "constant" },    // spans exactly 64
        { "int", "1 3 5 65", "table" },       // and one more
        { "int", "1 3 5 256", "table" },      // 64 a member, the most a bitmap may span
        { "int", "1 3 5 257", "pattern" },
        { "sbyte", "-128 -100 -50 -1 1 60 127", "table" },
        { "byte", "1 2 9 40 80 200 255", "table" },
        { "short", "-32768 -32760 -32750 -32700", "table" },
        { "ushort", "65400 65420 65500 65535", "table" },
        { "uint", "4294967200 4294967210 4294967290 4294967295", "table" },
        { "uint", "1 2 4 4294967295", "pattern" },
        { "long", "-9223372036854775808 -9223372036854775800 -9223372036854775790 -9223372036854775700", "table" },
        { "long", "9223372036854775700 9223372036854775750 9223372036854775800 9223372036854775807", "table" },
        { "long", "-40 -3 2 9", "constant" },
        { "long", "4294967290 4294967295 4294967297 4294967310", "constant" },
        { "ulong", "18446744073709551500 18446744073709551550 18446744073709551600 18446744073709551615", "table" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void ChecksMatchEnumIsDefined(string type, string values, string expectedForm)
    {
        var numbers = values.Split(' ').Select(static value => decimal.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        // Every number near a declared one, the ends of the type's range, and numbers that are only equal if truncated to 32 or 8 bits.
        var (lowest, highest) = type switch
        {
            "sbyte" => (sbyte.MinValue, sbyte.MaxValue), "byte" => (byte.MinValue, byte.MaxValue), "short" => (short.MinValue, short.MaxValue), "ushort" => (ushort.MinValue, ushort.MaxValue),
            "int" => (int.MinValue, int.MaxValue), "uint" => (uint.MinValue, uint.MaxValue), "long" => (long.MinValue, long.MaxValue), _ => ((decimal)ulong.MinValue, (decimal)ulong.MaxValue)
        };
        var inputs = numbers.SelectMany(static number => Enumerable.Range(-300, 601).Select(delta => number + delta).Concat([number + 4294967296m, number - 4294967296m, number + 256 * 7]))
            .Concat([0, 1, lowest, lowest + 1, highest, highest - 1])
            .Where(number => number >= lowest && number <= highest).Distinct();
        static string Literal(decimal number) => number switch { long.MinValue => "long.MinValue", int.MinValue => "int.MinValue", _ => number.ToString(CultureInfo.InvariantCulture) };
        var members = string.Join(", ", numbers.Select(static (number, index) => $"M{index} = {Literal(number)}"));
        var source = $$"""
            using FancyEnumGenerator.Attributes;
            [FancyEnum(AllowNonContiguous = true)] public enum E : {{type}} { Unknown = 0, {{members}} }
            [FancyEnum(AllowNonContiguous = true, AllowNoUnknown = true)] public enum F : {{type}} { {{members}} }
            public static class Probe
            {
                public static string Run()
                {
                    foreach (var number in new {{type}}[] { {{string.Join(", ", inputs.Select(Literal))}} })
                    {
                        var declared = System.Enum.IsDefined((E)number);
                        if (((E)number).IsUnknown != (!declared || number == 0)) return $"IsUnknown {number}";
                        if (E.FromUnderlying(number) != (declared ? (E)number : E.Unknown)) return $"FromUnderlying {number}";
                        if (E.FromUnderlyingNonUnknown(number) != (declared && number != 0 ? (E)number : E.FirstNonUnknown)) return $"FromUnderlyingNonUnknown {number}";
                        declared = System.Enum.IsDefined((F)number);
                        if (F.FromUnderlying(number) != (declared ? (F)number : default)) return $"FromUnderlying without Unknown {number}";
                        if (F.FromUnderlyingNonUnknown(number) != (declared ? (F)number : F.FirstNonUnknown)) return $"FromUnderlyingNonUnknown without Unknown {number}";
                    }
                    return "ok";
                }
            }
            """;
        var run = GeneratorHarness.Run(source);
        run.AssertNoGeneratorDiagnostics();
        run.AssertCompilesCleanly();
        var generated = run.GeneratedSource("E.FancyEnum.g.cs");
        var form = generated.Contains("FancyDeclaredBits") ? "table" : generated.Contains("UL >> (int)offset") ? "constant" : generated.Contains("FancyIsDeclared") ? "pattern" : "range";
        Assert.Equal(expectedForm, form);
        Assert.Equal("ok", run.ExecuteProbe());
    }
}
