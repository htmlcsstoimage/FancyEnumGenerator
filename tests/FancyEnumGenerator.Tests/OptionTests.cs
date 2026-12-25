namespace FancyEnumGenerator.Tests;

/// <summary>
/// Option precedence: explicit per-enum attribute, then <c>[assembly: FancyEnumDefaults]</c>, then MSBuild
/// <c>FancyEnum*</c> properties, then the library default.
/// </summary>
public class OptionTests
{
    private const string Usings = "using FancyEnumGenerator.Attributes;\n";
    private const string NoUnknownEnum = "[FancyEnum] public enum E { A = 0, B = 1 }";

    private static Dictionary<string, string> MsBuild(string name, string value) => new() { [$"FancyEnum{name}"] = value };

    private static bool ReportsMissingUnknown(GeneratorRun run) => run.GeneratorDiagnostics.Any(static diagnostic => diagnostic.Id == "HENUM001");

    [Fact]
    public void LibraryDefaultApplies() =>
        Assert.True(ReportsMissingUnknown(GeneratorHarness.Run(Usings + NoUnknownEnum)));

    [Fact]
    public void MsBuildOverridesLibraryDefault() =>
        Assert.False(ReportsMissingUnknown(GeneratorHarness.Run(Usings + NoUnknownEnum, msbuildProperties: MsBuild("AllowNoUnknown", "true"))));

    [Fact]
    public void MsBuildValuesAreCaseInsensitive() =>
        Assert.False(ReportsMissingUnknown(GeneratorHarness.Run(Usings + NoUnknownEnum, msbuildProperties: MsBuild("AllowNoUnknown", "True"))));

    [Fact]
    public void AssemblyDefaultOverridesMsBuild() =>
        Assert.True(ReportsMissingUnknown(GeneratorHarness.Run(
            Usings + "[assembly: FancyEnumDefaults(AllowNoUnknown = false)]\n" + NoUnknownEnum,
            msbuildProperties: MsBuild("AllowNoUnknown", "true"))));

    [Fact]
    public void ExplicitEnumSettingOverridesAssemblyDefault() =>
        Assert.False(ReportsMissingUnknown(GeneratorHarness.Run(
            Usings + "[assembly: FancyEnumDefaults(AllowNoUnknown = false)]\n[FancyEnum(AllowNoUnknown = true)] public enum E { A = 0, B = 1 }")));

    [Fact]
    public void UnsetAssemblyPropertiesFallThroughToMsBuild() =>
        // The assembly attribute is present but doesn't mention AllowNoUnknown, so MSBuild still decides it.
        Assert.False(ReportsMissingUnknown(GeneratorHarness.Run(
            Usings + "[assembly: FancyEnumDefaults(CreateTryFormat = true)]\n" + NoUnknownEnum,
            msbuildProperties: MsBuild("AllowNoUnknown", "true"))));

    [Fact]
    public void EnumDefaultToStringBehaviorFromMsBuild()
    {
        var run = GeneratorHarness.Run(Usings + "[FancyEnum] public enum E { Unknown, FirstOne }", msbuildProperties: MsBuild("DefaultToStringBehavior", "NameOfLower"));
        Assert.Contains("\"firstone\"", run.GeneratedSource("E.FancyEnum.g.cs"));
    }

    [Fact]
    public void DefaultToStringCustomFieldFromMsBuild()
    {
        var run = GeneratorHarness.Run(
            Usings + """[FancyEnum] public enum E { Unknown, [FancyEnumMember("Code", "first-code")] First }""",
            msbuildProperties: new Dictionary<string, string>
            {
                ["FancyEnumDefaultToStringBehavior"] = "CustomFieldFallback",
                ["FancyEnumDefaultToStringCustomField"] = "Code"
            });
        run.AssertNoGeneratorDiagnostics();
        Assert.Contains("thisEnum.First => \"first-code\"", run.GeneratedSource("E.FancyEnum.g.cs"));
    }

    [Fact]
    public void GenerateParseMethodsFalseDropsAllParsing()
    {
        var run = GeneratorHarness.Run(
            Usings + """[FancyEnum(CreateByteParsing = true), FancyEnumMemberMappingSettings("F", ParseFrom = true)] public enum E { Unknown, [FancyEnumMember("F", "a")] A }""",
            msbuildProperties: MsBuild("GenerateParseMethods", "false"));
        var source = run.GeneratedSource("E.FancyEnum.g.cs");
        Assert.DoesNotContain("TryParseFancy", source);
        Assert.DoesNotContain("ParseOrUnknown", source);
        Assert.DoesNotContain("IsValidPrefixFancy", source);
        Assert.DoesNotContain("TryParseFrom_", source);
        run.AssertCompilesCleanly();
    }

