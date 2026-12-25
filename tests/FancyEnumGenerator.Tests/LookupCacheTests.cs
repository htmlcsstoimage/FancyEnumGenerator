namespace FancyEnumGenerator.Tests;

/// <summary><c>EnableToStringFancyCache</c> and <c>EnableStaticLookupCache</c>: same results as without them, only where they're asked for, and reported where they can't work.</summary>
public class LookupCacheTests
{
    private const string Usings = "using FancyEnumGenerator.Attributes;\n";

    private static string Source(GeneratorRun run) => run.GeneratedSource("E.FancyEnum.g.cs");

    /// <summary>Runs a cached enum next to an identical one without caches, for every number around the declared ones.</summary>
    [Theory]
    [InlineData("int", "0 1 2 3 4", false)]
    [InlineData("int", "3 4 5 6 7", false)]
    [InlineData("int", "0 2 5 9 30", false)]
    [InlineData("int", "-6 -5 0 2 9", false)]
    [InlineData("sbyte", "-128 -127 -120 -110 -100", false)]
    [InlineData("byte", "251 252 253 254 255", false)]
    [InlineData("ushort", "0 1 2 3 4", false)]
    [InlineData("uint", "4294967291 4294967292 4294967293 4294967294 4294967295", false)]
    [InlineData("long", "-9223372036854775807 -9223372036854775806 -9223372036854775805 -9223372036854775804 -9223372036854775803", false)]
    [InlineData("ulong", "18446744073709551611 18446744073709551612 18446744073709551613 18446744073709551614 18446744073709551615", false)]
    [InlineData("int", "0 1 1000 1001 5000", false)]
    [InlineData("int", "-2147483648 -2147483647 0 9 2147483647", false)]
    [InlineData("sbyte", "-128 -90 0 60 127", false)]
    [InlineData("ushort", "0 1 500 40000 65535", false)]
    [InlineData("uint", "0 1 5000 3000000000 4294967295", false)]
    [InlineData("long", "-9223372036854775807 -5 0 4294967296 9223372036854775807", false)]
    [InlineData("ulong", "0 1 4294967296 4294967297 18446744073709551615", false)]
    [InlineData("int", "0 10 20 30 40", false)]
    [InlineData("int", "-1000 -500 0 1500 3000", false)]
    [InlineData("sbyte", "-120 -60 0 60 120", false)]
    [InlineData("uint", "5 1000000005 2000000005 3000000005 4000000005", false)]
    [InlineData("ulong", "0 4000000000000000000 8000000000000000000 12000000000000000000 16000000000000000000", false)]
    [InlineData("int", "0 1 2 1024 2048", true)]
    [InlineData("int", "0 1 64 4096 4097", true)]
    [InlineData("int", "0 1 1048576 -2147483648 -2147483647", true)]
    [InlineData("sbyte", "0 1 64 -128 -64", true)]
    [InlineData("short", "0 256 4096 -32768 4352", true)]
    [InlineData("ushort", "1 256 4096 32768 33024", true)]
    [InlineData("uint", "0 1 65536 2147483648 65537", true)]
    [InlineData("long", "0 1 65536 1073741824 65537", true)]
    [InlineData("ulong", "0 1 4294967296 9223372036854775808 4294967297", true)]
    [InlineData("int", "0 1 2 4 8", true)]
    [InlineData("byte", "0 1 2 4 7", true)]
    public void CachedMatchesUncached(string type, string values, bool flags)
    {
        var numbers = values.Split(' ');
        var fields = new[]
        {
            """[FancyEnumMember("Name", "zero"), FancyEnumMember<int>("Order", 10), FancyEnumMember<System.Type>("Kind", typeof(string)), FancyEnumMember("All", "a"), Set(Text = "s", Size = 1L)]""",
            """[FancyEnumMember("Name", "on\"e"), FancyEnumMember<int>("Order", 11), FancyEnumMember("All", "b")]""",
            """[FancyEnumMember("Name", null), FancyEnumMember("All", "c"), Set(Size = 3L)]""",
            """[FancyEnumMember<System.Type>("Kind", typeof(int)), FancyEnumMember("All", "d")]""",
            """[FancyEnumMember("Name", "four"), FancyEnumMember("Maybe", "m"), FancyEnumMember("All", "e")]"""
        };
        var members = string.Join(", ", numbers.Select((number, index) => $"{fields[index]} M{index} = {number}"));
        string Declare(string name, bool cached)
        {
            var on = cached ? ", EnableStaticLookupCache = true" : "";
            return $$"""
                {{(flags ? "[System.Flags]" : "")}}
                [FancyEnum(AllowNonContiguous = true, AllowNoUnknown = true, CreateTryFormat = true, DefaultToStringBehavior = FancyEnumDefaultToStringBehavior.CustomFieldFallback, DefaultToStringCustomField = "Maybe"{{(cached ? ", EnableToStringFancyCache = true" : "")}})]
                [FancyEnumMemberMappingSettings("Name", NotDefined = FancyEnumMemberFallbackOption.NameOfUpper, NotMatched = "none", CreateTryFormat = true{{on}})]
                [FancyEnumMemberMappingSettings<int>("Order", NotMatched = -1{{on}})]
                [FancyEnumMemberMappingSettings<System.Type>("Kind"{{on}})]
                [FancyEnumMemberMappingSettings("Maybe", ReturnNullOnNotMatched = true{{on}})]
                {{(cached ? "[FancyEnumMemberMappingSettings<long>(\"Size\", EnableStaticLookupCache = true), FancyEnumMemberMappingSettings<string>(\"Text\", EnableStaticLookupCache = true)]" : "")}}
                [FancyEnumMemberMappingSettings("All", ThrowOnNotMatched = true{{on}})]
                public enum {{name}} : {{type}} { {{members}} }
                """;
        }
        var source = $$"""
            using FancyEnumGenerator.Attributes;
            #pragma warning disable HENUM010
            [assembly: FancyEnumDefaults(GenerateParseMethods = false)]
            [FancyEnumMemberSet] public sealed class SetAttribute : System.Attribute { public string? Text { get; set; } public long Size { get; set; } }
            {{Declare("E", cached: true)}}
            {{Declare("F", cached: false)}}
            public static class Probe
            {
                public static string Run()
                {
                    var numbers = new System.Collections.Generic.HashSet<{{type}}> { 0, 1, {{type}}.MinValue, {{type}}.MaxValue };
                    foreach (var declared in new {{type}}[] { {{string.Join(", ", numbers)}} }) for (var delta = -40; delta <= 40; delta++) numbers.Add(unchecked(({{type}})(declared + ({{type}})delta)));
                    // Combinations of flags, with and without undeclared bits.
                    foreach (var number in System.Linq.Enumerable.ToArray(numbers)) foreach (var declared in new {{type}}[] { {{string.Join(", ", numbers)}} }) numbers.Add(unchecked(({{type}})(number | declared)));
                    foreach (var number in numbers)
                    {
                        var (e, f) = ((E)number, (F)number);
                        var buffer = new char[64];
                        if (!e.TryFormat(buffer, out var length) || new string(buffer, 0, length) != f.ToStringFancy()) return $"{number}: TryFormat wrote {new string(buffer, 0, length)}, not {f.ToStringFancy()}";
                        if (!e.TryFormat_Name(buffer, out length) || new string(buffer, 0, length) != (f.Name ?? "")) return $"{number}: TryFormat_Name wrote {new string(buffer, 0, length)}, not {f.Name}";
                        var actual = Describe(() => (e.ToStringFancy(), e.Name, e.Order, e.Kind, e.Maybe, e.Text, e.Size), () => e.All, (System.Span<char> buffer, out int written) => e.TryFormat(buffer, out written), (System.Span<char> buffer, out int written) => e.TryFormat_Name(buffer, out written));
                        var expected = Describe(() => (f.ToStringFancy(), f.Name, f.Order, f.Kind, f.Maybe, f.Text, f.Size), () => f.All, (System.Span<char> buffer, out int written) => f.TryFormat(buffer, out written), (System.Span<char> buffer, out int written) => f.TryFormat_Name(buffer, out written));
                        if (actual != expected) return $"{number}: {actual}, not {expected}";
                    }
                    return numbers.Count > 80 ? "ok" : "too few numbers";
                }

                private delegate bool Format(System.Span<char> destination, out int written);

                private static string Describe<T>(System.Func<T> values, System.Func<string> all, Format format, Format formatName)
                {
                    string All() { try { return all(); } catch (System.ArgumentOutOfRangeException) { return "threw"; } }
                    string Written(Format method) { var buffer = new char[64]; return method(buffer, out var written) ? new string(buffer, 0, written) : "failed"; }
                    return $"{values()} {All()} {Written(format)} {Written(formatName)}";
                }
            }
            """;
        foreach (var (profile, symbols) in new (TargetProfile, string[]?)[] { (TargetProfile.Net10, null), (TargetProfile.Net8, null), (TargetProfile.Net10, GeneratorHarness.NetStandard20Symbols) })
        {
            var run = GeneratorHarness.Run([source], profile, symbols: symbols);
            // Several groups of values need static data that netstandard2.0 doesn't have, so there some keep the switch, and say so.
            Assert.All(run.GeneratorDiagnostics, diagnostic => Assert.Contains(diagnostic.Id, symbols is null ? ["HENUM010"] : new[] { "HENUM010", "HENUM018" }));
            run.AssertCompilesCleanly();
            if (symbols is null) foreach (var name in new[] { "ToStringFancy", "Name", "Order", "Kind", "Maybe", "Text", "Size", "All" })
            {
                Assert.Contains($"private static class {name}Cache", Source(run));
            }
            Assert.DoesNotContain("Cache", run.GeneratedSource("F.FancyEnum.g.cs"));
            // Flags go by bit, unless there are only a few, spread over so many bits that most of the entries would be empty.
            Assert.Equal(flags && symbols is null && type is not ("uint" or "ulong") && !values.Contains("1048576"), Source(run).Contains("LeadingZeroCount"));
            Assert.Equal("ok", run.ExecuteProbe());
        }
    }

