# How FancyEnum generates code

This page is for anyone who wants to know *why* the generated code looks the way it does: the strategy decisions,
their thresholds, and the measurements behind them. You don't need any of it to use the library. To see the real
output, browse [`examples/FancyEnumGenerator.Examples/Generated/`](../examples/FancyEnumGenerator.Examples/Generated);
[`HttpHeader.FancyEnum.g.cs`](../examples/FancyEnumGenerator.Examples/LargeEnum.cs) shows every parser strategy at once.

## Parsing

Parsing is where most of the design work went, because it's where naive approaches are slowest: the BCL's
`Enum.TryParse` searches the names one by one, so it gets slower as the enum grows. On a 200-member enum it takes about
258 ns for a hit and 474 ns for a miss (see [benchmarks](benchmarks.md)).

### What gets parsed

`TryParseFancy` accepts two kinds of token for each member: its name, and its `ToStringFancy()` text when that's
different (a `[Description]`, a custom field, and so on). `TryParseFrom_{Field}` accepts that field's values instead.
Before any code is generated, the tokens are cleaned up:

- **Exact duplicates are removed.** When two members share a token, the non-Unknown one wins. If they're both real
  members, that's reported as a warning (HENUM006), judged by the enum's default case sensitivity.
- **Every exact spelling is kept, even when the enum ignores case by default.** A member `Te` whose wire name is `"TE"`
  keeps both tokens, so the explicit `ignoreCase: false` overload still matches each one exactly.
- **Case-insensitive lookups collapse spellings separately.** `Alpha` and `ALPHA` become one entry, keyed by the
  upper-cased form. Otherwise the generated `switch` would have duplicate `case` labels and fail to compile.

### Choosing a strategy

The same strategy is used whether the input is text (`ReadOnlySpan<char>`) or UTF-8 (`ReadOnlySpan<byte>`); how many
tokens there are, and of what lengths, decides it.

