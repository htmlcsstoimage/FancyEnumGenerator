# Settings reference

Every FancyEnum setting in detail: its default, what it adds to or removes from the generated code, how it
interacts with other settings, and which diagnostics it can raise. The [README](../README.md#settings) has the short
version.

- [Where settings come from](#where-settings-come-from)
- [Enum settings](#enum-settings): the rules, formatting, parsing, collections
- [Assembly-wide only](#assembly-wide-only)
- [Field mapping settings](#field-mapping-settings)
- [Member settings](#member-settings)
- [Member-set settings](#member-set-settings)

## Where settings come from

Enum settings can be set in three places. For each setting, the first of these that sets it wins:

1. **The enum's own attribute:** `[FancyEnum(AllowNoUnknown = true)]`
2. **An assembly-wide default:** `[assembly: FancyEnumDefaults(AllowNoUnknown = true)]`
3. **An MSBuild property**, in a `.csproj` or a shared `Directory.Build.props`:
   ```xml
   <PropertyGroup>
     <FancyEnumAllowNoUnknown>true</FancyEnumAllowNoUnknown>
   </PropertyGroup>
   ```

If none of them sets it, the library default applies.

Only settings that are actually written count. `[assembly: FancyEnumDefaults(CreateTryFormat = true)]` changes
`CreateTryFormat` and nothing else: every other setting still falls through to MSBuild and then to the default. The
same goes for `[FancyEnum]` itself, so an enum with a bare `[FancyEnum]` takes everything from the levels below.

**MSBuild properties** are always `FancyEnum` followed by the setting's name: `FancyEnumAllowNoUnknown`,
`FancyEnumDefaultToStringBehavior`, and so on. They're available as soon as the package is referenced, with no extra
setup. Values are parsed leniently: `true`/`True`, and enum values by name in any case (`NameOfLower`,
`nameoflower`). An empty value counts as unset.

Field, member, and member-set settings have no assembly or MSBuild level; they're set only on their own attributes.
The one exception is a field's `ParseCaseSensitive`, which inherits the enum's value when it isn't set.

## Enum settings

Set on `[FancyEnum(...)]`, `[assembly: FancyEnumDefaults(...)]`, or MSBuild.

### The rules: `AllowNoUnknown`, `AllowNonContiguous`, `IncludeObsolete`

#### `AllowNoUnknown`

**Default:** `false`

By default an enum must declare a member named `Unknown` (matched case-insensitively) with value `0`, or the build
fails with **HENUM001**. That member is the answer for anything that isn't a real member: failed parses
(`ParseOrUnknown`), undeclared numbers (`FromUnderlying(99)`), and so on.

With `AllowNoUnknown = true` there's no such member, and some generated API changes shape:

| With an Unknown member | Without one |
|---|---|
| `IsUnknown`, `ValueOrDefaultIfUnknown`, `AsUnderlyingNonUnknown` (and, for flags, `IsUnknownAndNotCombined`) | Not generated |
| `ParseOrUnknown(...)` falls back to `Unknown` | `ParseOrDefault(...)`, falling back to the lowest-valued member |
| `FromUnderlying(99)` returns `Unknown` | Returns `default` (the member with value `0`, if any) |
| `Values` and `FirstNonUnknown` exclude it | Include every member |

Flags enums usually have a `None = 0` rather than an `Unknown`, and set this.

#### `AllowNonContiguous`

**Default:** `false`, or `true` for `[Flags]` enums

By default the enum's values must be contiguous (0, 1, 2, 3, ...), or the build fails with **HENUM002**. Contiguous
values let `FromUnderlying` and `IsUnknown` be a plain range check. `AllowNonContiguous = true` accepts gaps, and those
members look the value up in a small bitmap instead (or compare it with each declared value, if there are only a few or
they're far apart), which is still fast, just not the fastest form.

`[Flags]` enums are non-contiguous by construction (1, 2, 4, ...), so for them the default is already `true`. Their
`FromUnderlying` doesn't use that lookup for combinations anyway: any combination of declared flags
is accepted with a single bit test. An
explicit `AllowNonContiguous = false` at any level turns the check back on.

#### `IncludeObsolete`

**Default:** `false`

Members marked `[Obsolete]` are left out of all generated code by default: they don't format (`ToStringFancy()`
returns `""`), don't parse, aren't in `Values`, and count as unknown (`IsUnknown` is `true`, and `FromUnderlying`
returns `Unknown`). That's usually what you want when a member is deprecated, but it's a behavior change the day you
add `[Obsolete]`. Obsoleting a member in the middle of the enum doesn't trip the contiguity rule: that's judged on every
declared value, and the generated code simply uses a `switch` where the gap is.

`IncludeObsolete = true` generates them like any other member. The generated code suppresses the obsolete
warnings it would otherwise cause (CS0612, CS0618), so your build stays clean.

### Formatting: `DefaultToStringBehavior`, `DefaultToStringCustomField`, `CreateTryFormat`, `EnableToStringFancyCache`

#### `DefaultToStringBehavior`

**Default:** `NameOf`

What `ToStringFancy()` returns for each member. Whatever it returns, `TryParseFancy` also accepts it, alongside the
member's name.

| Value | `ToStringFancy()` returns |
|---|---|
| `NameOf` | The member's name, exactly as declared (emitted as `nameof(...)`, so it follows renames) |
| `NameOfLower` / `NameOfUpper` | The name, lower- or upper-cased (invariant culture) |
| `CustomFieldRequired` | The member's value for the string field named by `DefaultToStringCustomField`. A member without one is an error (**HENUM005**) |
| `CustomFieldFallback` | The same, falling back to the name for members without one |
| `DescriptionAttribute` | The member's `[Description("...")]`, else its name |
| `DisplayAttribute` | The member's `[Display(Name = "...")]`, else its name |
| `EnumMemberAttribute` | The member's `[EnumMember(Value = "...")]`, else its name |
| `JsonStringEnumMemberNameAttribute` | The member's `[JsonStringEnumMemberName("...")]` (.NET 9+), else its name |

`DisplayAttribute` means `System.ComponentModel.DataAnnotations.DisplayAttribute`. `DisplayNameAttribute` can't be
applied to an enum member at all.

For a value that isn't a declared member, `ToStringFancy()` returns `""`, unlike `Enum.ToString()`, which formats
the number.

#### `DefaultToStringCustomField`

**Default:** none

The field that `CustomFieldRequired` and `CustomFieldFallback` read from. It has to be a string field with constant
values, `[FancyEnumMember("Name", "...")]`; other behaviors ignore it. This is what makes a wire name (`"Content-Type"`)
the formatted and parseable form of a member (`ContentType`): see the
[`HttpHeader` example](../examples/FancyEnumGenerator.Examples/LargeEnum.cs).

#### `CreateTryFormat`

**Default:** `false`

Adds `TryFormat(Span<char> destination, out int charsWritten)`, which writes `ToStringFancy()` into your buffer
without allocating. `LongestCharLength` is computed at compile time and is always a large enough buffer. For a flags
enum it also takes the same optional `separator` as `ToStringFancy`, and writes a combination that isn't a declared
member (like `Read|Write`) straight into the buffer; a buffer that's too small fails before anything is written. Fields have their own version (see [`CreateTryFormat` for fields](#createtryformat-and-includeutf8value)).

#### `EnableToStringFancyCache`

**Default:** `false`

Looks `ToStringFancy()` up in a `static readonly string[]`, indexed by value, instead of a `switch`. The `switch` is already fast when the same
few values keep coming; the array helps when a large enum's values vary, which the CPU can't predict.

**It allocates memory that's never freed.** The first `ToStringFancy()` call creates the array, and it stays, along with every
string in it, for the life of the app. It has an entry for every member, and for every number in a small gap between them: 8 bytes each on
64-bit, plus 24. That's 224 bytes for 25 members and 1,624 for 200. Turned on for a whole project, that's one array for every
enum you format, so it's usually better on the few enums that need it.

- Gaps are fine. Small ones get empty entries. Values an even step apart, like 10, 20 and 30, are divided by it. Values far
  apart, like 0–9 and 1000–1009, are stored as separate groups, up to 8 of them (on .NET 7+), so the numbers in between cost nothing. With more groups than that, the enum keeps the `switch`: that's
  **HENUM018** if you set this on the enum itself, but a project-wide setting never warns.
- For a flags enum it covers declared members; on .NET 7+, single flags are looked up by their bit, however large. Other combinations, like `Read|Write`, are still built on each call.
- `TryFormat` doesn't need it: it already copies from static data, allocating nothing.
- Fields have [their own setting](#enablestaticlookupcache), which this doesn't turn on.

### Parsing: `ParseCaseSensitive`, `CreateByteParsing`, `CreateIsValidPrefix`, `NoHashedParsing`

#### `ParseCaseSensitive`

**Default:** `true`

Whether the parse overloads without an `ignoreCase` parameter match case-sensitively: `TryParseFancy(input, out
result)` and `ParseOrUnknown(input)`. The overloads that take `ignoreCase` always do what they're told. Ignoring case
uses the same rules as `StringComparison.OrdinalIgnoreCase` for text; for UTF-8 input, only ASCII letters are folded.

This is also the default for the enum's field parsers (`TryParseFrom_*`) that don't set their own
`ParseCaseSensitive`.

When two different members have a name or string that differs only by case (`Alpha` and `ALPHA`), parsing ignoring
case can't tell them apart; that's reported as **HENUM006** (a warning) when the default ignores case.

#### `CreateByteParsing`

**Default:** `false`

Adds `ReadOnlySpan<byte>` (UTF-8) overloads of `TryParseFancy`, `ParseOrUnknown`/`ParseOrDefault`, and every
`TryParseFrom_*`. They parse bytes straight off a socket or out of a JSON reader, without decoding them into a string
first. See [how the UTF-8 parser works](how-it-works.md#packed-ascii).

#### `CreateIsValidPrefix`

**Default:** `false`

Adds `IsValidPrefixFancy(prefix, next)`, which answers "could these UTF-8 bytes still become a member name?" It's for
streaming decoders that want to give up on an unknown name early instead of buffering all of it. It's niche, and
independent of `CreateByteParsing`. See [its own page](is-valid-prefix.md).

#### `NoHashedParsing`

**Default:** `false`

Turns off hashed parsing. By default, the parsers hash the input straight to the string it could be, at the same cost
however many there are and however much text they share (`SettingsPage001` to `SettingsPage100`):

- On .NET 10+, when 8 or more of an enum's parseable strings have 8 to 16 characters, those go in one
  [lookup table](how-it-works.md#the-lookup-table).
- When more than 8 strings of any other length have the same length (or any length, before .NET 10), that length
  [hashes into a jump table](how-it-works.md#hashed-lengths).

The generator searches for those hashes at build time. That's quick, but this turns it off for the plain binary search
over each length's strings, if you'd rather keep the build or the generated code simpler.

### Collections: `ValuesType`, `NoInlineArray`

#### `ValuesType`

**Default:** `Span`

`Values` lists the declared members, except `Unknown` and any marked [`ExcludeFromValues`](#excludefromvalues).
`ValuesType` (a `FancyEnumValuesType`) picks what it returns:

| `ValuesType` | `Values` is | Can be stored / kept across `await` | Cost | Targets |
|---|---|---|---|---|
| `Span` (default) | `ReadOnlySpan<T>` over static data in your assembly | No, it's a ref struct | Nothing: no allocation, no copy, no static field | .NET 7+; on older targets only 1-byte enums (`byte`, `sbyte`) |
| `InlineArray` | `{Name}Array`, a fresh `[InlineArray]` copy | Yes | A copy of every member per access, on the stack | .NET 8+ |
| `StaticCollection` | `IReadOnlyList<T>` over a cached array | Yes | One small array, created once | Every target |

`InlineArray` and `StaticCollection` also add `AsSpan`, a zero-copy `ReadOnlySpan<T>` over the same members, for
loops and LINQ-over-span code. With `Span`, `Values` already is that span.

`Span` is the default because most code just iterates: `foreach (var fruit in Fruit.Values)`. There the span is as
cheap as enumeration gets. The compiler stores the members as data in your assembly, so each access returns a span
over the same memory. In a Debug build the JIT doesn't optimize `RuntimeHelpers.CreateSpan`, so it allocates there;
Release builds don't. When you need to keep the members in a field or across an `await`, choose `InlineArray` (no
heap at all, but a copy per access) or `StaticCollection` (no copy, one cached array). You can set it per enum, per
assembly, or repo-wide with `<FancyEnumValuesType>InlineArray</FancyEnumValuesType>`.

`StaticCollection`'s `Values` is an `IReadOnlyList<T>` rather than the array itself, so callers can't modify the shared
copy. Enumerating it through the interface is slower than a span, so prefer its `AsSpan` in hot loops.

**When it isn't available.** On a target that can't provide the chosen type, `Values` (and `AsSpan`, where it depends
on the same feature) is left out for that target only, so a multi-targeted project still builds its other targets.
If you set `ValuesType` explicitly, on the enum, the assembly, or in MSBuild, this is reported as the warning
**HENUM017**. That happens for `Span` on an enum wider than a byte on targets older than .NET 7, for `InlineArray` on
targets older than .NET 8, and for `InlineArray` together with `NoInlineArray`. Leaving `ValuesType` at its default
never warns. Promote it with `<WarningsAsErrors>HENUM017</WarningsAsErrors>` if you'd rather it fail the build.

#### `NoInlineArray`

**Default:** `false`

Stops the generator from emitting any `{Name}Array` inline-array struct. Flags enums then lose `ListFlagMembers`, and
`ValuesType = InlineArray` isn't available (**HENUM017**). It's for when you'd rather not have the extra public struct
in your assembly.

## Assembly-wide only

These have no per-enum form; set them with `[assembly: FancyEnumDefaults(...)]` or MSBuild.

#### `GenerateParseMethods`

**Default:** `true`

`false` drops every parser: `TryParseFancy`, `ParseOrUnknown`/`ParseOrDefault`, `IsValidPrefixFancy`, and every
`TryParseFrom_*`, even for fields that ask for `ParseFrom`. Parsing is the largest part of the generated code (see
[Footprint](../README.md#footprint)), so this is the setting to reach for when you only ever format enums and want
the smallest output.

#### `UseGeneratedFileSuffix`

**Default:** `true`

Generated files are named `Fruit.FancyEnum.g.cs`. Tools such as `dotnet format`, and many `.editorconfig` setups,
already treat `.g.cs` as generated and skip it. Set `false` for plain `Fruit.FancyEnum.cs`.

## Field mapping settings

A field mapping attaches a value to each member: `[FancyEnumMember("Label", "apple")]` for strings, or
`[FancyEnumMember<int>("SortOrder", 20)]` for other types. Each field becomes a property on the enum
(`Fruit.Apple.Label`). How a field behaves is set once per enum with `[FancyEnumMemberMappingSettings("Label", ...)]`,
or `[FancyEnumMemberMappingSettings<int>("SortOrder", ...)]` for non-string fields.

A field's values can be any type an attribute accepts: primitives, `string`, `Type`, and enums. They can also come
from code: `StaticMethodName` and `StaticMethodSource` name a parameterless static method or `static readonly`
field that produces the value at runtime. A field with such values can't be parsed from (**HENUM009**), formatted
with `TryFormat_*` (**HENUM008**), or turned into UTF-8 (**HENUM011**), since those all need values known at compile
time.

### What a member without a value gets

Two different situations, with separate settings:

- **`NotDefined`**: the value for a *declared member* that doesn't map this field. For string fields it's a
  fallback option: `Skip` (the default), `NameOf`, `NameOfLower`, or `NameOfUpper`. For typed fields it's a literal
  value (`NotDefined = -1`). The name options only work for string fields (**HENUM003** otherwise).
- **`NotMatched`**: the value when there's no mapping at all. That covers a value that isn't a declared member, like
  `(Fruit)99`, and members left out by `NotDefined = Skip`.

In order, the first of these that applies decides what a lookup with no mapping returns:

1. `ThrowOnNotMatched = true`: throws `ArgumentOutOfRangeException`.
2. `NotMatched = ...`: returns that value.
3. `ReturnNullOnNotMatched = true`, or the field is a reference type other than `string` (like `Type` or `object`):
   returns `null`, and the property is typed nullable.
4. Otherwise: `""` for strings, `default` for everything else.

A member mapping the same field twice, mixing types for one field, or declaring settings for a field twice is
**HENUM003**.

### `ParseFrom` and `ParseCaseSensitive`

`ParseFrom = true` adds `TryParseFrom_{Field}`, which parses the field's values (including `NotDefined` fallbacks)
back to their member: `Fruit.TryParseFrom_Label("apple", out var fruit)`. It's for string fields only
(**HENUM009**). `NotMatched` isn't something you can parse back to.

`ParseCaseSensitive` sets its case sensitivity. **When not set, it inherits the enum's
[`ParseCaseSensitive`](#parsecasesensitive)**, so an enum that ignores case by default also ignores case in its field
parsers unless a field says otherwise. When two members share a value, parsing picks one and reports **HENUM006**.

### `CreateTryFormat` and `IncludeUtf8Value`

For string fields only:

- **`CreateTryFormat = true`** adds `TryFormat_{Field}(Span<char>, out int)` and a `{Field}_LongestCharLength`
  constant for sizing the buffer (**HENUM008** on non-string fields).
- **`IncludeUtf8Value = true`** adds `{Field}Bytes`, a `ReadOnlySpan<byte>` from a `u8` literal. It suits writing
  wire names without transcoding, like the `HttpHeader` example's `NameBytes` (**HENUM011** on non-string fields or
  values computed at runtime).

### `EnableStaticLookupCache`

**Default:** `false`

Looks the field's property up in a `static readonly` array, indexed by value, instead of a `switch`. It works for fields of any type:

```csharp
[FancyEnum]
[FancyEnumMemberMappingSettings("FriendlyName", EnableStaticLookupCache = true)]
public enum Fruit { /* ... */ }
```

**It allocates memory that's never freed**, just like [`EnableToStringFancyCache`](#enabletostringfancycache): the first use of the property
creates an array with an entry for every member, and every number in a small gap between them, each the size of the field's type
(8 bytes for a string or other reference on 64-bit), plus 24 bytes. Each field has an array of its own, created only when
that field is first used.

It's set per field only; there's no assembly or MSBuild default. These can't use it, and keep the `switch` with a warning (**HENUM018**):

- A field with a value computed at runtime (`StaticMethodSource`), since an array would freeze the first result.
- `ThrowOnNotMatched` when a declared member has no value: there's nothing to put in the array.
- An enum whose values are in more than 8 groups far apart, as above. With `ThrowOnNotMatched`, any gap starts a new group.

`{Field}Bytes` and `TryFormat_{Field}` aren't affected.

### Reserved names

A field can't be named like something FancyEnum or `System.Enum` already generates or defines (`Length`, `Values`,
`IsUnknown`, `ToString`, `HasFlag`, ...). Nor can it generate the same member name as another field does (a field
`LabelBytes` next to a `Label` with `IncludeUtf8Value`). Either is **HENUM014**, and the field is skipped, so the
rest of the enum still compiles.

## Member settings

`[FancyEnumMemberSettings(...)]` on an individual enum member. You can derive your own attribute from it.

#### `ExcludeFromValues`

**Default:** `false`

Leaves the member out of `Values`, `AsSpan`, and `ListFlagMembers`, while it still formats, parses, and keeps its
field mappings. It's meant for composite flags like `All = Read | Write | Execute`. On a `[Flags]` enum it also
silences **HENUM010**, the warning for a member whose value isn't a single bit.

## Member-set settings

A member set is your own attribute class, marked `[FancyEnumMemberSet]`, whose properties each become a field; see
the [README](../README.md#fancyenummemberset--bundle-several-fields-into-one-attribute). The enum using it still
needs `[FancyEnum]` (**HENUM016** warns if it's missing). Each property can be tuned with
`[FancyEnumMemberSetItem(...)]`:

| Setting | What it does |
|---|---|
| `Name` | The field's name, instead of the property's (`[FancyEnumMemberSetItem(Name = "SortOrder")] public int Order`) |
| `Ignore` | Not a field at all: for properties the class uses for something else |
| `DefaultValue` | The value for members that don't set this property, like `NotDefined` for fields |
| `NotDefined` | String properties only: fall back to the member's name instead (`NameOf`, `NameOfLower`, `NameOfUpper`), as for string fields. `DefaultValue` wins if both are set; on a non-string property it's **HENUM012** and ignored |
| `NotMatched` | As for fields |
| `ReturnNullOnNotMatched`, `ThrowOnNotMatched`, `ParseFrom`, `CreateTryFormat`, `IncludeUtf8Value`, `EnableStaticLookupCache` | As for fields |
| `ParseCaseSensitive` | As for fields: inherits the using enum's `ParseCaseSensitive` when not set |

`DefaultValue` and `NotMatched` must be constants of exactly the property's type: `5L`, not `5`, for a `long`. The
exceptions are that anything goes for an `object` property, and `null` for any reference type. A mismatch is
**HENUM012**, and the value is ignored.

Every property that isn't `Ignore`d has to be settable by some member, or it's **HENUM015**. That rules out a type
an attribute can't take (`DateTime`, `int?`, arrays), and a read-only property that no constructor parameter feeds.
Constructor parameters map to properties by matching name (ignoring case) and type, or explicitly with
`[FancyEnumConstructorMapping(nameof(Property))]`. A public constructor parameter that maps to nothing is
**HENUM013**. Inherited public properties count too. Each member-set class is checked once, where it's declared, so
its errors appear even before any enum uses it.

If an enum sets `[FancyEnumMemberMappingSettings]` for the same field name, that wins over the member set's
settings, for that enum only.
