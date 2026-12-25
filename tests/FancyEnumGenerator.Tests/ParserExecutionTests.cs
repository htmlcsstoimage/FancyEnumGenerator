using Microsoft.CodeAnalysis.CSharp;

namespace FancyEnumGenerator.Tests;

/// <summary>
/// Compiles the generated parsers and runs them, for each target's version of the code, not just the one this runtime would
/// normally get. Overflow checks are on, as a consumer's <c>CheckForOverflowUnderflow</c> would have them: the
/// parsers' arithmetic relies on wrapping.
/// </summary>
public class ParserExecutionTests
{
    // Every length from 1 to 26, 8 or more per length in places, with runs of one letter (whose windows are identical at
    // every length), names differing only at one end, and non-ASCII names both inside and outside the table's 8 to 16.
    private static readonly string[] Names =
    [
        "Unknown", "A", "Bc", "Def", "Ghij", "Klmno", "Pqrstu", "Vwxyzab",
        .. Enumerable.Range(7, 20).Select(static length => new string('Q', length)),
        .. Enumerable.Range(1, 12).Select(static number => $"Id{number:00}"),
        .. Enumerable.Range(1, 12).Select(static number => $"Section{number:00}"),
        .. Enumerable.Range(1, 12).Select(static number => $"Part{number:00}OfTheSet"),
        .. Enumerable.Range(1, 12).Select(static number => $"ALongerSharedPrefix{number:00}"),
        "AbcdEfgh", "EfghAbcd", "Überraschung", "Señor", "CaféAuLaitAndCroissants", "Name_With_Under", "Zz9_Zz9_Z"
    ];

    // Strings that repeat every one or two characters, one length of each: at other lengths their first and last 8 characters
    // are the same, so only the length tells them apart.
    private static readonly string[] Repeating =
    [
        .. Enumerable.Range(0, 26).Select(static index => Repeat($"{(char)('A' + index)}", 8 + index % 9)),
        .. Enumerable.Range(0, 60).Select(static index => Repeat($"{(char)('A' + index % 26)}{(char)('0' + index % 10)}", 8 + index % 9))
    ];

    // Strings an enum member can't be named, with every punctuation character: '[' and '{' differ by the same bit as 'K' and 'k'.
    private static readonly string[] Punctuated =
        [.. Enumerable.Range(' ', 95).Where(static character => !char.IsAsciiLetterOrDigit((char)character)).SelectMany(static character => new[] { $"code{(char)character}{character}", $"{(char)character}longer-code-{character}", $"{character}-a-code-past-the-table{(char)character}" })];

    private static string Repeat(string unit, int length) => string.Concat(Enumerable.Repeat(unit, length))[..length];