    private const string Plain = "public enum E { Unknown, First, Second, Third }";

    [Fact]
    public void ToStringCacheFromAttributeAssemblyAndMsBuild()
    {
        var msBuild = new Dictionary<string, string> { ["FancyEnumEnableToStringFancyCache"] = "true" };
        Assert.DoesNotContain("Cache", Source(GeneratorHarness.Run(Usings + "[FancyEnum] " + Plain)));
        Assert.Contains("class ToStringFancyCache", Source(GeneratorHarness.Run(Usings + "[FancyEnum(EnableToStringFancyCache = true)] " + Plain)));
        Assert.Contains("class ToStringFancyCache", Source(GeneratorHarness.Run(Usings + "[assembly: FancyEnumDefaults(EnableToStringFancyCache = true)]\n[FancyEnum] " + Plain)));
        Assert.Contains("class ToStringFancyCache", Source(GeneratorHarness.Run(Usings + "[FancyEnum] " + Plain, msbuildProperties: msBuild)));
        Assert.DoesNotContain("Cache", Source(GeneratorHarness.Run(Usings + "[FancyEnum(EnableToStringFancyCache = false)] " + Plain, msbuildProperties: msBuild)));
    }

    /// <summary>Asking for ToString's cache leaves fields alone, and the other way round. A project can only turn on ToString's.</summary>
    [Fact]
    public void EachCacheIsSeparate()
    {
        const string withField = "public enum E { Unknown, [FancyEnumMember(\"Label\", \"a\")] First, Second }";
        var toString = Source(GeneratorHarness.Run(Usings + "[FancyEnum(EnableToStringFancyCache = true)] " + withField));
        Assert.Contains("class ToStringFancyCache", toString);
        Assert.DoesNotContain("LabelCache", toString);
        var field = Source(GeneratorHarness.Run(Usings + "[FancyEnum, FancyEnumMemberMappingSettings(\"Label\", EnableStaticLookupCache = true)] " + withField, msbuildProperties: new Dictionary<string, string> { ["FancyEnumEnableStaticLookupCache"] = "true" }));
        Assert.Contains("class LabelCache", field);
        Assert.DoesNotContain("ToStringFancyCache", field);
        Assert.DoesNotContain("Cache", Source(GeneratorHarness.Run(Usings + "[FancyEnum] " + withField, msbuildProperties: new Dictionary<string, string> { ["FancyEnumEnableStaticLookupCache"] = "true" })));
    }

