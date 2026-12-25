using System.Globalization;

namespace FancyEnumGenerator.Tests;

/// <summary>
/// Compiles and runs <c>TryFormat</c>, <c>TryFormat_{Field}</c> and <c>ListFlagMembers</c>, on every underlying type and each target's
/// version of the code, against <c>ToStringFancy()</c>, the field's property and a plain loop over the bits.
/// </summary>
public class FormatExecutionTests
{
    private static string Literal(decimal number) => number switch { long.MinValue => "long.MinValue", int.MinValue => "int.MinValue", _ => number.ToString(CultureInfo.InvariantCulture) };

    public static TheoryData<string, string, string, string> Shapes => new()
    {
        // Underlying type, declared values other than 0, how long each string is, and how TryFormat should look it up:
        // a table for one group of values or for several, or not at all.
        { "int", "1 2 3 4 5", "short", "one" },
        { "int", "1 2 3 4 5", "empty", "one" },
        { "int", "1 2 3 4 5", "long", "one" },        // past 255 characters in all, so 2-byte offsets
        { "int", "1 2 3 4 5", "huge", "none" },       // past 65,535
        { "int", "1 2", "short", "none" },
        { "int", "2 5 6 9 20 31", "short", "one" },
        { "int", "2 5 6 9 20 55", "short", "one" },   // 8 numbers a member, the most one group may span
        { "int", "2 5 6 9 20 56", "short", "several" },
        { "int", "1 2 1000 1001 1005 1013 1022 50000", "short", "several" },
        { "int", "1 100 200 300 400 500 600 700", "short", "several" },  // 8 groups, the most there may be
        { "int", "1 100 200 300 400 500 600 700 800", "short", "none" },
        { "int", "-2147483648 -2147483647 -5 7 2147483647", "short", "several" },
        { "sbyte", "-128 -127 60 127", "short", "several" },
        { "byte", "1 100 101 255", "short", "several" },
        { "short", "-32768 -5 5 32767", "short", "several" },
        { "ushort", "1 2 60000 65535", "short", "several" },
        { "uint", "1 2 3000000000 4294967295", "long", "several" },
        { "long", "-9223372036854775808 -5 4294967296 9223372036854775807", "short", "several" },
        { "ulong", "1 4294967296 4294967297 18446744073709551615", "short", "several" },
        { "int", "-9 -8 -3 4", "short", "one" },
        { "int", "10 20 30 40 50", "short", "one" },             // an even step apart
        { "int", "-3000 -2000 1000 7000 9000", "long", "one" },
        { "byte", "50 100 150 200 250", "short", "one" },
        { "ulong", "4000000000000000000 8000000000000000000 12000000000000000000 16000000000000000000", "short", "one" },
        { "sbyte", "-5 -4 -3 3", "short", "one" },
        { "byte", "1 2 9 20 30", "long", "one" },
        { "short", "-5 -4 -3 3", "short", "one" },
        { "ushort", "1 2 3 4", "short", "one" },
        { "uint", "1 2 3 4", "short", "one" },
        { "long", "-5 -4 -3 3", "short", "one" },
        { "ulong", "1 2 3 4", "short", "one" },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void TryFormatMatchesToString(string type, string values, string textLength, string lookup)
    {
        var numbers = values.Split(' ').Select(static value => decimal.Parse(value, CultureInfo.InvariantCulture)).Append(0).Order().ToArray();
        string Text(int index) => textLength switch
        {
            "empty" => index % 2 == 0 ? "" : $"é\"\\{{{index}",
            "long" => new string((char)('a' + index), 60 + index),
            "huge" => new string((char)('a' + index), 20_000),
            _ => new string((char)('a' + index), index + 1)
        };
        var members = string.Join(", ", numbers.Select((number, index) => $"[FancyEnumMember(\"Code\", {Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(Text(index), quote: true)})] M{index} = {Literal(number)}"));
        var isSigned = type is "sbyte" or "short" or "int" or "long";
        var (lowest, highest) = type switch
        {
            "sbyte" => (sbyte.MinValue, sbyte.MaxValue), "byte" => (byte.MinValue, byte.MaxValue), "short" => (short.MinValue, short.MaxValue), "ushort" => (ushort.MinValue, ushort.MaxValue),
            "int" => (int.MinValue, int.MaxValue), "uint" => (uint.MinValue, uint.MaxValue), "long" => (long.MinValue, long.MaxValue), _ => ((decimal)ulong.MinValue, (decimal)ulong.MaxValue)
        };
        var inputs = Enumerable.Range(0, 128).Select(static number => (decimal)number).Concat(isSigned ? Enumerable.Range(1, 128).Select(static number => -(decimal)number) : []).Concat(type is "long" or "ulong" ? [4294967296m, 4294967297m] : [])
            .Concat(numbers.SelectMany(static number => Enumerable.Range(-12, 25).Select(delta => number + delta))).Append(lowest).Append(highest).Where(number => number >= lowest && number <= highest).Distinct();
        var source = $$"""
            using FancyEnumGenerator.Attributes;
            [assembly: FancyEnumDefaults(GenerateParseMethods = false)]
            // One that lets undeclared values through as "", one that gives them a string, and one that throws.
            [FancyEnum(AllowNonContiguous = true, AllowNoUnknown = true, CreateTryFormat = true, DefaultToStringBehavior = FancyEnumDefaultToStringBehavior.CustomFieldRequired, DefaultToStringCustomField = "Code")]
            [FancyEnumMemberMappingSettings("Code", CreateTryFormat = true, NotMatched = "\"none\"")]
            public enum E : {{type}} { {{members}} }
            [FancyEnum(AllowNonContiguous = true, AllowNoUnknown = true)]
            [FancyEnumMemberMappingSettings("Code", CreateTryFormat = true, ThrowOnNotMatched = true)]
            public enum F : {{type}} { {{members}} }
            public static class Probe
            {
                private delegate bool Format(System.Span<char> destination, out int charsWritten);

                public static string Run()
                {
                    foreach (var number in new {{type}}[] { {{string.Join(", ", inputs.Select(Literal))}} })
                    {
                        var e = (E)number;
                        if (Check(e.ToStringFancy(), (System.Span<char> destination, out int written) => e.TryFormat(destination, out written)) is { } main) return $"{number}: {main}";
                        if (Check(e.Code, (System.Span<char> destination, out int written) => e.TryFormat_Code(destination, out written)) is { } field) return $"{number} field: {field}";
                        var f = (F)number;
                        string? code = null;
                        try { code = f.Code; } catch (System.ArgumentOutOfRangeException) { }
                        try
                        {
                            if (Check(code!, (System.Span<char> destination, out int written) => f.TryFormat_Code(destination, out written)) is { } throwing) return $"{number} throwing: {throwing}";
                            if (code is null) return $"{number} didn't throw";
                        }
                        catch (System.ArgumentOutOfRangeException) when (code is null) { }
                    }
                    return "ok";
                }

                private static string? Check(string expected, Format format)
                {
                    var buffer = new char[(expected?.Length ?? 0) + 3];
                    if (!format(buffer, out var written) || written != expected!.Length || new string(buffer, 0, written) != expected || buffer[written] != 0) return $"{written} {new string(buffer)}, not {expected}";
                    if (!format(new System.Span<char>(buffer, 0, written), out _)) return "exact fit failed";
                    if (written == 0) return null;
                    buffer = new char[written - 1];
                    if (format(buffer, out written) || written != 0 || System.Array.Exists(buffer, static character => character != 0)) return "too small succeeded, or wrote something";
                    return null;
                }
            }
            """;
        foreach (var (profile, symbols) in new (TargetProfile, string[]?)[] { (TargetProfile.Net10, null), (TargetProfile.Net8, null), (TargetProfile.Net10, GeneratorHarness.NetStandard20Symbols) })
        {
            var run = GeneratorHarness.Run([source], profile, symbols: symbols);
            run.AssertNoGeneratorDiagnostics();
            run.AssertCompilesCleanly();
            // netstandard2.0 has no static data wider than a byte.
            var tryFormat = run.GeneratedSource("E.FancyEnum.g.cs").Split("public bool TryFormat(")[1].Split("/// <summary>")[0];
            var expected = symbols is not null && (textLength == "long" || lookup == "several") ? "none" : lookup;
            Assert.Equal(expected != "none", tryFormat.Contains("> starts = ["));
            Assert.Equal(expected == "several", tryFormat.Contains("var group = "));
            Assert.Equal("ok", run.ExecuteProbe());
        }
    }

    [Theory]
    [InlineData("int", "1 2 4", "")]
    [InlineData("int", "1", "")]
    [InlineData("int", "1 2 4 8 16 32 64 128", "")]
    [InlineData("int", "1 4 16 1024 -2147483648", "4")]
    [InlineData("sbyte", "1 2 4 8 16 32 64 -128", "")]
    [InlineData("byte", "1 2 4 8 16 32 64 128", "128")]
    [InlineData("short", "1 256 16384 -32768", "")]
    [InlineData("ushort", "1 256 16384 32768", "1")]
    [InlineData("uint", "1 65536 2147483648", "")]
    [InlineData("long", "1 2 4294967296 -9223372036854775808", "2")]
    [InlineData("ulong", "1 2 4294967296 9223372036854775808", "")]
    public void ListFlagMembersMatchesTheBits(string type, string values, string excluded)
    {
        var numbers = values.Split(' ').Select(static value => decimal.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        var listed = numbers.Where(number => Literal(number) != excluded).ToArray();
        var members = string.Join(", ", numbers.Select((number, index) => $"{(Literal(number) == excluded ? "[FancyEnumMemberSettings(ExcludeFromValues = true)] " : "")}M{index} = {Literal(number)}"));
        // A composite that is in Values too makes the array longer than the list of flags.
        var composite = numbers.Length > 1 ? ", Both = M0 | M1" : "";
        var source = $$"""
            using FancyEnumGenerator.Attributes;
            #pragma warning disable HENUM010
            [System.Flags, FancyEnum] public enum E : {{type}} { Unknown = 0, {{members}}{{composite}} }
            public static class Probe
            {
                public static string Run()
                {
                    var flags = new E[] { {{string.Join(", ", listed.Select(number => $"(E)({Literal(number)})"))}} };
                    var random = new System.Random(1);
                    for (var round = 0; round < 3000; round++)
                    {
                        // None, all, all plus undeclared bits, each one, and random mixes with and without undeclared bits.
                        E value = round == 1 ? unchecked((E)(-1L)) : round >= 3 && round < 3 + flags.Length ? flags[round - 3] : default;
                        if (round == 2 || round >= 100) foreach (var flag in flags) if (round == 2 || random.Next(2) == 0) value |= flag;
                        if (round % 2 == 1 && round >= 100) value |= unchecked((E)random.NextInt64());
                        var expected = System.Array.FindAll(flags, flag => (value & flag) != 0);
                        value.ListFlagMembers(out var actual, out var length);
                        var span = (System.ReadOnlySpan<E>)actual;
                        if (length != expected.Length || !System.MemoryExtensions.SequenceEqual(span.Slice(0, length), expected)) return $"{value:X}: {string.Join(" ", span.ToArray())} ({length})";
                        foreach (var rest in span.Slice(length)) if (rest != 0) return $"{value:X}: {rest} past the end";
                    }
                    return "ok";
                }
            }
            """;
        foreach (var profile in new[] { TargetProfile.Net10, TargetProfile.Net8 })
        {
            var run = GeneratorHarness.Run([source], profile);
            Assert.All(run.GeneratorDiagnostics, static diagnostic => Assert.Equal("HENUM010", diagnostic.Id));
            run.AssertCompilesCleanly();
            Assert.Equal("ok", run.ExecuteProbe());
        }
    }
}