    private const string Probe = """
        public static class Probe
        {
            public static string Run() =>
                Check(System.Enum.GetValues<E>(), static value => value.ToString(), static (string input, bool ignoreCase, out E value) => E.TryParseFancy(input, ignoreCase, out value), static (byte[] input, bool ignoreCase, out E value) => E.TryParseFancy(input, ignoreCase, out value))
                ?? Check(System.Enum.GetValues<F>(), static value => value.Code, static (string input, bool ignoreCase, out F value) => F.TryParseFrom_Code(input, ignoreCase, out value), static (byte[] input, bool ignoreCase, out F value) => F.TryParseFrom_Code(input, ignoreCase, out value))
                ?? "ok";

            private delegate bool Parse<TInput, TEnum>(TInput input, bool ignoreCase, out TEnum value);

            private static string? Check<TEnum>(TEnum[] values, System.Func<TEnum, string> nameOf, Parse<string, TEnum> parseText, Parse<byte[], TEnum> parseUtf8) where TEnum : struct
            {
                var names = System.Array.ConvertAll(values, value => nameOf(value));
                var inputs = new System.Collections.Generic.HashSet<string>(names) { "", "NotAMember", new string('Q', 40) };
                foreach (var name in names)
                {
                    inputs.Add(name.ToLowerInvariant());
                    inputs.Add(name.ToUpperInvariant());
                    inputs.Add(name + name[^1]);
                    inputs.Add(name[..^1]);
                    for (var length = 1; length <= 26; length++)
                    {
                        // The name's first two characters repeated, to every length.
                        inputs.Add(string.Concat(System.Linq.Enumerable.Repeat(name[..System.Math.Min(2, name.Length)], length))[..length]);
                    }
                    for (var index = 0; index < name.Length; index++)
                    {
                        // Case and near-case flips, non-ASCII characters, and ones that would become ASCII if truncated to a byte.
                        foreach (var replacement in new[] { (char)(name[index] ^ 0x20), (char)(name[index] + 1), 'é', 'Ā', (char)(name[index] | 0x100), (char)(name[index] | 0xFF00), '\0', 'ſ', '\u212A' })
                        {
                            inputs.Add(name[..index] + replacement + name[(index + 1)..]);
                        }
                    }
                }
                var oracle = new System.Collections.Generic.Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
                foreach (var name in names) oracle.TryAdd(name, name);
                foreach (var input in inputs)
                {
                    foreach (var ignoreCase in new[] { false, true })
                    {
                        var text = oracle.TryGetValue(input, out var match) && (ignoreCase || match == input) ? match : null;
                        // UTF-8 parsing matches names with a non-ASCII character case-sensitively.
                        var utf8 = text is not null && (text == input || System.Text.Ascii.IsValid(text)) ? text : null;
                        if (parseText(input, ignoreCase, out var parsed) != (text is not null) || (text is not null && nameOf(parsed) != text)) return $"text {input} {ignoreCase}: {parsed}, not {text}";
                        if (parseUtf8(System.Text.Encoding.UTF8.GetBytes(input), ignoreCase, out parsed) != (utf8 is not null) || (utf8 is not null && nameOf(parsed) != utf8)) return $"utf8 {input} {ignoreCase}: {parsed}, not {utf8}";
                    }
                }
                return inputs.Count > 1000 ? null : "too few inputs";
            }
        }
        """;

    [Theory]
    [InlineData("net10.0", false)]
    [InlineData("net10.0", true)]
    [InlineData("net9.0", false)]
    [InlineData("net9.0", true)]
    [InlineData("net8.0", false)]
    [InlineData("netstandard2.0", false)]
    [InlineData("netstandard2.0", true)]
    public void ParsersMatchLikeOrdinalOnEveryTarget(string target, bool noHashedParsing)
    {
        var profile = target switch
        {
            "net9.0" => TargetProfile.Net9,
            "net8.0" => TargetProfile.Net8,
            _ => TargetProfile.Net10
        };
        // The probe needs newer APIs than netstandard2.0 has, so that target's code compiles against .NET 10 here.
        var symbols = target == "netstandard2.0" ? GeneratorHarness.NetStandard20Symbols : null;
        var source = $"using FancyEnumGenerator.Attributes;\n[FancyEnum(CreateByteParsing = true, NoHashedParsing = {(noHashedParsing ? "true" : "false")})] public enum E {{ {string.Join(", ", Names)} }}\n" +
            $"[FancyEnum(CreateByteParsing = true, AllowNoUnknown = true, NoHashedParsing = {(noHashedParsing ? "true" : "false")})]\n[FancyEnumMemberMappingSettings(\"Code\", ParseFrom = true)]\npublic enum F {{ {string.Join(", ", Repeating.Concat(Punctuated).Distinct(StringComparer.OrdinalIgnoreCase).Select(static (code, index) => $"[FancyEnumMember(\"Code\", {SymbolDisplay.FormatLiteral(code, quote: true)})] F{index}"))} }}\n{Probe}";
        var run = GeneratorHarness.Run([source], profile, symbols: symbols);
        run.AssertNoGeneratorDiagnostics();
        Assert.Equal(target == "net10.0" && !noHashedParsing, run.GeneratedSource("E.FancyEnum.g.cs").Contains("FindSlot"));

        Assert.Equal("ok", run.ExecuteProbe());
    }
}