| Tokens | Strategy |
|---|---|
| Fewer than 4 | Compare each token directly |
| 4 or more | Switch on length, then `switch` on the input's first 8 characters packed into a `ulong` |
| 8 or more of 8 to 16 characters, on .NET 10+ | Those go in one [lookup table](#the-lookup-table), whatever their lengths; the rest as above |
| More than 8 of one length, not in the table | That length hashes its packed input into a jump table instead ([hashed lengths](#hashed-lengths)) |

**Direct comparison** is `SequenceEqual` (or `Equals(..., OrdinalIgnoreCase)` when ignoring case), one token after
another. With three or fewer tokens nothing beats it, and the code reads exactly as you'd write it by hand.

### Packed ASCII

The approach is inspired by
[StackExchange.Redis's `AsciiHash`](https://github.com/StackExchange/StackExchange.Redis/blob/main/eng/StackExchange.Redis.Build/AsciiHash.md).
The public method is a one-liner that calls `TryParseFancyCaseSensitive` or `TryParseFancyCaseInsensitive`, private
methods with one parser each. Small enough to inline, it costs nothing, and where `ignoreCase` is a constant (as in the
overload without it) the branch disappears. Each of those switches on `input.Length`. Per length:

1. Pack the input's first 8 characters (or bytes), one byte each, into a `ulong`: `hash0`.
2. `switch (hash0)` over the tokens' first 8 characters, packed the same way by the generator at compile time. The
   compiler turns a `switch` over `ulong` constants into a binary search, so about 6 comparisons tell 40 names apart.
3. Tokens that share their first 8 characters share a `case`, and are told apart by the rest of the input, packed and
   compared 8 characters at a time (`hash1`, then any further 8). A tail of 2 to 7 characters is compared as the
   *last* 8 characters instead, overlapping the ones before: one full-width load, rather than several narrow ones.

From `HttpHeader`, the 12-character tokens, ignoring case, as generated with
[`NoHashedParsing`](settings.md#nohashedparsing). By default they'd be in the [lookup table](#the-lookup-table) (or before
.NET 10, [hashed](#hashed-lengths), as there are 12 of them), but enums with fewer names look just like this. That includes the wire name `Content-Type` and the member
names `SecFetchDest`, `SecFetchMode`, and so on. Those four start with the same 8 characters (`SECFETCH`, upper-cased),
so they share a case. The generator writes each constant's text in a comment above it:

```csharp
private static bool TryParseFancyCaseInsensitive(ReadOnlySpan<char> input, out HttpHeader result) {
    ulong hash0;
    ulong hash1;
    switch (input.Length) {
        // ...
        case 12:
            hash0 = FancyEnumParsingHelpers.PackAscii8(input, 0, true);
            switch (hash0) {
                // "CONTENT-"
                case 3266321689424580419UL:
                    // ..."ENT-TYPE"
                    if (FancyEnumParsingHelpers.PackAscii8(input, 4, true) == 4994590204826504773UL) { result = thisEnum.ContentType; return true; }
                    break;
                // "SECFETCH"
                case 5207098250678715731UL:
                    hash1 = FancyEnumParsingHelpers.PackAscii8(input, 4, true);
                    // ..."ETCHDEST"
                    if (hash1 == 6076276481825395781UL) { result = thisEnum.SecFetchDest; return true; }
                    // ..."ETCHMODE"
                    if (hash1 == 4991201480376800325UL) { result = thisEnum.SecFetchMode; return true; }
                    // ...
                    break;
            }
            break;
    }
    result = default;
    return false;
}
// TryParseFancyCaseSensitive is the same, with the exact-case constants.
```

**Packing is cheap.** There's one small helper per width, `PackAscii1` to `PackAscii8`, each with exactly the reads
that width needs, so the JIT inlines every call. (One general helper, branching on its width, was measured first: it
was too big to inline at dozens of call sites in one parser, and the calls cost more than packing saved.) For UTF-8,
8 bytes are one load. For text on .NET 10+, 8 characters are one 16-byte vector load and a saturating narrowing, which
turns any non-ASCII character into a byte of 0x80 or more, a value no token has. .NET 8 narrows without saturation, after
an ASCII check; older targets read 4 characters at a time and narrow them with shifts. Long tokens cost little more: the binary search uses only the first 8 characters, and the
rest of a candidate is confirmed 8 at a time.

**Ignoring case costs almost nothing.** The 8 packed characters are upper-cased at once, with a few arithmetic
operations and no branches, and compared against constants that were upper-cased at compile time. There's no
upper-cased copy of the input.

**Non-ASCII.** Only ASCII packs. A token with any other character is compared directly: ignoring case, with
`OrdinalIgnoreCase` for text, and case-sensitively for UTF-8. Packing non-ASCII text returns a value no token packs
to, so it simply doesn't match an ASCII token. That's exactly `OrdinalIgnoreCase`, which never equates a non-ASCII
character with an ASCII one (not `ı` with `I`, `ſ` with `S`, or the Kelvin sign with `K`), so the small and large
parsers agree, with each other and with `Enum.TryParse`.

**Overflow checks.** The arithmetic relies on wrapping, so it's marked `unchecked`, and works the same in a project built with
`CheckForOverflowUnderflow`.

**Why not the compiler's string `switch`?** Text parsing used one in 0.2 and earlier: a `switch (input)` over string constants
per length. With a few cases per length, Roslyn checks one well-chosen character and compares once, which is fast. But
past a few dozen same-length cases (the 200-member benchmark enum has 87 names of length 11) it switches to hashing the
whole input, character by character, and it needed the input upper-cased into a buffer first to ignore case. Packing
measured about 2–3x faster on the large enum, and ignoring case about 3x faster. With hashed lengths on top, 1.0
took the large enum from 7.5 ns to 3.8, and ignoring case from 8.4 ns to 3.3. The lookup table below is faster again.

### The lookup table

With many names, what's left to pay for is misprediction: varied input makes the CPU guess wrong at the length `switch`,
and again at whatever comes after it. So on .NET 10+, when 8 or more tokens have 8 to 16 characters, they all go in one
table, and looking one up takes the same steps whichever it is and however long:

1. Load the first 8 and the last 8 characters. For 8 to 16 characters those always cover the whole input, overlapping if
   they need to. Narrow both into one 16-byte vector, and upper-case all 16 bytes at once if ignoring case.
2. Hash the two halves and the length: a 64-by-64-bit multiplication, with the two halves of its 128-bit result XORed.
3. Some bits of the hash pick a *shift* from a small table; the rest, moved by that shift, are the slot.
4. Compare the slot's length and its 16 bytes, as one vector. A match is the member; anything else isn't one.

The shifts are what keep it to a single slot. The generator tries up to 256 for each small group of tokens, largest group first,
until every token has a slot of its own ("hash and displace"), in a table with about 1.25 to 2.5 times as many slots as tokens. The
seeds it tries are a fixed sequence, so the output is the same on every build.

```csharp
private static bool TryParseFancyCaseSensitive(ReadOnlySpan<char> input, out Medium result) {
    if (input.Length is >= 8 and <= 16) {
        var slot = FancyEnumParsingHelpers.FindSlot(input, false, 0x...UL, TryParseFancyTable.ExactShifts, TryParseFancyTable.ExactWindows, TryParseFancyTable.ExactLengths);
        if (slot >= 0) { result = TryParseFancyTable.ExactValues[slot]; return true; }
        result = default;
        return false;
    }
    switch (input.Length) { /* shorter and longer names */ }
    // ...
}

private static class TryParseFancyTable {
    // 24 names of 8 to 16 characters in 32 slots.
    internal static ReadOnlySpan<byte> ExactShifts => [6, 1, 1, 1, 1, 0, 0, 2];
    internal static ReadOnlySpan<ulong> ExactWindows => [
        7093839326780289609UL, 8245917686136598127UL, // "IronHarbor"
        0UL, 0UL,
        // ...
    ];
    internal static ReadOnlySpan<byte> ExactLengths => [10, 0, /* ... */];
    internal static ReadOnlySpan<Medium> ExactValues => [thisEnum.IronHarbor, default, /* ... */];
}
```

The tables are static data in your assembly, with nothing to build at startup, and text and UTF-8 share them. The vector
code is .NET's cross-platform `Vector128`, so there's one version for Arm and x64, and every read is bounds-checked (the JIT
can prove the indexes are in range, so it drops the checks).

The cut-off of 8 was measured too: with 6 names the switches are faster; from 8 up, the table is faster on varied input and
about level on a repeated one, except for UTF-8, where a repeated name takes 2.1 ns instead of 1.2. [`NoHashedParsing`](settings.md#nohashedparsing) turns the table off, along with the hashing below.

### Hashed lengths

This is for lengths the table doesn't cover: under 8 or over 16 characters, or any length before .NET 10. A binary search is fast when inputs are predictable, but with varied input each of its comparisons is a branch the CPU
can guess wrong, and tokens sharing a long prefix (`SettingsPage001` to `SettingsPage100`) share one `case` and are
then checked one by one. So when more than 8 tokens have the same length, that length hashes instead:

1. Pack as many leading 8-character windows as it takes to tell the tokens apart (`window0`, `window1`, ...).
2. Fold them into one `ulong` (each window shifted left by its index, XORed), multiply by a constant, and keep the top
   bits as a slot number.
3. `switch` on the slot. The slots run from 0 with none missing (the empty ones are listed together), so the compiler
   emits a jump table: one indirect jump, wherever the input falls.
4. Compare the one, two, or three tokens in that slot in full, window by window.

A hash with no collisions at all would need a table of about n² slots (the birthday problem). The generator aims
instead for a table about twice the token count with at most 3 tokens a slot, trying a fixed sequence of multipliers
(so the output is the same on every build) and keeping the one with the fewest collisions. Usually it finds one with
none. If no multiplier it tries gets every slot to 3 or fewer, that length keeps the binary search. A comment above the
switch says what it found:

```csharp
case 15:
{
    // Before .NET 10
    // Hashed: 100 candidates in 256 slots, at most 1 per slot.
    var window0 = FancyEnumParsingHelpers.PackAscii8(input, 0, false);
    var window1 = FancyEnumParsingHelpers.PackAscii8(input, 7, false);
    switch ((int)(unchecked((window0 ^ (window1 << 1)) * 0x...UL) >> 56)) {
        // "SettingsPage042"
        case 0:
            if (window0 == ...UL && window1 == ...UL) { result = thisEnum.SettingsPage042; return true; }
            break;
        // ...
    }
}
break;
```

On the 100 `SettingsPage` names with varied input, that's about 4.7 ns a parse against 20.7 ns for the binary search.
The cut-off of 8 was measured: on the 25-member benchmark enum, hashing its 16 names of length 11 made varied input
24% faster (5.7 → 4.3 ns) and no single-input case slower, while also hashing its 6 names of length 10 gained nothing.
[`NoHashedParsing`](settings.md#nohashedparsing) turns it off.

**Very large enums.** Above 256 tokens outside the table, each length gets its own private method per case mode, so no single method
gets big enough for the JIT to stop optimizing it.

### Why not a dictionary?

Enums.NET looks names up in a dictionary it builds, once per enum type, the first time you use it. That's a good
general-purpose design and very consistent: about 11–17 ns for a hit or a miss at any size. A compiled `switch` does
better on both ends. There's no runtime cache to build or keep in memory, and no hashing: a miss usually ends at
the length check, which costs about 1 ns on a 25-member enum. The price is code size in your assembly; see
[Footprint](../README.md#footprint).

### `IsValidPrefixFancy`

The opt-in prefix check ([docs](is-valid-prefix.md)) simply tests each token in turn: "does this token start with
`prefix` followed by `next`?" It's linear in the number of names. That's fine for the small sets it's meant for (form
fields, header names), and it isn't worth a cleverer structure for such a niche feature.

## Everything else

- **`ToStringFancy()`** is a `switch` expression that returns `nameof(...)` or a string literal. Literals are allocated
  once by the runtime, on a heap the GC never scans, so formatting a declared member never allocates. An undeclared
  value returns `""`. The opt-in [`EnableToStringFancyCache`](settings.md#enabletostringfancycache) indexes an array of the strings
  instead, as [`EnableStaticLookupCache`](settings.md#enablestaticlookupcache) does for a field. Each array is in a small private class of its own,
  so it's only created if it's used.
- **`TryFormat`** doesn't go through that `switch`, whose indirect jump varied values mispredict. The members' strings are stored
  one after another in a single literal, with a static table of where each one starts, so any member is two lookups and a
  copy. Enums with fewer than 4 members copy `ToStringFancy()` instead; so do ones with more than 255 characters of names before
  .NET 7, where the table wouldn't be static data. `TryFormat_{Field}` works the same way.
- **Gaps in those lookups**: a small gap (up to 8 numbers per member overall) is filled with empty entries, which is cheaper than
  working out that a number is missing. Values an even step apart (10, 20, 30) are divided by it first. A flags enum's single flags are
  looked up by the position of their bit: one instruction, and a test that no other bit is set. Values further apart are stored as up to 8 groups, one after another. Which group a
  value could be in is its count of `value >= start` comparisons, added up rather than branched on, and then one range check
  tells whether it's really in it. Flags and groups need .NET 7+; with more groups, or before that, it's the `switch`.
- **Flags formatting**: a declared member, including a declared composite like `ReadWrite`, is a direct lookup. Any
  other combination first adds up the exact output length from its set bits, then writes it in a single
  `string.Create` (or a stack buffer on older targets), so it allocates only the result string; `TryFormat` writes the
  same characters straight into your buffer, allocating nothing. Flags are written from the lowest bit to the highest,
  with a signed enum's sign bit last, as `Enum.ToString()` orders them. A value with any bit that isn't a declared flag
  formats as `""`, checked against one private constant of all the declared flags OR'd together
  (`FancyFlagAllDefined`). `LongestCharLength` is computed at compile time, so a buffer of that size always fits.
- **`ListFlagMembers`** loops over the bits that are set, lowest first, rather than testing every declared flag: each test would
  be a branch for varied values to mispredict. When every flag is set, it copies a ready-made list from static data.
- **`FromUnderlying` / `IsUnknown`**: when the values are contiguous (the default rule), these are range checks. With
  gaps (`AllowNonContiguous`), each number from the lowest value to the highest is one bit, set if a member has it: in a
  `ulong` constant if they span up to 64 numbers, otherwise in a small static table (52 bytes for HTTP's status codes). That's a range check
  and a lookup however many members there are. Values too far apart for that (more than 64 numbers per member), or fewer
  than 4 of them, are compared with an `is A or B or ...` pattern. For a
  flags enum, `FromUnderlying` first checks the value against `FancyFlagAllDefined`, so any combination of declared
  flags is returned as is in one bit test; `IsUnknown` still accepts only declared members, and
  `IsUnknownAndNotCombined` is its combination-aware counterpart.
  Contiguity is required by default because it's still the cheapest form.
- **Field mappings**: members that map a field to the same value share one `case`. When three or more of them have
  consecutive values, the case becomes a range pattern (`>= A and <= C`) instead of a list, so the switch stays short
  even for mostly-uniform mappings.
- **`Values`**: by default it's `ReadOnlySpan<T> Values => [A, B, C];`. With constant elements the compiler doesn't
  build an array: it stores the members as data in the assembly and returns a span over it (through
  `RuntimeHelpers.CreateSpan`), so every access is the same memory, with no allocation and no copy. Before .NET 7 that
  only works for 1-byte types; for anything wider the compiler would allocate a new array on every access, so the
  property is wrapped in `#if NET7_0_OR_GREATER` and simply doesn't exist on those targets. The opt-in `ValuesType`
  options trade this for something storable: `InlineArray` builds a fresh `[InlineArray]` struct on each access (a
  stack copy, .NET 8+), and `StaticCollection` keeps one array in a static field. Both also get an `AsSpan`. Everything
  else is `const`, so by default an enum has no static state at all. See [`ValuesType`](settings.md#valuestype).
- **Target-specific code is mostly in `#if` blocks**, like `#if NET8_0_OR_GREATER` around the members that need that runtime, so a
  public member appears or not by target in plain sight. The exceptions are the parsers' [lookup table](#the-lookup-table) and
  the `TryFormat` table: the generator reads the compilation's preprocessor symbols and writes only the version that target
  can use, rather than both. The HENUM017 warning looks at the target the same way.

## Incremental generation

The generator runs on every keystroke in the IDE, so how cheaply it can skip unchanged work matters as much as the
code it produces.

- **Matching by attribute:** enums are found with `ForAttributeWithMetadataName`, which only looks at declarations
  carrying `[FancyEnum]`. Member-set attribute classes get their own pipeline the same way, so each is analyzed, and
  its errors reported, once, rather than again for every enum that uses it.
- **Cacheable models:** everything between the compiler's symbols and the emitted code is plain, value-equatable
  records: no symbols, no syntax nodes, no `Location` objects. After an unrelated edit, every model compares equal to
  last time's, and no code is re-emitted. The incremental tests
  ([`IncrementalTests`](../tests/FancyEnumGenerator.Tests/IncrementalTests.cs)) assert exactly that.
- **Per-compilation lookups:** attribute-type symbols and the assembly-wide `[FancyEnumDefaults]` are looked up once
  per compilation, not once per enum.
- **Analyzer, not generator, for the "forgot `[FancyEnum]`" check:** finding enums that use a member-set attribute
  without `[FancyEnum]` means inspecting every attributed enum member in the project. That runs as an analyzer
  (HENUM016), in the background and off the generation path, so it adds nothing to the per-keystroke cost.