    /// <summary>From a member set's own settings, unless the enum has settings of its own for that field.</summary>
    [Fact]
    public void FieldCacheFromMemberSet()
    {
        const string set = "[FancyEnumMemberSet] public sealed class SetAttribute : System.Attribute { [FancyEnumMemberSetItem(EnableStaticLookupCache = true)] public string? Label { get; set; } }\n";
        const string members = "public enum E { Unknown, [Set(Label = \"a\")] First, Second }";
        var run = GeneratorHarness.Run(Usings + set + "[FancyEnum] " + members);
        run.AssertCompilesCleanly();
        Assert.Contains("class LabelCache", Source(run));
        Assert.DoesNotContain("Cache", Source(GeneratorHarness.Run(Usings + set + "[FancyEnum, FancyEnumMemberMappingSettings<string>(\"Label\")] " + members)));
    }

    [Theory]
    [InlineData("""[FancyEnum(AllowNonContiguous = true, EnableToStringFancyCache = true)] public enum E { Unknown, A = 101, B = 203, C = 307, D = 409, F = 511, G = 613, H = 719, I = 821 }""", "more than 8 groups")]
    [InlineData("""[FancyEnum(AllowNonContiguous = true), FancyEnumMemberMappingSettings("F", EnableStaticLookupCache = true)] public enum E { Unknown, [FancyEnumMember("F", "a")] A = 101, B = 203, C = 307, D = 409, G = 511, H = 613, I = 719, J = 821 }""", "more than 8 groups")]
    [InlineData("""[FancyEnum(AllowNonContiguous = true), FancyEnumMemberMappingSettings("F", NotDefined = FancyEnumMemberFallbackOption.NameOf, ThrowOnNotMatched = true, EnableStaticLookupCache = true)] public enum E { Unknown, A = 2, B = 4, C = 6, D = 8, F = 10, G = 12, H = 14, I = 17 }""", "more than 8 groups")]
    [InlineData("""[FancyEnum, FancyEnumMemberMappingSettings("F", ThrowOnNotMatched = true, EnableStaticLookupCache = true)] public enum E { Unknown, [FancyEnumMember("F", "a")] A = 1 }""", "has no value")]
    [InlineData("""public static class S { public static string V() => ""; } [FancyEnum, FancyEnumMemberMappingSettings("F", EnableStaticLookupCache = true)] public enum E { Unknown, [FancyEnumMember<string>("F", StaticMethodName = "V", StaticMethodSource = typeof(S))] A = 1 }""", "computed at runtime")]
    public void UnavailableCacheWarnsAndKeepsTheSwitch(string source, string reason)
    {
        var run = GeneratorHarness.Run(Usings + source);
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("HENUM018", diagnostic.Id);
        Assert.Contains(reason, diagnostic.GetMessage());
        Assert.Equal("Source0.cs", diagnostic.Location.GetLineSpan().Path);
        run.AssertCompilesCleanly();
        Assert.DoesNotContain("Cache", Source(run));
    }

