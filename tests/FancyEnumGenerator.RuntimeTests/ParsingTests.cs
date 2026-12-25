using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FancyEnumGenerator.RuntimeTests.Enums;
using Xunit;

namespace FancyEnumGenerator.RuntimeTests;

/// <summary>
/// Station has enough same-length and long names to reach every parser strategy (direct compares, the length switch,
/// and packed-ASCII hashing with a tail compare), and is case-insensitive by default with UTF-8 parsing on.
/// </summary>
public class ParsingTests
{
    public static IEnumerable<TheoryDataRow<Station>> Members => Enum.GetValues<Station>().Select(static station => new TheoryDataRow<Station>(station));

    [Theory]
    [MemberData(nameof(Members))]
    public void RoundTripsInAnyCase(Station station)
    {
        var name = station.ToStringFancy();
        foreach (var input in new[] { name, name.ToUpperInvariant(), name.ToLowerInvariant() })
        {
            Assert.True(Station.TryParseFancy(input, out var fromChars), input);
            Assert.Equal(station, fromChars);
            Assert.True(Station.TryParseFancy(Encoding.UTF8.GetBytes(input), out var fromBytes), input);
            Assert.Equal(station, fromBytes);
        }
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void CaseSensitiveOverloadRequiresExactCase(Station station)
    {
        var lower = station.ToStringFancy().ToLowerInvariant();
        Assert.False(Station.TryParseFancy(lower, ignoreCase: false, out _));
        Assert.False(Station.TryParseFancy(Encoding.UTF8.GetBytes(lower), ignoreCase: false, out _));
        Assert.True(Station.TryParseFancy(station.ToStringFancy(), ignoreCase: false, out var exact));
        Assert.Equal(station, exact);
    }

    /// <summary>Every single-character edit of every name: hash collisions or an off-by-one in a tail compare would let one through.</summary>
    [Theory]
    [MemberData(nameof(Members))]
    public void RejectsNearMisses(Station station)
    {
        var name = station.ToStringFancy();
        var misses = new List<string> { name[..^1], name + "x", "x" + name };
        for (var index = 0; index < name.Length; index++)
        {
            var chars = name.ToCharArray();
            chars[index] = chars[index] == 'Z' ? 'Y' : 'Z';
            misses.Add(new string(chars));
            chars[index] = 'é'; // non-ASCII, and two bytes in UTF-8
            misses.Add(new string(chars));
        }
        foreach (var miss in misses.Where(miss => !string.Equals(miss, name, StringComparison.OrdinalIgnoreCase)))
        {
            Assert.False(Station.TryParseFancy(miss, out _), miss);
            Assert.False(Station.TryParseFancy(Encoding.UTF8.GetBytes(miss), out _), miss);
        }
    }

    public static IEnumerable<TheoryDataRow<PackWidths>> PackWidthMembers => Enum.GetValues<PackWidths>().Select(static member => new TheoryDataRow<PackWidths>(member));

    /// <summary>
    /// Every token of <see cref="PackWidths"/>, in any case, and every edit that flips the case bit (0x20) of a
    /// non-letter or swaps in a non-ASCII character: those must parse to exactly the member that token belongs to
    /// (case-insensitively), or fail. A packed-ASCII upper-casing that folded '`' onto '@' would break this.
    /// </summary>
    [Theory]
    [MemberData(nameof(PackWidthMembers))]
    public void PackedAsciiPartialWordsAndCaseBitPunctuation(PackWidths member)
    {
        var tokens = Enum.GetValues<PackWidths>()
            .SelectMany(static value => new[] { (Token: value.ToString(), Value: value), (Token: value.ToStringFancy(), Value: value) })
            .DistinctBy(static pair => pair.Token, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static pair => pair.Token, static pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var token in new[] { member.ToString(), member.ToStringFancy() })
        {
            foreach (var input in new[] { token, token.ToUpperInvariant(), token.ToLowerInvariant() })
            {
                Assert.True(PackWidths.TryParseFancy(Encoding.UTF8.GetBytes(input), out var fromBytes), input);
                Assert.Equal(member, fromBytes);
                Assert.True(PackWidths.TryParseFancy(input, out var fromChars), input);
                Assert.Equal(member, fromChars);
            }
            for (var index = 0; index < token.Length; index++)
            {
                var chars = token.ToCharArray();
                var edits = new List<string>();
                if (!char.IsAsciiLetter(chars[index]))
                {
                    chars[index] = (char)(chars[index] ^ 0x20);
                    edits.Add(new string(chars));
                }
                chars[index] = 'é';
                edits.Add(new string(chars));
                foreach (var edit in edits)
                {
                    var parsed = PackWidths.TryParseFancy(Encoding.UTF8.GetBytes(edit), out var result);
                    if (tokens.TryGetValue(edit, out var expected))
                    {
                        Assert.True(parsed, edit);
                        Assert.Equal(expected, result);
                    }
                    else
                    {
                        Assert.False(parsed, edit);
                    }
                }
            }
        }
    }

    [Fact]
    public void EmptyStringTokenParses()
    {
        Assert.True(EmptyCode.TryParseFrom_Code("", out var empty));
        Assert.Equal(EmptyCode.Unknown, empty);
        Assert.True(EmptyCode.TryParseFrom_Code("", ignoreCase: true, out empty));
        Assert.Equal(EmptyCode.Unknown, empty);
        Assert.True(EmptyCode.TryParseFrom_Code("ccc", out var c));
        Assert.Equal(EmptyCode.Charlie, c);
        Assert.False(EmptyCode.TryParseFrom_Code("e", out _));
    }

    /// <summary>
    /// Table, hashed and unhashed parsers agree with an ordinal oracle, as text and UTF-8, exact and ignoring case: on every
    /// name, and on every one-character edit of one (case flipped, 'é', or the next character), which lands in some other
    /// slot or in the same one with a different window.
    /// </summary>
    [Fact]
    public void HashedParsersMatchExactlyLikeOrdinal()
    {
        Assert.Equal(Enum.GetNames<Hashed>(), Enum.GetNames<Unhashed>());
        var names = Enum.GetNames<Hashed>();
        var inputs = new List<string>(names);
        foreach (var name in names)
        {
            for (var index = 0; index < name.Length; index++)
            {
                foreach (var replacement in new[] { (char)(name[index] ^ 0x20), 'é', (char)(name[index] + 1) })
                {
                    var chars = name.ToCharArray();
                    chars[index] = replacement;
                    inputs.Add(new string(chars));
                }
            }
            inputs.Add(name.ToLowerInvariant());
            inputs.Add(name.ToUpperInvariant());
        }
        foreach (var input in inputs)
        {
            var bytes = Encoding.UTF8.GetBytes(input);
            foreach (var ignoreCase in new[] { false, true })
            {
                var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                var expected = names.FirstOrDefault(name => string.Equals(name, input, comparison));
                var label = $"{input} (ignoreCase: {ignoreCase})";
                Assert.Equal(expected is not null, Hashed.TryParseFancy(input, ignoreCase, out var text));
                Assert.Equal(expected is not null, Hashed.TryParseFancy(bytes, ignoreCase, out var utf8));
                Assert.Equal(expected is not null, Unhashed.TryParseFancy(input, ignoreCase, out var unhashedText));
                Assert.Equal(expected is not null, Unhashed.TryParseFancy(bytes, ignoreCase, out var unhashedUtf8));
                if (expected is not null)
                {
                    Assert.True(expected == text.ToString() && expected == utf8.ToString(), label);
                    Assert.True(expected == unhashedText.ToString() && expected == unhashedUtf8.ToString(), label);
                }
            }
        }
    }

    /// <summary>
    /// Ignoring case means <see cref="StringComparison.OrdinalIgnoreCase"/>, as in the small-enum parser and
    /// <c>Enum.TryParse</c>, and that never equates a non-ASCII character with an ASCII one: not 'ı' with 'I', 'ſ' with
    /// 'S' (though invariant upper-casing maps it there) or the Kelvin sign with 'K'. So swapping any of those into an
    /// ASCII name must never match, at any position, while non-ASCII names still match ignoring case.
    /// </summary>
    [Fact]
    public void IgnoringCaseMatchesExactlyLikeOrdinalIgnoreCase()
    {
        CheckAgainstOrdinalIgnoreCase(Enum.GetValues<Station>().Select(static value => value.ToStringFancy()), static (string input, bool ignoreCase, out int value) =>
        {
            var parsed = Station.TryParseFancy(input, ignoreCase, out var result);
            value = (int)result;
            return parsed;
        }, static token => (int)Enum.Parse<Station>(token));
        CheckAgainstOrdinalIgnoreCase(Enum.GetValues<PackWidths>().SelectMany(static value => new[] { value.ToString(), value.ToStringFancy() }), static (string input, bool ignoreCase, out int value) =>
        {
            var parsed = PackWidths.TryParseFancy(input, ignoreCase, out var result);
            value = (int)result;
            return parsed;
        }, static token => (int)Enum.GetValues<PackWidths>().First(value => value.ToString() == token || value.ToStringFancy() == token));
        CheckAgainstOrdinalIgnoreCase(Enum.GetNames<Accents>(), static (string input, bool ignoreCase, out int value) =>
        {
            var parsed = Accents.TryParseFancy(input, ignoreCase, out var result);
            value = (int)result;
            return parsed;
        }, static token => (int)Enum.Parse<Accents>(token));
    }

    private delegate bool Parse(string input, bool ignoreCase, out int value);

    private static void CheckAgainstOrdinalIgnoreCase(IEnumerable<string> tokenSource, Parse parse, Func<string, int> valueOf)
    {
        var tokens = tokenSource.Distinct().ToList();
        foreach (var token in tokens)
        {
            var inputs = new List<string> { token.ToUpperInvariant(), token.ToLowerInvariant() };
            for (var index = 0; index < token.Length; index++)
            {
                var replacement = char.ToUpperInvariant(token[index]) switch { 'I' => 'ı', 'S' => 'ſ', 'K' => '\u212A', _ => '\0' };
                if (replacement != '\0')
                {
                    var chars = token.ToCharArray();
                    chars[index] = replacement;
                    inputs.Add(new string(chars));
                }
            }
            foreach (var input in inputs)
            {
                var expected = tokens.Where(candidate => string.Equals(candidate, input, StringComparison.OrdinalIgnoreCase)).Select(valueOf).Distinct().ToList();
                var parsed = parse(input, ignoreCase: true, out var value);
                Assert.True(expected.Count > 0 == parsed, $"{input}: expected {(expected.Count > 0 ? "a match" : "no match")}");
                if (parsed)
                {
                    Assert.Contains(value, expected);
                }
            }
        }
    }

    [Fact]
    public void NonAsciiNamesIgnoringCaseMatchOrdinalIgnoreCase()
    {
        Assert.True(Accents.TryParseFancy("CAFÉ", ignoreCase: true, out var cafe));
        Assert.Equal(Accents.Café, cafe);
        Assert.True(Accents.TryParseFancy("naïve", ignoreCase: true, out var naive));
        Assert.Equal(Accents.Naïve, naive);
        Assert.True(Accents.TryParseFancy("CAFE", ignoreCase: true, out var plain));
        Assert.Equal(Accents.Cafe, plain); // "é" doesn't fold to "e"
        Assert.False(Accents.TryParseFancy("CAFÉ", out _)); // case-sensitive by default
    }

    [Fact]
    public void NamesDifferingOnlyByCase()
    {
        Assert.True(Accents.TryParseFancy("ALPHA", out var upper));
        Assert.Equal(Accents.ALPHA, upper);
        Assert.True(Accents.TryParseFancy("Alpha", out var mixed));
        Assert.Equal(Accents.Alpha, mixed);
        Assert.True(Accents.TryParseFancy("alpha", ignoreCase: true, out var either));
        Assert.True(either is Accents.Alpha or Accents.ALPHA);
        Assert.True(Accents.TryParseFancy("alpha"u8, ignoreCase: true, out var eitherBytes));
        Assert.True(eitherBytes is Accents.Alpha or Accents.ALPHA);
    }

    [Theory]
    [InlineData("TE", true)]
    [InlineData("Te", true)]
    [InlineData("te", false)]
    [InlineData("tE", false)]
    public void CaseSensitiveOverloadMatchesEverySpellingExactly(string input, bool expected)
    {
        Assert.Equal(expected, FewWireNames.TryParseFancy(input, ignoreCase: false, out _));
        Assert.Equal(expected, ManyWireNames.TryParseFancy(input, ignoreCase: false, out _));
        Assert.True(FewWireNames.TryParseFancy(input, out var few)); // the default for these enums ignores case
        Assert.Equal(FewWireNames.Te, few);
        Assert.True(ManyWireNames.TryParseFancy(input, out var many));
        Assert.Equal(ManyWireNames.Te, many);
    }

    [Fact]
    public void NonAsciiNamesFromUtf8()
    {
        Assert.True(Accents.TryParseFancy("Résumé"u8, out var resume));
        Assert.Equal(Accents.Résumé, resume);
        Assert.False(Accents.TryParseFancy("Resume"u8, out _));
    }

    [Fact]
    public void ParseOrUnknownFromBytes()
    {
        Assert.Equal(Station.Hub, Station.ParseOrUnknown("hub"u8));
        Assert.Equal(Station.Unknown, Station.ParseOrUnknown("nowhere"u8));
    }

    [Theory]
    [InlineData("West", "Coast", true)]
    [InlineData("west", "COAST", true)] // case-insensitive by default
    [InlineData("", "Hub", true)]
    [InlineData("WestCoastRegion0", "5", true)]
    [InlineData("WestCoastRegion0", "6", false)]
    [InlineData("East", "Bay", false)]
    [InlineData("HubHub", "", false)]
    public void IsValidPrefixFancy(string prefix, string next, bool expected) =>
        Assert.Equal(expected, Station.IsValidPrefixFancy(Encoding.UTF8.GetBytes(prefix), Encoding.UTF8.GetBytes(next)));

    [Fact]
    public void TryFormatAndLongestCharLength()
    {
        Assert.Equal("WestCoastRegion01".Length, Station.LongestCharLength);
        Span<char> buffer = stackalloc char[Station.LongestCharLength];
        foreach (var station in Enum.GetValues<Station>())
        {
            Assert.True(station.TryFormat(buffer, out var written));
            Assert.Equal(station.ToStringFancy(), buffer[..written].ToString());
        }
    }
}