    [Fact]
    public void FieldParsersInheritAssemblyWideCaseSensitivity()
    {
        var run = GeneratorHarness.Run(Usings + """
            [assembly: FancyEnumDefaults(ParseCaseSensitive = false)]
            [FancyEnum, FancyEnumMemberMappingSettings("F", ParseFrom = true), FancyEnumMemberMappingSettings("G", ParseFrom = true, ParseCaseSensitive = true)]
            public enum E { Unknown, [FancyEnumMember("F", "f1"), FancyEnumMember("G", "g1")] A, [FancyEnumMember("F", "f2"), FancyEnumMember("G", "g2")] B }
            """);
        var source = run.GeneratedSource("E.FancyEnum.g.cs");
        Assert.Contains("thisEnum.TryParseFrom_F(input, true, out result)", source); // default overload ignores case
        Assert.Contains("thisEnum.TryParseFrom_G(input, false, out result)", source);
    }

    [Fact]
    public void IsValidPrefixIsOptInAndIndependentOfByteParsing()
    {
        var byteParsingOnly = GeneratorHarness.Run(Usings + "[FancyEnum(CreateByteParsing = true)] public enum E { Unknown, A, B }");
        Assert.DoesNotContain("IsValidPrefixFancy", byteParsingOnly.GeneratedSource("E.FancyEnum.g.cs"));

        var prefixOnly = GeneratorHarness.Run(Usings + "[FancyEnum(CreateIsValidPrefix = true)] public enum E { Unknown, A, B }");
        var source = prefixOnly.GeneratedSource("E.FancyEnum.g.cs");
        Assert.Contains("IsValidPrefixFancy", source);
        Assert.DoesNotContain("TryParseFancy(ByteSpan", source);
        prefixOnly.AssertCompilesCleanly();
    }

    [Fact]
    public void IsValidPrefixFromMsBuild()
    {
        var run = GeneratorHarness.Run(Usings + "[FancyEnum] public enum E { Unknown, A, B }", msbuildProperties: MsBuild("CreateIsValidPrefix", "true"));
        Assert.Contains("IsValidPrefixFancy", run.GeneratedSource("E.FancyEnum.g.cs"));
    }

    private const string ManySameLength = "public enum E { Unknown, Name01, Name02, Name03, Name04, Name05, Name06, Name07, Name08, Name09, Name10, Name11, Name12, Name13, Name14, Name15, Name16, Name17, Name18, Name19, Name20 }";

    [Fact]
    public void HashedParsingIsOnByDefaultAndDeterministic()
    {
        var first = GeneratorHarness.Run(Usings + "[FancyEnum(CreateByteParsing = true)] " + ManySameLength).GeneratedSource("E.FancyEnum.g.cs");
        var second = GeneratorHarness.Run(Usings + "[FancyEnum(CreateByteParsing = true)] " + ManySameLength).GeneratedSource("E.FancyEnum.g.cs");
        Assert.Contains("// Hashed:", first);
        Assert.Equal(first, second);

        // Few names per length: the binary search, even with hashing on.
        var few = GeneratorHarness.Run(Usings + "[FancyEnum] public enum E { Unknown, Alpha, Bravo, Delta, Gamma, Kappa }");
        Assert.DoesNotContain("// Hashed:", few.GeneratedSource("E.FancyEnum.g.cs"));
    }

    private const string TableNames = "public enum E { Unknown, FirstName, SecondName, ThirdName, FourthName, FifthName, SixthName, SeventhName, EighthName }";

    /// <summary>The lookup table needs .NET 10+ and at least 8 names of 8 to 16 characters, and <c>NoHashedParsing</c> turns it off too.</summary>
    [Fact]
    public void TableParsingOnlyWhereItAppliesAndDeterministic()
    {
        static string Generate(string source, TargetProfile profile = TargetProfile.Net10) =>
            GeneratorHarness.Run(Usings + source, profile).GeneratedSource("E.FancyEnum.g.cs");

        var table = Generate("[FancyEnum(CreateByteParsing = true)] " + TableNames);
        Assert.Contains("class TryParseFancyTable", table);
        Assert.Equal(table, Generate("[FancyEnum(CreateByteParsing = true)] " + TableNames));

        Assert.DoesNotContain("FindSlot", Generate("[FancyEnum(NoHashedParsing = true)] " + TableNames));
        Assert.DoesNotContain("FindSlot", Generate("[FancyEnum] " + TableNames.Replace(", EighthName", "")));
        Assert.DoesNotContain("FindSlot", Generate("[FancyEnum] " + TableNames, TargetProfile.Net9));
    }