    /// <summary>TryFormat promises not to allocate, so it can't read a cache, which the first use creates: not for a few members, an undeclared value or a combination of flags.</summary>
    [Theory]
    [InlineData("Unknown, A, B", false)]
    [InlineData("Unknown, A, B, C, D", false)]
    [InlineData("Unknown, A = 101, B = 203, C = 307, D = 409", false)]
    [InlineData("Unknown = 0, A = 1", true)]
    [InlineData("Unknown = 0, A = 1, B = 2, C = 4, D = 8, All = 15", true)]
    [InlineData("Unknown = 0, A = 1, B = 1024, C = 65536, D = 1048576, Both = 3", true)]
    public void TryFormatNeverReadsACache(string members, bool flags)
    {
        foreach (var fallback in new[] { "", ", NotMatched = \"none\"", ", ThrowOnNotMatched = true", ", ReturnNullOnNotMatched = true" })
        {
            var source = $$"""
                {{Usings}}
                #pragma warning disable HENUM010
                {{(flags ? "[System.Flags] " : "")}}[FancyEnum(AllowNonContiguous = true, EnableToStringFancyCache = true, CreateTryFormat = true), FancyEnumMemberMappingSettings("Label", NotDefined = FancyEnumMemberFallbackOption.NameOfLower, EnableStaticLookupCache = true, CreateTryFormat = true{{fallback}})]
                public enum E { {{members}} }
                public static class Probe
                {
                    public static string Run()
                    {
                        var buffer = new char[100];
                        for (var number = -3; number < 2100; number++)
                        {
                            var value = (E)number;
                            if (!value.TryFormat(buffer, out var length) || new string(buffer, 0, length) != value.ToStringFancy()) return $"{number}: {new string(buffer, 0, length)}, not {value.ToStringFancy()}";
                            string? label = null, written = null;
                            try { label = value.Label ?? ""; } catch (System.ArgumentOutOfRangeException) { }
                            try { written = value.TryFormat_Label(buffer, out length) ? new string(buffer, 0, length) : "failed"; } catch (System.ArgumentOutOfRangeException) { }
                            if (label != written) return $"{number}: label {written}, not {label}";
                        }
                        return "ok";
                    }
                }
                """;
            foreach (var symbols in new[] { null, GeneratorHarness.NetStandard20Symbols })
            {
                var run = GeneratorHarness.Run([source], symbols: symbols);
                run.AssertCompilesCleanly();
                Assert.True(symbols is not null || Source(run).Contains("class ToStringFancyCache"));
                foreach (var body in Source(run).Split("public bool TryFormat").Skip(1).Select(static rest => rest.Split("/// <summary>")[0]))
                {
                    // Where there's no cache, they're a plain switch.
                    Assert.False(body.Contains("ToStringFancy") && Source(run).Contains("class ToStringFancyCache"), body);
                    Assert.False(body.Contains("value.Label") && Source(run).Contains("class LabelCache"), body);
                }
                Assert.Equal("ok", run.ExecuteProbe());
            }
        }
    }

