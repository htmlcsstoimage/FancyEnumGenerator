# Changelog

All notable changes to FancyEnumGenerator. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [Semantic Versioning](https://semver.org/). Before 1.0, a minor version bump (0.1 → 0.2) can
include breaking changes, and each one comes with upgrade notes.

## [1.2.0] - 2026-12-25

### Added

- **`EnableToStringFancyCache`**, on an enum, for an assembly, or as `FancyEnumEnableToStringFancyCache` in MSBuild: `ToStringFancy()` indexes a static
  array instead of a `switch`. With varied values, a 200-member enum takes 0.5 ns instead of 8.5.
  Enums with gaps can use it as well, and so can flags enums, for declared members.
- **`EnableStaticLookupCache`**, on `[FancyEnumMemberMappingSettings]` and `[FancyEnumMemberSetItem]`: the same for one field's property, of any type.

  Both are off by default, because **they allocate memory that's never freed**: an array created on first use, 224 bytes for the
  strings of 25 members or 1,624 for 200. See [the settings](docs/settings.md#enabletostringfancycache).
- **HENUM018 (warning):** one of those can't be used, because the enum's values are too scattered, a value is computed at runtime, or
  `ThrowOnNotMatched` leaves a hole. The `switch` is kept.

### Changed

- **Faster `TryFormat` and `TryFormat_{Field}` for enums with 4 or more members, including single flags.** They copy from a table of the strings instead of
  going through `ToStringFancy()`'s `switch`, which varied values mispredict. Enums with gaps get one too, unless their values are in
  more than 8 groups far apart. See [how it works](docs/how-it-works.md#everything-else). On enums that do have groups far apart,
  formatting one value over and over is about 1 ns slower.
- `TryFormat` on a combination of flags no longer checks every declared member first, only the declared combinations.
- **Faster `ListFlagMembers`.** It loops over the flags that are set instead of testing every declared one, with a shortcut
  for when they all are. A value with nearly every flag set, repeated over and over, can be slower.

Compared side by side with varied values, on an M1 Max, .NET 10:

| | 1.1.0 | 1.2.0 |
|---|---:|---:|
| `TryFormat` (25 members) | 10.0 ns | 3.6 ns |
| `TryFormat` (200 members) | 10.2 ns | 3.6 ns |
| `TryFormat` (62 HTTP status codes) | 13.6 ns | 4.2 ns |
| `ToStringFancy()`, cached (values in 3 groups far apart) | 10.8 ns | 1.9 ns |
| `ToStringFancy()`, cached (one of 16 flags) | 9.8 ns | 1.0 ns |
| `TryFormat` (one of 16 flags) | 13.2 ns | 5.9 ns |
| `ListFlagMembers` (any of 8 flags) | 18.4 ns | 7.3 ns |
| `ListFlagMembers` (1 or 2 of 16 flags) | 12.8 ns | 1.9 ns |
| `ListFlagMembers` (all of 16 flags) | 4.5 ns | 1.3 ns |

### Fixed

- **A field with `NotMatched = null` gave a nullable warning** (CS8603) in the generated code, which `TreatWarningsAsErrors` turns into
  an error. Its property is now nullable, as with `ReturnNullOnNotMatched`.
- Problems with a field that comes from a member set, like HENUM008, were reported without a location. They now point at the enum.

## [1.1.0] - 2026-12-25

### Changed

- **Faster parsing on .NET 10+ for enums with 8 or more names of 8 to 16 characters.** Those names now share one lookup
  table, with no `switch` on the length and nothing for varied input to mispredict: the first and last 8 characters load as
  one vector, hash to a single slot, and compare in one go. See [the lookup table](docs/how-it-works.md#the-lookup-table).
  Compared side by side on an M1 Max, .NET 10:

  | Parse | 1.0.1 | 1.1.0 |
  |---|---:|---:|
  | Hit (25 members) | 2.9 ns | 2.3 ns |
  | Hit (200 members) | 4.7 ns | 2.4 ns |
  | Miss (200 members) | 5.3 ns | 2.0 ns |
  | Shuffled inputs (25 members) | 3.8 ns | 3.0 ns |
  | Shuffled inputs (200 members) | 7.0 ns | 3.1 ns |
  | Shuffled inputs, ignoring case (200 members) | 7.1 ns | 3.3 ns |
  | Shuffled inputs, UTF-8 (25 members) | 4.1 ns | 3.0 ns |

  The generated code for a 200-member enum shrinks from about 32 KB to 24 KB. `NoHashedParsing` turns the table off.

  One case is slower: parsing the *same* UTF-8 name over and over takes 2.1 ns instead of 1.2 (25 members).
- **Faster `IsUnknown` and `FromUnderlying` for enums with gaps in their values** (`AllowNonContiguous`). They look the value up in
  a bitmap instead of searching for it. On an enum of 62 HTTP status codes with varied input, `FromUnderlying` takes 0.8 ns
  instead of 3.2, and `IsUnknown` 0.9 ns instead of 2.1. `FromUnderlying` also no longer has a `switch` arm per member.
- **Cheaper comparisons in the other parsers.** The end of a name is compared as its last 8 characters, in one load, instead
  of in pieces of 4, 2 and 1; and on .NET 10+, packing text no longer needs a separate ASCII check.
- The shared `FancyEnumParsingHelpers` file is easier to read: it has `using`s instead of fully qualified names.

### Fixed

- **Hashed parsers threw `OverflowException` in projects built with `CheckForOverflowUnderflow`.** The generated hash relies on
  multiplication wrapping, and is now marked `unchecked`. This affected 1.0.0 and 1.0.1, for enums with more than 8
  names of the same length.
- **Some pairs of field names broke the build.** Next to a `Code` field with `ParseFrom = true`, another parsed field named
  `CodeCaseSensitive`, `CodeCaseInsensitive` or (rarely) `Code__Exact3` had the same name as one of the parser's private methods.
  Private helpers now pick a name that no field uses.

## [1.0.1] - 2026-12-09

### Fixed

- **A member parsed from the empty string broke the build.** When a parsed value was `""` (for example
  `[FancyEnumMember("Code", "")]` with `ParseFrom = true`) on an enum with 4 or more parsed names, the generated
  parser contained `if()`, which doesn't compile. Length 0 now returns its member directly.

## [1.0.0] - 2026-12-08

The first stable release. The public API is the same as 0.2 (see Fixed for one behavior change), and parsing is much faster. FancyEnum's times
on the [benchmarks](docs/benchmarks.md), 0.2 → 1.0:

| Benchmark | 0.2 | 1.0 |
|---|---:|---:|
| Parse, hit (25 members) | 3.6 ns | 2.2 ns |
| Parse, hit (200 members) | 7.5 ns | 3.8 ns |
| Parse, miss (200 members) | 7.3 ns | 5.4 ns |
| Parse, ignoring case | 8.4 ns | 3.3 ns |
| Parse from `[Description]` | 2.8 ns | 2.4 ns |

The generated code for a 200-member enum also shrank, from about 36 KB to 32 KB.

### Changed

- **Much faster text parsing for enums with 4 or more names.** Text now uses the same packed-ASCII parser as UTF-8:
  per input length, a `switch` over the first 8 characters packed into a `ulong`, confirmed 8 characters at a time,
  instead of a C# `switch` over string constants. Ignoring case (the default for `TryParseFancy(input)`) no longer
  upper-cases a copy of the input first. On .NET 8+, 8 characters pack with one vector load.
- **Faster UTF-8 parsing.** Packing reads 8 bytes with one load (or a 4/2/1-byte tail) instead of byte by byte, and
  upper-cases all 8 at once when ignoring case. On .NET 8+, small enums compare with the BCL's vectorized
  `Ascii.EqualsIgnoreCase`.
- **Hashed parsing for lengths with many names.** When more than 8 names have the same length, the parser hashes the
  packed input into a jump table, found at build time, instead of a binary search: one jump, then at most three
  candidates checked. With varied input, 100 names sharing a prefix parse about 4x faster (20.7 → 4.7 ns), and the
  200-member benchmark enum about 10% faster. New setting **`NoHashedParsing`** turns it off.
- Each parser with 4 or more names is now a one-line public method calling a private
  `{Method}CaseSensitive` or `{Method}CaseInsensitive`, instead of one method branching on `ignoreCase`.
- The generated parsers write each packed constant's text in a comment above it, and the shared
  `FancyEnumParsingHelpers` file is commented.
- **Less work in the IDE.** Typing above an enum in its file (which moves it without changing it) no longer
  regenerates its source: code generation sees the enum without source positions, and diagnostics are matched back
  to positions in a separate, cheap step.
- Built with the .NET 11 SDK, and tested on both .NET 10 and .NET 11. Nothing changes for consumers: the generator
  still targets netstandard2.0 and Roslyn 5.0, so the .NET 10 SDK (C# 14) remains the minimum.

### Fixed

- **Ignoring case now always means `OrdinalIgnoreCase`.** For text, enums with 4 or more names used to upper-case the
  input with `ToUpperInvariant`, which maps a few non-ASCII characters onto ASCII ones, so `"ſtop"` (long s) parsed as
  `Stop`. Smaller enums, `Enum.TryParse` and the field parsers' small path never did. Now no enum does: a non-ASCII
  character never matches an ASCII one.

## [0.2.0] - 2026-10-01

Thanks to [the suggestion on Reddit](https://www.reddit.com/r/moderndotnet/comments/1wu7mrh/comment/pd7erju/) to return a
`ReadOnlySpan<T>` from `Values` instead of an inline array: since a span over constants is static data, nothing needs
to be copied.

### Changed

- **`Values` is now a `ReadOnlySpan<T>` by default.** The compiler stores the members as static data in your
  assembly, so `Values` no longer copies anything or allocates. This needs .NET 7+, except for enums with a 1-byte
  underlying type (`byte`, `sbyte`), which now get `Values` on every target, .NET Framework and netstandard2.0
  included. In 0.1, `Values` was a fresh `[InlineArray]` copy on every access and needed .NET 8+.
- **The new `ValuesType` setting chooses what `Values` returns**, with the same precedence as every other setting: on
  `[FancyEnum]`, on `[assembly: FancyEnumDefaults]` or as the MSBuild property `FancyEnumValuesType`. The options are
  `Span` (the default), `InlineArray` (0.1's default: a storable copy) and `StaticCollection` (a cached
  `IReadOnlyList<T>`). `InlineArray` and `StaticCollection` also generate `AsSpan`; with `Span`, `Values` already is
  the span.
- **`NoInlineArray` now only controls the `[InlineArray]` struct.** Flags enums lose `ListFlagMembers` with it, and
  `ValuesType = InlineArray` isn't available alongside it.
- **The `{Enum}Array` struct is only generated when something uses it:** flags enums, for `ListFlagMembers`, and
  `ValuesType = InlineArray`.

### Removed

- **`CreateStaticReadonlyCollection`**, on both attributes and as the MSBuild property
  `FancyEnumCreateStaticReadonlyCollection`. Use `ValuesType = FancyEnumValuesType.StaticCollection`.

### Added

- **`FancyEnumValuesType`**, the enum behind `ValuesType`.
- **HENUM017 (warning):** an explicitly chosen `ValuesType` can't be generated for the current target. That's `Span` on
  an enum wider than a byte before .NET 7, `InlineArray` before .NET 8, or `InlineArray` with `NoInlineArray`.
  `Values` is left out for that target only, so a multi-targeted project still builds. The default never warns.

### Fixed

- **An enum named `Inline` no longer breaks the build.** Its generated `InlineArray` struct shadowed the attribute alias
  in the generated file (CS0616). The attribute is now fully qualified.

### Upgrading from 0.1

Most code needs no changes: `foreach (var value in MyEnum.Values)` and `MyEnum.Values[i]` work the same with every
`ValuesType`. What does need attention:

| If your 0.1 code... | ...do this in 0.2 |
|---|---|
| Sets `CreateStaticReadonlyCollection = true` | Set `ValuesType = FancyEnumValuesType.StaticCollection`. `AsSpan` is unchanged. `Values` becomes an `IReadOnlyList<T>`, where on .NET 8+ it used to be a cached inline-array copy. |
| Sets `<FancyEnumCreateStaticReadonlyCollection>true</FancyEnumCreateStaticReadonlyCollection>` | Use `<FancyEnumValuesType>StaticCollection</FancyEnumValuesType>`. |
| Stores the default `Values` in a field, keeps it across an `await`, captures it in a lambda or uses it in an iterator | A span can't do that. Set `ValuesType = FancyEnumValuesType.InlineArray` (exactly 0.1's behavior) or `StaticCollection` (no copy at all), or call `.ToArray()`. |
| Assigns the default `Values` to a `Span<T>` | Use `ReadOnlySpan<T>`. The members are read-only data now. |
| Names the `{Enum}Array` type for a non-flags enum, e.g. `FruitArray values = Fruit.Values;` | Use `var` or `ReadOnlySpan<Fruit>`, or set `ValuesType = InlineArray` to keep the struct. |
| Uses `AsSpan` on an enum that only had it because of `CreateStaticReadonlyCollection` | Either keep it with `ValuesType = StaticCollection`, or move to the default and use `Values`, which is the span. |
| Combines `NoInlineArray = true` with `CreateStaticReadonlyCollection = true` | Use `ValuesType = StaticCollection`. Keep `NoInlineArray` only if you also want flags enums without `ListFlagMembers`. |

To keep 0.1's `Values` behavior across a whole repo while you migrate, set this in `Directory.Build.props`:

```xml
<PropertyGroup>
  <FancyEnumValuesType>InlineArray</FancyEnumValuesType>
</PropertyGroup>
```

A note on Debug builds: the JIT doesn't optimize `RuntimeHelpers.CreateSpan` in unoptimized code, so the default
`Values` allocates in a Debug build. Release builds are allocation-free.

## [0.1.2] - 2026-09-29

### Added

- **`FancyEnumMemberSetItem.NotDefined`:** a string member-set property can fall back to the member's name (`NameOf`,
  `NameOfLower`, `NameOfUpper`) for members that don't set it, like `NotDefined` on `[FancyEnumMemberMappingSettings]`.
  It works with `ParseFrom`, `CreateTryFormat` and `IncludeUtf8Value`. `DefaultValue` wins if both are set. On a
  non-string property it reports HENUM012 and is ignored.

## [0.1.1] - 2026-09-29

### Changed

- Documentation only: full benchmark results, generated from the BenchmarkDotNet reports, and refreshed performance
  numbers in the README.

## [0.1.0] - 2026-09-29

- First public release.

[1.2.0]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v1.0.1...v1.1.0
[1.0.1]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v0.2.0...v1.0.0
[0.2.0]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v0.1.2...v0.2.0
[0.1.2]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/htmlcsstoimage/FancyEnumGenerator/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/htmlcsstoimage/FancyEnumGenerator/releases/tag/v0.1.0
