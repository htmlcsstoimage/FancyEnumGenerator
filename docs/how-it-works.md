# How FancyEnum generates code

This page is for anyone who wants to know *why* the generated code looks the way it does: the strategy decisions,
their thresholds, and the measurements behind them. You don't need any of it to use the library. To see the real
output, browse [`examples/FancyEnumGenerator.Examples/Generated/`](../examples/FancyEnumGenerator.Examples/Generated);
[`HttpHeader.FancyEnum.g.cs`](../examples/FancyEnumGenerator.Examples/LargeEnum.cs) shows every parser strategy at once.

## Parsing

Parsing is where most of the design work went, because it's where naive approaches are slowest: the BCL's
`Enum.TryParse` searches the names one by one, so it gets slower as the enum grows. On a 200-member enum it takes about
307 ns for a hit and 588 ns for a miss (see [benchmarks](benchmarks.md)).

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

The same strategy is used whether the input is text (`ReadOnlySpan<char>`) or UTF-8 (`ReadOnlySpan<byte>`); only how
many tokens there are decides it.

| Tokens | Strategy |
|---|---|
| Fewer than 4 | Compare each token directly |
| 4 or more | Switch on length, then `switch` on the input's first 8 characters packed into a `ulong` |
| More than 8 of one length | That length hashes its packed input into a jump table instead ([hashed lengths](#hashed-lengths)) |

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
   compared 8 characters at a time (`hash1`, then any further 8).

From `HttpHeader`, the 12-character tokens, ignoring case, as generated with
[`NoHashedParsing`](settings.md#nohashedparsing). There are 12 of them, so by default this length is
[hashed](#hashed-lengths) instead, but a length with 8 or fewer names looks just like this. That includes the wire name `Content-Type` and the member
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
                    // ..."TYPE"
                    if (FancyEnumParsingHelpers.PackAscii4(input, 8, true) == 1162893652UL) { result = thisEnum.ContentType; return true; }
                    break;
                // "SECFETCH"
                case 5207098250678715731UL:
                    hash1 = FancyEnumParsingHelpers.PackAscii4(input, 8, true);
                    // ..."DEST"
                    if (hash1 == 1414743364UL) { result = thisEnum.SecFetchDest; return true; }
                    // ..."MODE"
                    if (hash1 == 1162104653UL) { result = thisEnum.SecFetchMode; return true; }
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
8 bytes are one load. For text on .NET 8+, 8 characters are one 16-byte vector
load, an ASCII check, and a narrowing of each character to its low byte; older targets read 4 characters at a time and
narrow them with shifts. Long tokens cost little more: the binary search uses only the first 8 characters, and the
rest of a candidate is confirmed 8 at a time.

**Ignoring case costs almost nothing.** The 8 packed characters are upper-cased at once, with a few arithmetic
operations and no branches, and compared against constants that were upper-cased at compile time. There's no
upper-cased copy of the input.

**Non-ASCII.** Only ASCII packs. A token with any other character is compared directly: ignoring case, with
`OrdinalIgnoreCase` for text, and case-sensitively for UTF-8. Packing non-ASCII text returns a value no token packs
to, so it simply doesn't match an ASCII token. That's exactly `OrdinalIgnoreCase`, which never equates a non-ASCII
character with an ASCII one (not `ı` with `I`, `ſ` with `S`, or the Kelvin sign with `K`), so the small and large
parsers agree, with each other and with `Enum.TryParse`.

**Why not the compiler's string `switch`?** Text parsing used one in 0.2 and earlier: a `switch (input)` over string constants
per length. With a few cases per length, Roslyn checks one well-chosen character and compares once, which is fast. But
past a few dozen same-length cases (the 200-member benchmark enum has 87 names of length 11) it switches to hashing the
whole input, character by character, and it needed the input upper-cased into a buffer first to ignore case. Packing
measured about 2–3x faster on the large enum, and ignoring case about 3x faster. With hashed lengths on top, against
0.2: the large enum parses in 3.8 ns instead of 7.5, and ignoring case takes 3.3 ns instead of 8.4.

### Hashed lengths

A binary search is fast when inputs are predictable, but with varied input each of its comparisons is a branch the CPU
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
    // Hashed: 100 candidates in 256 slots, at most 1 per slot.
    var window0 = FancyEnumParsingHelpers.PackAscii8(input, 0, false);
    var window1 = FancyEnumParsingHelpers.PackAscii7(input, 8, false);
    switch ((int)(((window0 ^ (window1 << 1)) * 0x...UL) >> 56)) {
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

**Very large enums.** Above 256 tokens, each length gets its own private method per case mode, so no single method
gets big enough for the JIT to stop optimizing it.

### Why not a dictionary?

Enums.NET looks names up in a dictionary it builds, once per enum type, the first time you use it. That's a good
general-purpose design and very consistent: about 13–17 ns for a hit or a miss at any size. A compiled `switch` does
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
  value returns `""`.
- **Flags formatting**: a declared member, including a declared composite like `ReadWrite`, is a direct lookup. Any
  other combination first adds up the exact output length from its set bits, then writes it in a single
  `string.Create` (or a stack buffer on older targets), so it allocates only the result string; `TryFormat` writes the
  same characters straight into your buffer, allocating nothing. Flags are written from the lowest bit to the highest,
  with a signed enum's sign bit last, as `Enum.ToString()` orders them. A value with any bit that isn't a declared flag
  formats as `""`, checked against one private constant of all the declared flags OR'd together
  (`FancyFlagAllDefined`). `LongestCharLength` is computed at compile time, so a buffer of that size always fits.
- **`FromUnderlying` / `IsUnknown`**: when the values are contiguous (the default rule), these are range checks. For a
  flags enum, `FromUnderlying` first checks the value against `FancyFlagAllDefined`, so any combination of declared
  flags is returned as is in one bit test; `IsUnknown` still accepts only declared members, and
  `IsUnknownAndNotCombined` is its combination-aware counterpart.
  Otherwise they're a `switch` over the declared values. That's why contiguity is required by default: it enables the
  cheaper form.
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
- **Target-specific code stays in `#if` blocks.** The generator doesn't emit different code per target framework:
  the same generated file compiles everywhere, with `#if NET7_0_OR_GREATER` and `#if NET8_0_OR_GREATER` around the
  members that need those runtimes. Only the HENUM017 warning looks at the target, through the compilation's
  preprocessor symbols.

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