    /// <summary>A null NotMatched makes the property nullable, cached or not: only its type says so, as there's no ReturnNullOnNotMatched.</summary>
    [Theory]
    [InlineData("string", "\"a\"", "")]
    [InlineData("string", "\"a\"", ", EnableStaticLookupCache = true")]
    [InlineData("string", "\"a\"", ", EnableStaticLookupCache = true, CreateTryFormat = true, IncludeUtf8Value = true, ParseFrom = true")]
    [InlineData("System.Type", "typeof(int)", "")]
    [InlineData("System.Type", "typeof(int)", ", EnableStaticLookupCache = true")]
    public void NullNotMatchedIsNullable(string type, string value, string options)
    {
        var run = GeneratorHarness.Run($"{Usings}[FancyEnum, FancyEnumMemberMappingSettings<{type}>(\"F\", NotMatched = null{options})] public enum E {{ Unknown, [FancyEnumMember<{type}>(\"F\", {value})] A, B }}\npublic static class Probe {{ public static string Run() => E.B.F is null && ((E)9).F is null && E.A.F is not null ? \"ok\" : \"not null\"; }}");
        run.AssertNoGeneratorDiagnostics();
        run.AssertCompilesCleanly();
        Assert.Equal("ok", run.ExecuteProbe());
    }

    /// <summary>A member set can be in another assembly, and the problem is the enum's values, so that's where it points.</summary>
    [Fact]
    public void WarningFromAMemberSetPointsAtTheEnum()
    {
        var run = GeneratorHarness.Run(Usings + """
            [FancyEnumMemberSet] public sealed class SetAttribute : System.Attribute { [FancyEnumMemberSetItem(EnableStaticLookupCache = true, ThrowOnNotMatched = true)] public string? Label { get; set; } }
            [FancyEnum]
            public enum E { Unknown, [Set(Label = "a")] A }
            """);
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("HENUM018", diagnostic.Id);
        Assert.Equal(("Source0.cs", 3), (diagnostic.Location.GetLineSpan().Path, diagnostic.Location.GetLineSpan().StartLinePosition.Line));
    }

    /// <summary>A project-wide setting isn't about any one enum, so an enum it can't apply to is left alone quietly.</summary>
    [Fact]
    public void ProjectWideCacheNeverWarns() =>
        GeneratorHarness.Run(Usings + "[assembly: FancyEnumDefaults(EnableToStringFancyCache = true)]\n[FancyEnum(AllowNonContiguous = true)] public enum E { Unknown, A = 101, B = 203, C = 307, D = 409, F = 511, G = 613, H = 719, I = 821 }").AssertNoGeneratorDiagnostics();
}