    /// <summary>
    /// A field's generated members can have the name a private helper would normally get. The helper takes another name; the
    /// field keeps its own.
    /// </summary>
    [Theory]
    [InlineData("CodeTable")]
    [InlineData("CodeCaseSensitive")]
    [InlineData("CodeCaseInsensitive")]
    [InlineData("Code__Exact3")]
    [InlineData("FancyIsDeclared")]
    [InlineData("FancyDeclaredBits")]
    [InlineData("TryParseFancyTable")]
    [InlineData("ToStringFancyCache")]
    [InlineData("CodeCache")]
    [InlineData("TryParseFancyCaseSensitive")]
    public void PrivateHelpersNeverTakeAFieldsName(string field)
    {
        // Enough codes for a table and for one method per length (over 256 outside the table), and gaps too wide for a
        // single 64-bit bitmap.
        var members = string.Join(", ", Enumerable.Range(1, 300).Select(index => $"[FancyEnumMember(\"Code\", \"{(index <= 20 ? $"LongCode{index:00}" : $"{index}")}\"), FancyEnumMember(\"{field}\", \"other{index}\")] Member{index} = {index * 3}"));
        var run = GeneratorHarness.Run($$"""
            {{Usings}}
            [FancyEnum(AllowNonContiguous = true, CreateByteParsing = true, EnableToStringFancyCache = true)]
            [FancyEnumMemberMappingSettings("Code", ParseFrom = true, EnableStaticLookupCache = true)]
            [FancyEnumMemberMappingSettings("{{field}}", ParseFrom = true)]
            public enum E { Unknown, {{members}} }
            public static class Probe
            {
                public static string Run() =>
                    $"{E.TryParseFrom_Code("LongCode07", out var a)} {a} {E.TryParseFrom_Code("250", out var b)} {b} {E.TryParseFrom_{{field}}("other9", out var c)} {c} {c.{{field}}} {E.FromUnderlying(10)} {((E)12).IsUnknown}";
            }
            """);
        run.AssertNoGeneratorDiagnostics();
        run.AssertCompilesCleanly();
        Assert.Equal("True Member7 True Member250 True Member9 other9 Unknown False", run.ExecuteProbe());
    }

    [Fact]
    public void NoHashedParsingFromAttributeAssemblyAndMsBuild()
    {
        var attribute = GeneratorHarness.Run(Usings + "[FancyEnum(NoHashedParsing = true, CreateByteParsing = true)] " + ManySameLength);
        Assert.DoesNotContain("// Hashed:", attribute.GeneratedSource("E.FancyEnum.g.cs"));
        attribute.AssertCompilesCleanly();

        var assembly = GeneratorHarness.Run(Usings + "[assembly: FancyEnumDefaults(NoHashedParsing = true)]\n[FancyEnum] " + ManySameLength);
        Assert.DoesNotContain("// Hashed:", assembly.GeneratedSource("E.FancyEnum.g.cs"));

        var msBuild = GeneratorHarness.Run(Usings + "[FancyEnum] " + ManySameLength, msbuildProperties: MsBuild("NoHashedParsing", "true"));
        Assert.DoesNotContain("// Hashed:", msBuild.GeneratedSource("E.FancyEnum.g.cs"));

        var overridden = GeneratorHarness.Run(Usings + "[FancyEnum(NoHashedParsing = false)] " + ManySameLength, msbuildProperties: MsBuild("NoHashedParsing", "true"));
        Assert.Contains("// Hashed:", overridden.GeneratedSource("E.FancyEnum.g.cs"));
    }

    [Theory]
    [InlineData(null, "E.FancyEnum.g.cs")]
    [InlineData("true", "E.FancyEnum.g.cs")]
    [InlineData("false", "E.FancyEnum.cs")]
    public void GeneratedFileSuffix(string? useGeneratedFileSuffix, string expectedHintName)
    {
        var run = GeneratorHarness.Run(
            Usings + "[FancyEnum] public enum E { Unknown, A }",
            msbuildProperties: useGeneratedFileSuffix is null ? null : MsBuild("UseGeneratedFileSuffix", useGeneratedFileSuffix));
        Assert.Contains(expectedHintName, run.HintNames);
    }
}
