using System.Text;

namespace FancyEnumGenerator;

public sealed partial class FancyEnumSourceGenerator
{
    private const int DirectParserComparisonThreshold = 4;
    /// <summary>The shared parsing helpers, by the alias each enum's file declares for them (named like the type, so it's as unlikely to clash with the consumer's types as the type itself).</summary>
    private const string ParsingHelpersType = "FancyEnumParsingHelpers";
    private const string EnumTypeAlias = "thisEnum";
    private const string CharSpanAlias = "CharSpan";
    private const string ByteSpanAlias = "ByteSpan";
    private const string StringComparisonAlias = "StringComparison";
    /// <summary>The private const holding every declared single-bit flag of a flags enum (see <see cref="HasUndefinedFlagBits"/>).</summary>
    private const string AllDefinedFlagsName = "FancyFlagAllDefined";

    /// <summary>The private method that tells an enum with gaps in its values whether a number is one of them (see <see cref="AppendIsDeclared"/>).</summary>
    private const string IsDeclaredName = "FancyIsDeclared";
    private const string DeclaredBitsName = "FancyDeclaredBits";

    /// <summary>Writes an interpolated string as C# source: culture-invariant numbers, and lower-case bools.</summary>
    private static string Code(CodeStringHandler code) => code.ToString();

    /// <summary>Whether <c>value</c> has any bit that isn't one of the enum's declared flags.</summary>
    private static string HasUndefinedFlagBits(EnumModel model) => $"(({model.UnderlyingType})value & ~{AllDefinedFlagsName}) != 0";

    private static GenResult Emit(EnumModel model, TargetFeatures target)
    {
        // The model has no positions (see EnumModel.WithoutLocations); its extraction diagnostics are reported from the
        // full model, and these ones point at references the full model resolves.
        var diagnostics = new List<DiagnosticInfo>();
        if (model.FullyQualifiedName.Length == 0 || model.HasUnsupportedContainer)
        {
            return new GenResult { EnumName = model.FullyQualifiedName };
        }

        var members = model.Members.GroupBy(static member => member.NumericValue).Select(static group => group.First()).OrderBy(static member => member.NumericValue).ToArray();
        var unknownMember = members.FirstOrDefault(IsUnknownMember);
        var hasUnknown = unknownMember is not null;
        var nonUnknownMembers = members.Where(member => !hasUnknown || member.NumericValue != 0).ToArray();
        var membersAreContiguous = AreContiguous(members);
        var nonUnknownMembersAreContiguous = AreContiguous(nonUnknownMembers);
        var arrayMembers = nonUnknownMembers.Where(static member => !member.ExcludeFromValues).ToArray();
        var firstNonUnknownExpression = nonUnknownMembers.Length > 0 ? $"{EnumTypeAlias}.{nonUnknownMembers[0].Name}" : "default";
        var unknownExpression = hasUnknown ? $"{EnumTypeAlias}.{unknownMember!.Name}" : "default";
        var fields = model.MappingSettings.Select(static setting => setting.FieldName)
            .Concat(model.Members.SelectMany(static member => member.Mappings).Select(static mapping => mapping.FieldName))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static field => field, StringComparer.Ordinal)
            .ToArray();
        var collidingFields = FindCollidingFields(model, fields, diagnostics, out var fieldMemberNames);
        if (collidingFields.Count > 0)
        {
            fields = fields.Where(field => !collidingFields.Contains(field)).ToArray();
        }
        var enumParserMembers = new List<(EnumMemberModel Member, string Token)>();
        var fieldFormatLengths = new List<(string Name, int Length)>();
        var longestCharLength = 0;
        var arrayType = $"{model.GeneratedName}Array";
        // The static extension properties forward to constants of the same name in this same class (see the end of it).
        var metadataType = $"{model.GeneratedName}FancyEnumExtensions";
        var valuesInitializer = string.Join(", ", arrayMembers.Select(member => $"{EnumTypeAlias}.{member.Name}"));
        var hasValues = arrayMembers.Length > 0;
        // The [InlineArray] struct backs ListFlagMembers on flags enums and ValuesType = InlineArray, and nothing else.
        var createInlineArrayType = !model.NoInlineArray && hasValues && (model.IsFlags || model.ValuesType == FancyEnumValuesType.InlineArray);
        // A span over constant elements compiles to static data in the assembly: for 1-byte types on every target, for
        // wider ones only where RuntimeHelpers.CreateSpan exists (.NET 7+). Anywhere else it would allocate an array
        // on every access, so it isn't generated there.
        var spanNeedsCreateSpan = model.UnderlyingType is not ("byte" or "sbyte");
        AppendValuesTypeDiagnostics(model, target, hasValues, spanNeedsCreateSpan, diagnostics);
        var usesByteSpan = model.CreateByteParsing || model.CreateIsValidPrefix || model.MappingSettings.Any(static settings => settings.IncludeUtf8Value);
        var enumCref = $"<see cref=\"{model.FullyQualifiedName}\"/>";
        var lengthDoc = "The number of distinct declared values, including the Unknown member (members sharing a numeric value count once).";
        var longestCharLengthDoc = model.IsFlags
            ? "The length of the longest string <c>ToStringFancy()</c> can return (every flag set, with a one-character separator): a safe <c>TryFormat</c> buffer size."
            : "The length of the longest string <c>ToStringFancy()</c> can return: a safe <c>TryFormat</c> buffer size.";
        var firstNonUnknownDoc = hasUnknown
            ? $"The lowest-valued member other than <c>{unknownMember!.Name}</c>."
            : "The lowest-valued member.";
        var writer = new CodeWriter(FancyEnumNewFile);
        writer.AppendLine($"using {EnumTypeAlias} = {model.FullyQualifiedName};");
        writer.AppendLine($"using {CharSpanAlias} = global::System.ReadOnlySpan<char>;");
        if (usesByteSpan)
        {
            writer.AppendLine($"using {ByteSpanAlias} = global::System.ReadOnlySpan<byte>;");
        }
        writer.AppendLine($"using {StringComparisonAlias} = global::System.StringComparison;");
        writer.AppendLine(ParsingHelpersAliasLine);
        // AsSpan/SequenceEqual/Equals(span, StringComparison) are MemoryExtensions extension methods, so they need
        // it in scope; consumers can't be assumed to have `using System;` (e.g. ImplicitUsings off). `using static`
        // imports only that class's members, never System's type names, so it can't clash with the consumer's types.
        writer.AppendLine("using static global::System.MemoryExtensions;");
        if (model.Namespace.Length > 0)
        {
            writer.AppendLine($"namespace {model.Namespace};");
        }

        if (createInlineArrayType)
        {
            writer.AppendLine("#if NET8_0_OR_GREATER");
            var returnedBy = string.Join("/", new[] { model.ValuesType == FancyEnumValuesType.InlineArray ? "<c>Values</c>" : null, model.IsFlags ? "<c>ListFlagMembers</c>" : null }.Where(static name => name is not null));
            writer.AppendLine($"/// <summary>A fixed-size inline buffer of {arrayMembers.Length} {enumCref} values, as returned by {returnedBy}: a value type, so no heap allocation. Index it, <c>foreach</c> over it, or convert it to a span.</summary>");
            // Fully qualified, not aliased: the struct this attribute marks is named {Enum}Array, so an enum called Inline
            // would generate an InlineArray type that shadows any alias of that name.
            writer.AppendLine($"[global::System.Runtime.CompilerServices.InlineArray({arrayMembers.Length})]");
            using (var arrayWriter = writer.StartBraced($"{model.Accessibility} struct {arrayType}"))
            {
                arrayWriter.AppendLine($"private {model.FullyQualifiedName} _element0;");
            }
            writer.AppendLine("#endif");
        }

        writer.AppendLine($"/// <summary>FancyEnum-generated extension members, and compile-time constants, for {enumCref}.</summary>");
        var classMembers = new PrivateMembers(fieldMemberNames);
        var isDeclaredName = classMembers.FreeName(IsDeclaredName);
        if (nonUnknownMembers.Length > 0 && !nonUnknownMembersAreContiguous)
        {
            classMembers.Add(classWriter => AppendIsDeclared(classWriter, model, nonUnknownMembers, isDeclaredName, classMembers.FreeName(DeclaredBitsName)));
        }
        // Partial, so consumers can add their own members (extension blocks included) to the same class, reachable through
        // the same using directive as the generated ones.
        using (var classWriter = writer.StartBraced($"{model.Accessibility} static partial class {model.GeneratedName}FancyEnumExtensions"))
        {
            if (model.IsFlags && members.Any(member => IsSingleBit(member.NumericValue, model.UnderlyingType)))
            {
                // Every declared single-bit flag, OR'd together: a value with any other bit set isn't a combination of
                // declared flags, so the flags formatters (ToStringFancy, TryFormat) render it as "".
                var definedFlags = string.Join(" | ", members.Where(member => IsSingleBit(member.NumericValue, model.UnderlyingType)).Select(static member => $"{EnumTypeAlias}.{member.Name}"));
                classWriter.AppendLine($"private const {model.UnderlyingType} {AllDefinedFlagsName} = ({model.UnderlyingType})({definedFlags});");
            }
            if (model.ValuesType == FancyEnumValuesType.StaticCollection && hasValues)
            {
                // The one array StaticCollection costs, created once. Span and InlineArray need no static field.
                classWriter.AppendLine($"private static readonly {model.FullyQualifiedName}[] s_values = [{valuesInitializer}];");
            }

            using (var valueExtension = classWriter.StartBraced($"extension({model.FullyQualifiedName} value)"))
            {
                AppendDoc(valueExtension, $"This value as its underlying <c>{model.UnderlyingType}</c>.");
                valueExtension.AppendLine($"public {model.UnderlyingType} AsUnderlying => ({model.UnderlyingType})value;");
                if (model.IsFlags)
                {
                    AppendDoc(valueExtension,
                        "Whether every bit of <paramref name=\"flag\"/> is set on this value: a non-boxing equivalent of <c>Enum.HasFlag</c>.",
                        "<see langword=\"true\"/> if <c>(value &amp; flag) == flag</c>.",
                        ("flag", "The flag (or combination of flags) to test for."));
                    valueExtension.AppendLine($"public bool HasFlagFancy({model.FullyQualifiedName} flag) => (({model.UnderlyingType})value & ({model.UnderlyingType})flag) == ({model.UnderlyingType})flag;");
                    if (createInlineArrayType)
                    {
                        valueExtension.AppendLine("#if NET8_0_OR_GREATER");
                        AppendListFlagMembers(valueExtension, model, arrayMembers, arrayType);
                        valueExtension.AppendLine("#endif");
                    }
                }
                longestCharLength = AppendDefaultStringProperties(valueExtension, model, target, members, diagnostics, enumParserMembers, classMembers);
                if (hasUnknown)
                {
                    AppendDoc(valueExtension, $"Whether this value is <c>{unknownMember!.Name}</c> or isn't any declared member.");
                    if (nonUnknownMembers.Length == 0)
                    {
                        valueExtension.AppendLine("public bool IsUnknown => true;");
                    }
                    else if (nonUnknownMembersAreContiguous)
                    {
                        valueExtension.AppendLine(Code($"public bool IsUnknown => ({model.UnderlyingType})value < ({model.UnderlyingType}){nonUnknownMembers[0].NumericValue} || ({model.UnderlyingType})value > ({model.UnderlyingType}){nonUnknownMembers[^1].NumericValue};"));
                    }
                    else
                    {
                        valueExtension.AppendLine($"public bool IsUnknown => !{isDeclaredName}(({model.UnderlyingType})value);");
                    }
                    AppendDoc(valueExtension, "This value, or <c>FirstNonUnknown</c> if <c>IsUnknown</c>.");
                    valueExtension.AppendLine($"public {model.FullyQualifiedName} ValueOrDefaultIfUnknown => value.IsUnknown ? {firstNonUnknownExpression} : value;");
                    AppendDoc(valueExtension, "<c>ValueOrDefaultIfUnknown</c> as its underlying numeric value.");
                    valueExtension.AppendLine($"public {model.UnderlyingType} AsUnderlyingNonUnknown => value.IsUnknown ? ({model.UnderlyingType}){firstNonUnknownExpression} : ({model.UnderlyingType})value;");
                    if (model.IsFlags)
                    {
                        AppendIsUnknownAndNotCombined(valueExtension, model, members, unknownMember);
                    }
                }
                foreach (var field in fields)
                {
                    AppendMappingProperty(valueExtension, model, members, field, target, diagnostics, fieldFormatLengths, classMembers);
                }
            }

            using (var staticExtension = classWriter.StartBraced($"extension({model.FullyQualifiedName})"))
            {
                AppendDoc(staticExtension, lengthDoc);
                staticExtension.AppendLine($"public static int Length => {metadataType}.Length;");
                AppendDoc(staticExtension, longestCharLengthDoc);
                staticExtension.AppendLine($"public static int LongestCharLength => {metadataType}.LongestCharLength;");
                foreach (var fieldFormatLength in fieldFormatLengths)
                {
                    AppendDoc(staticExtension, FieldLongestCharLengthDoc(fieldFormatLength.Name));
                    staticExtension.AppendLine($"public static int {fieldFormatLength.Name}_LongestCharLength => {metadataType}.{fieldFormatLength.Name}_LongestCharLength;");
                }
                AppendDoc(staticExtension, firstNonUnknownDoc);
                staticExtension.AppendLine($"public static {model.FullyQualifiedName} FirstNonUnknown => {metadataType}.FirstNonUnknown;");

                var unknownDoc = hasUnknown ? $"<c>{unknownMember!.Name}</c>" : "<see langword=\"default\"/>";
                var flagsMaskExists = model.IsFlags && members.Any(member => IsSingleBit(member.NumericValue, model.UnderlyingType));
                var combinationsDoc = flagsMaskExists ? " (or a combination of declared flags)" : "";
                AppendDoc(staticExtension,
                    $"Converts a numeric value to the enum, returning {unknownDoc} if it isn't a declared member{combinationsDoc}. Unlike a cast, the result is always a declared member{combinationsDoc}.",
                    null,
                    ("underlying", "The numeric value to convert."));
                using (var fromUnderlyingWriter = staticExtension.StartBraced($"public static {model.FullyQualifiedName} FromUnderlying({model.UnderlyingType} underlying)"))
                {
                    if (flagsMaskExists)
                    {
                        // A combination of declared flags (0 included) is valid as is; only other values need the lookup below.
                        fromUnderlyingWriter.AppendSimpleIf($"(underlying & ~{AllDefinedFlagsName}) == 0", $"return ({EnumTypeAlias})underlying;");
                    }
                    if (members.Length == 0)
                    {
                        fromUnderlyingWriter.AppendLine($"return {unknownExpression};");
                    }
                    else if (membersAreContiguous || nonUnknownMembersAreContiguous)
                    {
                        // If only Unknown stands apart, it needs no check of its own: anything outside the range returns it anyway.
                        var range = membersAreContiguous ? members : nonUnknownMembers;
                        fromUnderlyingWriter.AppendSimpleIf(Code($"underlying >= ({model.UnderlyingType}){range[0].NumericValue} && underlying <= ({model.UnderlyingType}){range[^1].NumericValue}"), $"return ({EnumTypeAlias})underlying;");
                        fromUnderlyingWriter.AppendLine($"return {unknownExpression};");
                    }
                    else if (nonUnknownMembers.Length == 0)
                    {
                        fromUnderlyingWriter.AppendLine($"return {unknownExpression};");
                    }
                    else
                    {
                        fromUnderlyingWriter.AppendLine($"return {isDeclaredName}(underlying) ? ({EnumTypeAlias})underlying : {unknownExpression};");
                    }
                }


                AppendDoc(staticExtension,
                    $"Like <c>FromUnderlying</c>, but returns <c>FirstNonUnknown</c> instead when the value isn't a declared member{combinationsDoc} (or is the Unknown member).",
                    null,
                    ("underlying", "The numeric value to convert."));
                if (!hasUnknown && members.Length > 0 && members[0].NumericValue == 0)
                {
                    staticExtension.AppendLine($"public static {model.FullyQualifiedName} FromUnderlyingNonUnknown({model.UnderlyingType} underlying) => FromUnderlying(underlying);");
                }
                else
                {
                    using var fromUnderlyingNonUnknownWriter = staticExtension.StartBraced($"public static {model.FullyQualifiedName} FromUnderlyingNonUnknown({model.UnderlyingType} underlying)");
                    if (flagsMaskExists)
                    {
                        fromUnderlyingNonUnknownWriter.AppendSimpleIf($"underlying != 0 && (underlying & ~{AllDefinedFlagsName}) == 0", $"return ({EnumTypeAlias})underlying;");
                    }
                    if (nonUnknownMembers.Length == 0)
                    {
                        fromUnderlyingNonUnknownWriter.AppendLine($"return {firstNonUnknownExpression};");
                    }
                    else if (nonUnknownMembersAreContiguous)
                    {
                        fromUnderlyingNonUnknownWriter.AppendSimpleIf(Code($"underlying >= ({model.UnderlyingType}){nonUnknownMembers[0].NumericValue} && underlying <= ({model.UnderlyingType}){nonUnknownMembers[^1].NumericValue}"), $"return ({EnumTypeAlias})underlying;");
                        fromUnderlyingNonUnknownWriter.AppendLine($"return {firstNonUnknownExpression};");
                    }
                    else
                    {
                        fromUnderlyingNonUnknownWriter.AppendLine($"return {isDeclaredName}(underlying) ? ({EnumTypeAlias})underlying : {firstNonUnknownExpression};");
                    }
                }

                if (model.GenerateParseMethods)
                {
                    AppendParserOverloads(staticExtension, model, enumParserMembers, "TryParseFancy", "enum names/default values", "a member's name or its <c>ToStringFancy()</c> string", model.ParseCaseSensitive, diagnostics, target.HasSaturatingNarrow, classMembers, includeBytePrefixParser: model.CreateIsValidPrefix);
                    var parseMethodName = hasUnknown ? "ParseOrUnknown" : "ParseOrDefault";
                    var parseFallback = hasUnknown ? unknownExpression : firstNonUnknownExpression;
                    var parseFallbackDoc = hasUnknown ? $"<c>{unknownMember!.Name}</c>" : "<c>FirstNonUnknown</c>";
                    foreach (var (spanType, encoding) in model.CreateByteParsing ? new[] { (CharSpanAlias, "text"), (ByteSpanAlias, "UTF-8 bytes") } : new[] { (CharSpanAlias, "text") })
                    {
                        var parseSummary = $"<c>TryParseFancy</c>, returning {parseFallbackDoc} instead of failing.";
                        AppendDoc(staticExtension, parseSummary, null, ("input", $"The {encoding} to parse."));
                        staticExtension.AppendLine($"public static {model.FullyQualifiedName} {parseMethodName}({spanType} input) => {EnumTypeAlias}.TryParseFancy(input, out var result) ? result : {parseFallback};");
                        AppendDoc(staticExtension, parseSummary, null, ("input", $"The {encoding} to parse."), ("ignoreCase", "Whether to ignore ASCII case."));
                        staticExtension.AppendLine($"public static {model.FullyQualifiedName} {parseMethodName}({spanType} input, bool ignoreCase) => {EnumTypeAlias}.TryParseFancy(input, ignoreCase, out var result) ? result : {parseFallback};");
                    }
                }
                if (hasValues)
                {
                    AppendValuesAndAsSpan(staticExtension, model, arrayMembers, arrayType, valuesInitializer, spanNeedsCreateSpan);
                }

                if (model.GenerateParseMethods)
                {
                    foreach (var settings in model.MappingSettings.Where(settings => settings.ParseFrom && !collidingFields.Contains(settings.FieldName)))
                    {
                        AppendParsers(staticExtension, model, members, settings, diagnostics, target.HasSaturatingNarrow, classMembers);
                    }
                }
            }

            // Private helpers the parsers above delegate to. They live at class level, outside the extension blocks.
            foreach (var classMember in classMembers.Writers)
            {
                classMember(classWriter);
            }

            // The same values as the static extension properties above (Fruit.Length, ...), as real constants, for where
            // C# requires one: const fields, attribute arguments, case labels. Extension members can't be const, so the
            // properties forward here. A const and an extension property may share a name in one class, so they do.
            // Emitted last, because LongestCharLength and the per-field lengths are only known once the members above
            // have been generated.
            AppendDoc(classWriter, $"{lengthDoc} {ConstantDocSuffix}");
            classWriter.AppendLine($"public const int Length = {members.Length};");
            AppendDoc(classWriter, $"{longestCharLengthDoc} {ConstantDocSuffix}");
            classWriter.AppendLine($"public const int LongestCharLength = {longestCharLength};");
            foreach (var fieldFormatLength in fieldFormatLengths)
            {
                AppendDoc(classWriter, $"{FieldLongestCharLengthDoc(fieldFormatLength.Name)} {ConstantDocSuffix}");
                classWriter.AppendLine($"public const int {fieldFormatLength.Name}_LongestCharLength = {fieldFormatLength.Length};");
            }
            AppendDoc(classWriter, $"{firstNonUnknownDoc} {ConstantDocSuffix}");
            // A const, not a static readonly: enum values are compile-time constants, so this keeps the default output free
            // of static state (no field, no type initialization) and lets consumers use it in constant contexts.
            classWriter.AppendLine($"public const {model.FullyQualifiedName} FirstNonUnknown = {firstNonUnknownExpression};");
        }

        return new GenResult
        {
            FileName = $"{model.HintName}.FancyEnum{(model.UseGeneratedFileSuffix ? ".g" : "")}.cs",
            EnumName = model.FullyQualifiedName,
            SourceCode = WithoutUnusedHelpersAlias(writer.AsString()),
            Diagnostics = diagnostics.ToEquatableArray()
        };
    }

    /// <summary>
    /// Writes an XML doc comment for a generated member. Every public generated member gets one, so a consumer
    /// building with GenerateDocumentationFile + TreatWarningsAsErrors doesn't fail on CS1591 in our output. When
    /// any parameter is documented, all of them must be (CS1573), so callers pass every parameter or none.
    /// </summary>
    private static void AppendDoc(CodeWriter.BracedWriter writer, string summary, string? returns = null, params (string Name, string Text)[] parameters)
    {
        writer.AppendLine($"/// <summary>{summary}</summary>");
        foreach (var (name, text) in parameters)
        {
            writer.AppendLine($"/// <param name=\"{name}\">{text}</param>");
        }
        if (returns is not null)
        {
            writer.AppendLine($"/// <returns>{returns}</returns>");
        }
    }

    /// <summary>
    /// Private members to write at class level, outside the extension blocks. A field's generated members can have any name,
    /// so ask <see cref="FreeName"/> for each private one: what the generator needs internally should never break a field.
    /// </summary>
    private sealed class PrivateMembers(ICollection<string> fieldMemberNames)
    {
        public List<Action<CodeWriter.BracedWriter>> Writers { get; } = [];

        public void Add(Action<CodeWriter.BracedWriter> writer) => Writers.Add(writer);

        /// <summary><paramref name="name"/>, with underscores added until no field's member has it. The same name always gets the same answer.</summary>
        public string FreeName(string name)
        {
            while (fieldMemberNames.Contains(name))
            {
                name += "_";
            }
            return name;
        }
    }

    /// <summary>The private method that parses with or without ignoring case, for the public parser <paramref name="methodName"/>.</summary>
    private static string ParserModeName(PrivateMembers classMembers, string methodName, bool ignoreCase) =>
        classMembers.FreeName($"{methodName}{(ignoreCase ? "CaseInsensitive" : "CaseSensitive")}");

    /// <summary>
    /// Member names a mapped field may not generate. Reserved unconditionally, not only when the matching option is on,
    /// so turning an option on later can never break an existing field.
    /// </summary>
    private static readonly Dictionary<string, string> ReservedMemberNames = new(StringComparer.Ordinal)
    {
        ["AsUnderlying"] = "FancyEnum", ["HasFlagFancy"] = "FancyEnum", ["ListFlagMembers"] = "FancyEnum",
        ["ToStringFancy"] = "FancyEnum", ["DirectToStringFancy"] = "FancyEnum", ["TryFormat"] = "FancyEnum",
        ["IsUnknown"] = "FancyEnum", ["IsUnknownAndNotCombined"] = "FancyEnum", ["ValueOrDefaultIfUnknown"] = "FancyEnum", ["AsUnderlyingNonUnknown"] = "FancyEnum",
        ["Length"] = "FancyEnum", ["LongestCharLength"] = "FancyEnum",
        ["FirstNonUnknown"] = "FancyEnum", ["FromUnderlying"] = "FancyEnum", ["FromUnderlyingNonUnknown"] = "FancyEnum",
        ["TryParseFancy"] = "FancyEnum", ["IsValidPrefixFancy"] = "FancyEnum", ["ParseOrUnknown"] = "FancyEnum",
        ["ParseOrDefault"] = "FancyEnum", ["Values"] = "FancyEnum", ["AsSpan"] = "FancyEnum",
        ["s_values"] = "FancyEnum", ["s_valuesInitialized"] = "FancyEnum", [AllDefinedFlagsName] = "FancyEnum",
        // Real instance members of every enum: an extension member with one of these names could never be called.
        ["ToString"] = "System.Enum", ["Equals"] = "System.Enum", ["GetHashCode"] = "System.Enum", ["GetType"] = "System.Enum",
        ["HasFlag"] = "System.Enum", ["CompareTo"] = "System.Enum", ["GetTypeCode"] = "System.Enum",
    };

    /// <summary>
    /// Reports (HENUM014) and returns the fields that would generate a member clashing with a reserved name or with a
    /// member another field generates - either would otherwise be a compile error inside the generated file.
    /// <paramref name="memberNames"/> gets the names of every member the fields generate, for <see cref="PrivateMembers"/>.
    /// </summary>
    private static HashSet<string> FindCollidingFields(EnumModel model, string[] fields, List<DiagnosticInfo> diagnostics, out ICollection<string> memberNames)
    {
        var colliding = new HashSet<string>(StringComparer.Ordinal);
        var generatedBy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var settings = model.MappingSettings.FirstOrDefault(setting => setting.FieldName == field);
            var propertyName = field.ToSafeCSharpIdentifier();
            var formatName = field.ToPascalCaseCSharpIdentifier();
            var names = new List<string> { propertyName };
            if (settings?.IncludeUtf8Value == true)
            {
                names.Add($"{propertyName}Bytes");
            }
            if (settings?.CreateTryFormat == true)
            {
                names.Add($"TryFormat_{formatName}");
                names.Add($"{formatName}_LongestCharLength");
            }
            if (settings?.ParseFrom == true)
            {
                names.Add($"TryParseFrom_{propertyName}");
            }

            foreach (var name in names)
            {
                string? reason = null;
                if (ReservedMemberNames.TryGetValue(name, out var reservedBy))
                {
                    reason = $"{reservedBy} already defines";
                }
                else if (generatedBy.TryGetValue(name, out var otherField))
                {
                    reason = $"field '{otherField}' also generates";
                }
                else
                {
                    generatedBy[name] = field;
                    continue;
                }
                var location = model.Members.FirstOrDefault(member => member.Mappings.Any(mapping => mapping.FieldName == field))?.Location ?? settings?.Location;
                diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.ReservedFieldName, location, model.FullyQualifiedName, field, name, reason));
                colliding.Add(field);
                break;
            }
        }
        memberNames = generatedBy.Keys;
        return colliding;
    }

    private const string ConstantDocSuffix = "A compile-time constant, for where C# requires one (<c>const</c> fields, attribute arguments, <c>case</c> labels); the same value is also a static extension property on the enum.";

    private const string ValuesDocPrefix = "Every declared member except the Unknown member and any marked <c>ExcludeFromValues</c>, in numeric order";
    private const string SpanLimitationsDoc = "A ref struct, so it can't be stored in a field or kept across an <c>await</c>.";

    private static string FieldLongestCharLengthDoc(string formatName) =>
        $"The length of the longest string <c>TryFormat_{formatName}</c> can write: a safe buffer size for it.";

    /// <summary>Escapes arbitrary text (e.g. a user-supplied field name) for inclusion in a generated XML doc comment.</summary>
    /// <remarks>Field names are nearly always plain identifiers, so the common case is one scan and no allocation.</remarks>
    private static string XmlDoc(string text)
    {
        var index = text.IndexOfAny(XmlDocSpecialCharacters);
        if (index < 0)
        {
            return text;
        }
        var builder = new StringBuilder(text.Length + 8).Append(text, 0, index);
        for (; index < text.Length; index++)
        {
            var character = text[index];
            _ = character switch
            {
                '&' => builder.Append("&amp;"),
                '<' => builder.Append("&lt;"),
                '>' => builder.Append("&gt;"),
                _ => builder.Append(character)
            };
        }
        return builder.ToString();
    }

    private static readonly char[] XmlDocSpecialCharacters = ['&', '<', '>'];

    private static void AppendListFlagMembers(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] arrayMembers, string arrayType)
    {
        var flags = InBitOrder(arrayMembers.Where(member => IsSingleBit(member.NumericValue, model.UnderlyingType))).ToArray();
        AppendDoc(writer,
            "Lists the distinct single-bit flags set on this value, in bit order, without allocating. Zero, composite members, members excluded from <c>Values</c>, and undefined bits are omitted, so this is not a validity check.",
            null,
            ("values", "Receives the set flags; only the first <paramref name=\"length\"/> elements are meaningful."),
            ("length", "Receives the number of flags written to <paramref name=\"values\"/>."));
        using var methodWriter = writer.StartBraced($"public void ListFlagMembers(out {arrayType} values, out int length)");
        methodWriter.AppendLine("values = default;");
        methodWriter.AppendLine("length = 0;");
        if (flags.Length == 0)
        {
            return;
        }
        // Not the same as FancyFlagAllDefined, which includes the flags left out of Values.
        var (unsignedType, suffix) = UnsignedCounterpart(model);
        var listed = Code($"0x{flags.Aggregate(0UL, static (bits, flag) => bits | UnsignedBits(flag.NumericValue)) & BitsMask(model):X}{suffix}");
        methodWriter.WriteComment("The bits of the flags to list.");
        methodWriter.AppendLine($"var bits = unchecked(({unsignedType})value) & {listed};");
        using (var allWriter = methodWriter.StartBraced($"if (bits == {listed})"))
        {
            allWriter.AppendLine($"global::System.ReadOnlySpan<{model.FullyQualifiedName}> all = [{string.Join(", ", flags.Select(static flag => $"{EnumTypeAlias}.{flag.Name}"))}];");
            allWriter.AppendLine("all.CopyTo(values);");
            allWriter.AppendLine("length = all.Length;");
            allWriter.AppendLine("return;");
        }
        // Once around per set flag. An if per declared flag is a branch each, which varied input mispredicts.
        using var loopWriter = methodWriter.StartBraced("while (bits != 0)");
        loopWriter.WriteComment("The lowest set bit, then clear it.");
        loopWriter.AppendLine($"values[length++] = unchecked(({EnumTypeAlias})(bits & (0{suffix} - bits)));");
        loopWriter.AppendLine("bits &= bits - 1;");
    }

    /// <summary>
    /// Flags enums only: <c>IsUnknown</c>, except that a combination of declared flags (say <c>Read | Write</c>, which
    /// isn't itself a declared member) doesn't count as unknown.
    /// </summary>
    /// <remarks>
    /// A value with no bits outside the declared flags is a combination of them, so it's unknown only if it's the
    /// Unknown member itself (0). A value with other bits set is almost always unknown, except for a declared member
    /// whose bits no single-bit flag covers (<c>Weird = 24</c> with no 8 or 16 flag), so that rare case defers to
    /// <c>IsUnknown</c>. The common path is one bit test.
    /// </remarks>
    private static void AppendIsUnknownAndNotCombined(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, EnumMemberModel unknownMember)
    {
        AppendDoc(writer, $"Whether this value is <c>{unknownMember.Name}</c>, or is neither a declared member nor a combination of declared flags. Unlike <c>IsUnknown</c>, a combination such as two flags OR'd together isn't unknown.");
        var hasSingleBitFlags = members.Any(member => IsSingleBit(member.NumericValue, model.UnderlyingType));
        writer.AppendLine(hasSingleBitFlags
            ? $"public bool IsUnknownAndNotCombined => {HasUndefinedFlagBits(model)} ? value.IsUnknown : value == {EnumTypeAlias}.{unknownMember.Name};"
            : "public bool IsUnknownAndNotCombined => value.IsUnknown;"); // no single-bit flags, so nothing combines
    }

    /// <summary>
    /// Single-bit flags from the lowest bit to the highest. A signed enum's sign-bit flag is negative, so it goes last
    /// rather than first, matching <c>Enum.ToString()</c>, which orders flags by their unsigned bit pattern.
    /// </summary>
    private static IEnumerable<EnumMemberModel> InBitOrder(IEnumerable<EnumMemberModel> flags) =>
        flags.OrderBy(static member => member.NumericValue < 0).ThenBy(static member => member.NumericValue);

    /// <summary>The unsigned type that enum's bits are handled as, and its literals' suffix: <c>ulong</c> for 64-bit enums, else <c>uint</c>.</summary>
    private static (string Type, string Suffix) UnsignedCounterpart(EnumModel model) => model.UnderlyingType is "long" or "ulong" ? ("ulong", "UL") : ("uint", "U");

    /// <summary>The bits an enum value can have once it's <see cref="UnsignedCounterpart"/>: a negative one is sign-extended to all 32 or 64.</summary>
    private static ulong BitsMask(EnumModel model) => model.UnderlyingType switch
    {
        "byte" or "sbyte" => byte.MaxValue,
        "short" or "ushort" => ushort.MaxValue,
        "int" or "uint" => uint.MaxValue,
        _ => ulong.MaxValue
    };

    private static ulong UnsignedBits(decimal value) => value < 0 ? unchecked((ulong)(long)value) : (ulong)value;

    /// <summary>A value's distance above <paramref name="lowest"/>, as an unsigned number, so that a value below it wraps to far above the highest.</summary>
    private static string OffsetFrom(EnumModel model, decimal lowest)
    {
        var (type, suffix) = UnsignedCounterpart(model);
        var lowestBits = UnsignedBits(lowest) & (type == "uint" ? uint.MaxValue : ulong.MaxValue);
        return lowestBits == 0 ? $"unchecked(({type})value)" : Code($"unchecked(({type})value - {lowestBits}{suffix})");
    }

    /// <summary>The fewest members worth a bitmap; fewer are a couple of comparisons.</summary>
    private const int BitmapThreshold = 4;

    /// <summary>The most values a bitmap may span per member: 64 bits, which is about the size of the comparison it replaces.</summary>
    private const int BitmapSpanPerMember = 64;

    /// <summary>
    /// Whether a number is a declared member other than Unknown, for an enum whose values have gaps (one without gaps is a
    /// range check). When the values are close enough together, each number from the lowest to the highest is a bit, in a
    /// constant if 64 are enough and otherwise in static data: a range check and a lookup, where a pattern over the members
    /// compiles to a binary search, whose branches varied input mispredicts.
    /// </summary>
    private static void AppendIsDeclared(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, string isDeclaredName, string declaredBitsName)
    {
        var lowest = members[0].NumericValue;
        var span = members[^1].NumericValue - lowest + 1;
        if (members.Length < BitmapThreshold || span > (decimal)BitmapSpanPerMember * members.Length)
        {
            writer.AppendLine($"private static bool {isDeclaredName}({model.UnderlyingType} value) => ({EnumTypeAlias})value is {string.Join(" or ", members.Select(static member => $"{EnumTypeAlias}.{member.Name}"))};");
            return;
        }

        var offset = OffsetFrom(model, lowest);
        var offsets = members.Select(member => (int)(member.NumericValue - lowest)).ToList();
        if (span > 64)
        {
            var bytes = new byte[((int)span + 7) / 8];
            foreach (var bit in offsets)
            {
                bytes[bit / 8] |= (byte)(1 << (bit % 8));
            }
            writer.WriteComment(Code($"One bit per number from {lowest} to {members[^1].NumericValue}, set if a member has that value."));
            writer.AppendLine($"private static global::System.ReadOnlySpan<byte> {declaredBitsName} => [{string.Join(", ", bytes)}];");
        }
        writer.AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
        using var methodWriter = writer.StartBraced($"private static bool {isDeclaredName}({model.UnderlyingType} value)");
        methodWriter.AppendLine($"var offset = {offset};");
        if (span > 64)
        {
            methodWriter.AppendLine(Code($"return offset < {(int)span} && (({declaredBitsName}[(int)(offset >> 3)] >> (int)(offset & 7)) & 1) != 0;"));
        }
        else
        {
            var bits = offsets.Aggregate(0UL, static (bits, bit) => bits | (1UL << bit));
            methodWriter.WriteComment(Code($"One bit per number from {lowest} to {members[^1].NumericValue}, set if a member has that value."));
            methodWriter.AppendLine(Code($"return offset < {(int)span} && ((0x{bits:X}UL >> (int)offset) & 1) != 0;"));
        }
    }

    private static bool AreContiguous(EnumMemberModel[] members) => members.Length > 0 && members.Zip(members.Skip(1), static (left, right) => right.NumericValue - left.NumericValue).All(static difference => difference == 1);

    private static int AppendDefaultStringProperties(CodeWriter.BracedWriter writer, EnumModel model, TargetFeatures target, EnumMemberModel[] members, List<DiagnosticInfo> diagnostics, List<(EnumMemberModel Member, string Token)> enumParserMembers, PrivateMembers classMembers)
    {
        var values = new Dictionary<EnumMemberModel, (string Expression, string Text)>();
        foreach (var member in members)
        {
            enumParserMembers.Add((member, member.Name));
            var customValue = member.Mappings.FirstOrDefault(mapping => mapping.FieldName == model.DefaultToStringCustomField && mapping.ReturnType == "string")?.StringValue;
            var memberNameExpression = $"nameof({EnumTypeAlias}.{member.Name})";
            // DescriptionAttribute/DisplayAttribute/EnumMemberAttribute/JsonStringEnumMemberNameAttribute all
            // follow the same shape: read an optional well-known-attribute-derived string, falling back to the
            // member's own name (via nameof, so a later rename keeps the fallback in sync) when absent.
            var wellKnownAttributeText = model.DefaultToStringBehavior switch
            {
                FancyEnumDefaultToStringBehavior.DescriptionAttribute => member.Description,
                FancyEnumDefaultToStringBehavior.DisplayAttribute => member.DisplayName,
                FancyEnumDefaultToStringBehavior.EnumMemberAttribute => member.EnumMemberValue,
                FancyEnumDefaultToStringBehavior.JsonStringEnumMemberNameAttribute => member.JsonStringEnumMemberName,
                _ => null
            };
            var isWellKnownAttributeBehavior = model.DefaultToStringBehavior is FancyEnumDefaultToStringBehavior.DescriptionAttribute
                or FancyEnumDefaultToStringBehavior.DisplayAttribute
                or FancyEnumDefaultToStringBehavior.EnumMemberAttribute
                or FancyEnumDefaultToStringBehavior.JsonStringEnumMemberNameAttribute;
            string? text = model.DefaultToStringBehavior switch
            {
                FancyEnumDefaultToStringBehavior.NameOf => member.Name,
                FancyEnumDefaultToStringBehavior.NameOfLower => member.Name.ToLowerInvariant(),
                FancyEnumDefaultToStringBehavior.NameOfUpper => member.Name.ToUpperInvariant(),
                FancyEnumDefaultToStringBehavior.CustomFieldRequired or FancyEnumDefaultToStringBehavior.CustomFieldFallback => customValue,
                _ when isWellKnownAttributeBehavior => wellKnownAttributeText ?? member.Name,
                _ => member.Name
            };
            if (text is null && model.DefaultToStringBehavior == FancyEnumDefaultToStringBehavior.CustomFieldRequired)
            {
                diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.MissingCustomStringMapping, member.Location, model.FullyQualifiedName, member.Name, model.DefaultToStringCustomField ?? ""));
                continue;
            }
            var useNameOf = model.DefaultToStringBehavior == FancyEnumDefaultToStringBehavior.NameOf
                || model.DefaultToStringBehavior == FancyEnumDefaultToStringBehavior.CustomFieldFallback && text is null
                || isWellKnownAttributeBehavior && wellKnownAttributeText is null;
            values[member] = (useNameOf ? memberNameExpression : (text ?? member.Name).ToCSharpStringLiteral(), text ?? member.Name);
            enumParserMembers.Add((member, text ?? member.Name));
        }

        var cacheLayout = model.EnableToStringFancyCache ? PlanLookup(model, members, target, fillGaps: true) : null;
        var useCache = cacheLayout is not null && values.Count > 0;
        if (cacheLayout is null && members.Length > 0 && model.EnableToStringFancyCacheIsOnEnum)
        {
            diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.LookupCacheUnavailable, model.Location, $"Enum '{model.FullyQualifiedName}'", ScatteredValues(target)));
        }
        if (!model.IsFlags)
        {
            AppendDoc(writer,
                $"This member's string form ({DescribeToStringBehavior(model)}), {(useCache ? "from an array created on first use and kept for the life of the app" : "with no allocation or reflection")}.",
                "The member's string, or an empty string if this value isn't a declared member.");
        }
        if (useCache)
        {
            var strings = values.ToDictionary(static value => value.Key, static value => value.Value.Expression);
            AppendCachedLookup(writer, model, cacheLayout!, model.IsFlags ? "string?" : "string", model.IsFlags ? "string? DirectToStringFancy()" : "string ToStringFancy()", !model.IsFlags, "ToStringFancy", strings, model.IsFlags ? "null" : "string.Empty", classMembers);
        }
        else using (var switchWriter = writer.StartSwitchValue(model.IsFlags ? "private string? DirectToStringFancy() => value switch" : "public string ToStringFancy() => value switch"))
        {
            foreach (var group in values.GroupBy(static value => value.Value.Expression, StringComparer.Ordinal))
            {
                switchWriter.AddBranch(string.Join(" or ", group.Select(value => $"{EnumTypeAlias}.{value.Key.Name}")), group.Key);
            }
            switchWriter.AddDefaultArm(model.IsFlags ? "null" : "string.Empty");
        }

        var longestCharLength = values.Count == 0 ? 0 : values.Max(static value => value.Value.Text.Length);
        if (model.IsFlags)
        {
            longestCharLength = Math.Max(longestCharLength, AppendFlagsToString(writer, model, values));
        }

        if (model.CreateTryFormat && model.IsFlags)
        {
            AppendFlagsTryFormat(writer, model, target, values, useCache);
        }
        else if (model.CreateTryFormat)
        {
            AppendDoc(writer,
                "Writes <c>ToStringFancy()</c> into <paramref name=\"destination\"/>. Size the buffer with <c>LongestCharLength</c>.",
                "<see langword=\"true\"/> if the string fit; otherwise <see langword=\"false\"/>, with nothing written.",
                ("destination", "The buffer to write into."),
                ("charsWritten", "Receives the number of characters written, or 0 on failure."));
            using var methodWriter = writer.StartBraced("public bool TryFormat(global::System.Span<char> destination, out int charsWritten)");
            var handled = AppendTableFormat(methodWriter, model, target, [.. values.OrderBy(static value => value.Key.NumericValue).Select(static value => (value.Key, value.Value.Text))]);
            AppendCopy(methodWriter, handled.Count == 0 && !useCache ? "value.ToStringFancy()" : Unhandled(values.ToDictionary(static value => value.Key, static value => value.Value.Expression), handled, "string.Empty"));
        }

        return longestCharLength;
    }

    /// <summary>The fewest members worth formatting from a table; fewer are a couple of comparisons.</summary>
    private const int TableFormatThreshold = 4;

    /// <summary>The widest gap to fill with empty entries, and how many numbers per member an array or table may have in all.</summary>
    private const int LookupSpanPerMember = 8;

    /// <summary>The most groups of values to look up by. Each is a comparison, and finding the group shouldn't cost more than it saves.</summary>
    private const int MaxLookupGroups = 8;

    /// <summary>
    /// How an enum's values index an array: each group of values is a run of consecutive entries. Usually there's one group, and the
    /// index is the distance from the lowest value. The exceptions are values an even <see cref="Step"/> apart, and flags looked up <see cref="ByBit"/>.
    /// </summary>
    private sealed class LookupLayout
    {
        /// <summary>How far apart neighbouring entries' values are. More than 1 only with a single group.</summary>
        public decimal Step { get; init; } = 1;

        /// <summary>The underlying bits of a flags enum if entry 0 is the value 0 and entry n + 1 is the flag with bit n; otherwise null.</summary>
        public ulong? ByBit { get; init; }

        /// <summary>The lowest and highest value of each group, in order, and the index of the entry its lowest value has.</summary>
        public List<(decimal Lowest, decimal Highest, int First)> Groups { get; } = [];
        public int Count { get; private set; }

        public void Add(decimal lowest, decimal highest)
        {
            Groups.Add((lowest, highest, Count));
            Count += (int)((highest - lowest) / Step) + 1;
        }

        /// <summary>Whether this member has an entry: by bit, one that combines several flags doesn't.</summary>
        public bool Has(EnumMemberModel member, EnumModel model) => ByBit is null || member.NumericValue == 0 || IsSingleBit(member.NumericValue, model.UnderlyingType);

        public int IndexOf(decimal value)
        {
            if (ByBit is { } mask)
            {
                return BitIndex(UnsignedBits(value) & mask);
            }
            var group = Groups.Last(group => value >= group.Lowest);
            return group.First + (int)((value - group.Lowest) / Step);
        }
    }

    /// <summary>
    /// Plans a lookup by value, or returns null if the values are too scattered for one. Small gaps are filled in: an entry nobody
    /// uses costs less than working out that it's missing. Values far apart are separate groups.
    /// </summary>
    /// <param name="members">The members, in numeric order.</param>
    /// <param name="fillGaps">Whether a number in a gap can have an entry. If not, every gap starts a new group.</param>
    /// <param name="onlyByBit">Whether combinations of flags need telling apart from numbers in a gap, so that only a lookup by bit will do.</param>
    private static LookupLayout? PlanLookup(EnumModel model, EnumMemberModel[] members, TargetFeatures target, bool fillGaps, bool onlyByBit = false)
    {
        if (members.Length == 0)
        {
            return null;
        }
        var layout = new LookupLayout();
        var (lowest, highest) = (members[0].NumericValue, members[^1].NumericValue);
        var mostEntries = fillGaps ? (decimal)LookupSpanPerMember * members.Length : members.Length;
        if (!onlyByBit && highest - lowest + 1 <= mostEntries)
        {
            layout.Add(lowest, highest);
            return layout;
        }
        // Needs BitOperations. That came before .NET 7, but it isn't worth asking about another target for.
        if (model.IsFlags && target.HasCreateSpan)
        {
            var byBit = new LookupLayout { ByBit = BitsMask(model) };
            var flags = members.Where(member => byBit.Has(member, model)).ToArray();
            var top = flags.Length == 0 ? 0 : flags.Max(member => byBit.IndexOf(member.NumericValue));
            if (top > 0 && top + 1 <= (fillGaps ? (decimal)LookupSpanPerMember * flags.Length : flags.Length))
            {
                byBit.Add(0, top);
                return byBit;
            }
        }
        if (onlyByBit)
        {
            return null;
        }
        var step = members.Skip(1).Aggregate(0m, (divisor, member) => GreatestCommonDivisor(member.NumericValue - lowest, divisor));
        if (step > 1 && (highest - lowest) / step + 1 <= mostEntries)
        {
            var spaced = new LookupLayout { Step = step };
            spaced.Add(lowest, highest);
            return spaced;
        }
        // The groups' starts are static data wider than a byte, which needs RuntimeHelpers.CreateSpan (.NET 7+).
        if (!target.HasCreateSpan)
        {
            return null;
        }
        for (var index = 0; index < members.Length; index++)
        {
            var value = members[index].NumericValue;
            if (index + 1 == members.Length || members[index + 1].NumericValue - value > (fillGaps ? LookupSpanPerMember : 1))
            {
                if (layout.Groups.Count == MaxLookupGroups)
                {
                    return null;
                }
                layout.Add(lowest, value);
                lowest = index + 1 == members.Length ? value : members[index + 1].NumericValue;
            }
        }
        return layout.Count <= ushort.MaxValue ? layout : null;
    }

    private static decimal GreatestCommonDivisor(decimal left, decimal right)
    {
        while (right != 0)
        {
            (left, right) = (right, left % right);
        }
        return left;
    }

    /// <summary>0 for 0, else one more than the position of the highest set bit.</summary>
    private static int BitIndex(ulong bits)
    {
        var index = 0;
        for (; bits != 0; bits >>= 1)
        {
            index++;
        }
        return index;
    }

    /// <summary>Declares <c>index</c>, unsigned: the entry this value has, or a number past the end if it has none.</summary>
    private static void AppendLookupIndex(CodeWriter.BracedWriter writer, EnumModel model, LookupLayout layout)
    {
        var (type, suffix) = UnsignedCounterpart(model);
        if (layout.ByBit is { } mask)
        {
            // Only sbyte and short sign-extend past their own bits.
            var masked = model.UnderlyingType is "sbyte" or "short" ? Code($" & 0x{mask:X}{suffix}") : "";
            writer.WriteComment("A single flag's entry is its bit's position, plus 1; the first is for 0. A combination has more than one bit set.");
            writer.AppendLine($"var bits = unchecked(({type})value){masked};");
            writer.AppendLine($"var index = (bits & unchecked(bits - 1)) == 0 ? {(type == "ulong" ? 64 : 32)}U - (uint)global::System.Numerics.BitOperations.LeadingZeroCount(bits) : uint.MaxValue;");
            return;
        }
        if (layout.Step > 1)
        {
            writer.WriteComment(Code($"The values are {layout.Step} apart."));
            writer.AppendLine($"var offset = {OffsetFrom(model, layout.Groups[0].Lowest)};");
            writer.AppendLine(Code($"var index = offset % {layout.Step}{suffix} == 0 ? offset / {layout.Step}{suffix} : uint.MaxValue;"));
            return;
        }
        if (layout.Groups.Count == 1)
        {
            writer.AppendLine($"var index = {OffsetFrom(model, layout.Groups[0].Lowest)};");
            return;
        }
        // Comparisons added up, rather than branched on, so varied values have nothing to mispredict.
        writer.WriteComment(Code($"The values are in {layout.Groups.Count} groups, far apart. Find which one this could be in, then how far into it."));
        writer.AppendLine($"var number = ({model.UnderlyingType})value;");
        writer.AppendLine($"var group = {string.Join(" + ", layout.Groups.Skip(1).Select(static group => Code($"(number >= {group.Lowest} ? 1 : 0)")))};");
        writer.AppendLine($"global::System.ReadOnlySpan<{model.UnderlyingType}> lowest = [{string.Join(", ", layout.Groups.Select(static group => Code($"{group.Lowest}")))}];");
        writer.AppendLine($"global::System.ReadOnlySpan<{(layout.Count <= byte.MaxValue ? "byte" : "ushort")}> first = [{string.Join(", ", layout.Groups.Select(static group => group.First).Append(layout.Count))}];");
        writer.AppendLine($"var offset = unchecked(({type})(number - lowest[group]));");
        writer.AppendLine("var index = offset < (uint)(first[group + 1] - first[group]) ? first[group] + (uint)offset : uint.MaxValue;");
    }

    /// <summary>
    /// Starts a <c>TryFormat</c> body with a lookup that handles every declared member: all the strings one after another, and where
    /// each starts. Finding a member's string is then the same few steps whichever it is, where the <c>switch</c> behind
    /// <c>ToStringFancy()</c> is an indirect jump, which varied input mispredicts. What follows it handles the rest.
    /// Writes nothing if there are too few members, their values are too scattered, or there's no static data for the offsets on this target.
    /// </summary>
    /// <returns>The members the table handles, so that what follows needn't: none if there's no table.</returns>
    /// <param name="members">Each member and its string, in numeric order.</param>
    /// <param name="gapsAreEmpty">Whether a number between members with none of its own formats as "". If not, it's left to what follows.</param>
    /// <param name="onlyByBit">See <see cref="PlanLookup"/>.</param>
    private static HashSet<EnumMemberModel> AppendTableFormat(CodeWriter.BracedWriter writer, EnumModel model, TargetFeatures target, (EnumMemberModel Member, string Text)[] members, bool gapsAreEmpty = true, bool onlyByBit = false)
    {
        if (members.Length < TableFormatThreshold)
        {
            return [];
        }
        var layout = PlanLookup(model, [.. members.Select(static member => member.Member)], target, gapsAreEmpty, onlyByBit);
        if (layout?.ByBit is not null)
        {
            members = [.. members.Where(member => layout.Has(member.Member, model)).OrderBy(member => layout.IndexOf(member.Member.NumericValue))];
        }
        var length = members.Sum(static member => (long)member.Text.Length);
        // Bytes are static data on every target; anything wider needs RuntimeHelpers.CreateSpan (.NET 7+).
        var offsetType = length <= byte.MaxValue ? "byte" : length <= ushort.MaxValue && target.HasCreateSpan ? "ushort" : null;
        if (offsetType is null || layout is null)
        {
            return [];
        }

        var starts = new List<int>();
        var text = new StringBuilder();
        foreach (var member in members)
        {
            // Up to and including this member's own. A gap's string is empty: it starts where the next one does.
            while (starts.Count <= layout.IndexOf(member.Member.NumericValue))
            {
                starts.Add(text.Length);
            }
            text.Append(member.Text);
        }
        while (starts.Count <= layout.Count)
        {
            starts.Add(text.Length);
        }

        AppendLookupIndex(writer, model, layout);
        using var rangeWriter = writer.StartBraced(Code($"if (index < {layout.Count})"));
        rangeWriter.WriteComment($"Where each string starts in the text below, which is also where the one before it ends.{(layout.Count > members.Length ? " Numbers with no member have an empty one." : "")}");
        rangeWriter.AppendLine($"global::System.ReadOnlySpan<{offsetType}> starts = [{string.Join(", ", starts)}];");
        rangeWriter.AppendLine("int start = starts[(int)index];");
        rangeWriter.AppendLine("var count = starts[(int)index + 1] - start;");
        rangeWriter.AppendLine($"var fits = {text.ToString().ToCSharpStringLiteral()}.AsSpan(start, count).TryCopyTo(destination);");
        rangeWriter.AppendLine("charsWritten = fits ? count : 0;");
        rangeWriter.AppendLine("return fits;");
        return [.. members.Select(static member => member.Member)];
    }

    /// <summary>
    /// The value of each member that <see cref="AppendTableFormat"/> didn't handle, as a <c>switch</c>; just <paramref name="fallback"/> if it
    /// handled them all. TryFormat uses this rather than the property or method it formats, which may read a cache, and
    /// so allocate it.
    /// </summary>
    private static string Unhandled(Dictionary<EnumMemberModel, string> values, HashSet<EnumMemberModel> handled, string fallback)
    {
        var arms = values.Where(value => !handled.Contains(value.Key) && value.Value != fallback)
            .GroupBy(static value => value.Value, static value => $"{EnumTypeAlias}.{value.Key.Name}", StringComparer.Ordinal)
            .Select(static group => $"{string.Join(" or ", group)} => {group.Key}, ").ToArray();
        return arms.Length == 0 ? fallback : $"(string?)(value switch {{ {string.Concat(arms)}_ => {fallback} }})";
    }

    /// <summary>Ends a TryFormat body by copying a string expression, which can be null.</summary>
    private static void AppendCopy(CodeWriter.BracedWriter writer, string expression)
    {
        if (expression.StartsWith("throw ", StringComparison.Ordinal))
        {
            writer.AppendLine($"{expression};");
            return;
        }
        if (expression is "null" or "default" or "string.Empty" or "\"\"")
        {
            writer.AppendLine("charsWritten = 0;");
            writer.AppendLine("return true;");
            return;
        }
        // A cast needs brackets around it.
        writer.AppendLine($"var formatted = {(expression[0] == '(' ? $"({expression})" : expression)}.AsSpan();");
        using (var failureWriter = writer.StartBraced("if (!formatted.TryCopyTo(destination))"))
        {
            failureWriter.AppendLine("charsWritten = 0;");
            failureWriter.AppendLine("return false;");
        }
        writer.AppendLine("charsWritten = formatted.Length;");
        writer.AppendLine("return true;");
    }

    private static string DescribeToStringBehavior(EnumModel model) => model.DefaultToStringBehavior switch
    {
        FancyEnumDefaultToStringBehavior.NameOf => "the member's name",
        FancyEnumDefaultToStringBehavior.NameOfLower => "the member's name, lower-cased",
        FancyEnumDefaultToStringBehavior.NameOfUpper => "the member's name, upper-cased",
        FancyEnumDefaultToStringBehavior.CustomFieldRequired => $"the member's <c>{XmlDoc(model.DefaultToStringCustomField ?? "")}</c> mapping",
        FancyEnumDefaultToStringBehavior.CustomFieldFallback => $"the member's <c>{XmlDoc(model.DefaultToStringCustomField ?? "")}</c> mapping, else its name",
        FancyEnumDefaultToStringBehavior.DescriptionAttribute => "the member's <c>[Description]</c>, else its name",
        FancyEnumDefaultToStringBehavior.DisplayAttribute => "the member's <c>[Display(Name = ...)]</c>, else its name",
        FancyEnumDefaultToStringBehavior.EnumMemberAttribute => "the member's <c>[EnumMember(Value = ...)]</c>, else its name",
        FancyEnumDefaultToStringBehavior.JsonStringEnumMemberNameAttribute => "the member's <c>[JsonStringEnumMemberName]</c>, else its name",
        _ => "the member's name"
    };

    /// <summary>
    /// <c>TryFormat</c> for flags enums: the same output as <c>ToStringFancy(separator)</c>, but a combination that isn't
    /// a declared member is written straight into the destination (no intermediate string). Its exact length is added
    /// up from the set bits first, so a destination that's too small fails before anything is written.
    /// </summary>
    private static void AppendFlagsTryFormat(CodeWriter.BracedWriter writer, EnumModel model, TargetFeatures target, Dictionary<EnumMemberModel, (string Expression, string Text)> values, bool toStringIsCached)
    {
        var flags = InBitOrder(values.Keys.Where(member => IsSingleBit(member.NumericValue, model.UnderlyingType))).ToArray();
        AppendDoc(writer,
            "Writes <c>ToStringFancy(separator)</c> into <paramref name=\"destination\"/> without allocating, including for a combination of flags. Size the buffer with <c>LongestCharLength</c> (which assumes a one-character separator, as this always is).",
            "<see langword=\"true\"/> if the string fit; otherwise <see langword=\"false\"/>, with nothing written.",
            ("destination", "The buffer to write into."),
            ("charsWritten", "Receives the number of characters written, or 0 on failure."),
            ("separator", "The character placed between flag strings in a combination."));
        using var methodWriter = writer.StartBraced("public bool TryFormat(global::System.Span<char> destination, out int charsWritten, char separator = '|')");
        var handled = AppendTableFormat(methodWriter, model, target, [.. values.Select(static value => (value.Key, value.Value.Text)).Where(value => value.Key.NumericValue == 0 || IsSingleBit(value.Key.NumericValue, model.UnderlyingType))], onlyByBit: true);
        var directExpression = handled.Count == 0 && !toStringIsCached ? "value.DirectToStringFancy()" : Unhandled(values.ToDictionary(static value => value.Key, static value => value.Value.Expression), handled, "null");
        if (directExpression != "null")
        {
            methodWriter.AppendLine($"var direct = {directExpression};");
            using var directWriter = methodWriter.StartBraced("if (direct is not null)");
            using (var failureWriter = directWriter.StartBraced("if (!direct.AsSpan().TryCopyTo(destination))"))
            {
                failureWriter.AppendLine("charsWritten = 0;");
                failureWriter.AppendLine("return false;");
            }
            directWriter.AppendLine("charsWritten = direct.Length;");
            directWriter.AppendLine("return true;");
        }

        // From here on, anything ToStringFancy would render as "" writes nothing and succeeds.
        methodWriter.AppendLine("charsWritten = 0;");
        if (flags.Length == 0)
        {
            methodWriter.AppendLine("return true;");
            return;
        }
        methodWriter.AppendSimpleIf(HasUndefinedFlagBits(model), "return true;");
        methodWriter.AppendLine("var length = -1;");
        foreach (var member in flags)
        {
            using var flagWriter = methodWriter.StartBraced($"if ((value & {EnumTypeAlias}.{member.Name}) != 0)");
            flagWriter.AppendLine($"length += {values[member].Text.Length + 1};");
        }
        methodWriter.AppendSimpleIf("length < 0", "return true;");
        methodWriter.AppendSimpleIf("length > destination.Length", "return false;");
        AppendFlagsCharacters(methodWriter, flags, values, "value", "separator", "destination");
        methodWriter.AppendLine("charsWritten = length;");
        methodWriter.AppendLine("return true;");
    }

    private static int AppendFlagsToString(CodeWriter.BracedWriter writer, EnumModel model, Dictionary<EnumMemberModel, (string Expression, string Text)> values)
    {
        var flags = InBitOrder(values.Keys.Where(member => IsSingleBit(member.NumericValue, model.UnderlyingType))).ToArray();
        AppendDoc(writer,
            $"This value's string form ({DescribeToStringBehavior(model)}). A declared member, including a declared composite, returns its own string without allocating; any other combination joins the strings of its set flags in bit order, allocating only that result.",
            "The string, or an empty string if this value has bits that aren't any declared flag.",
            ("separator", "The character placed between flag strings in a combination."));
        using var methodWriter = writer.StartBraced("public string ToStringFancy(char separator = '|')");
        methodWriter.AppendLine("var direct = value.DirectToStringFancy();");
        using (var directWriter = methodWriter.StartBraced("if (direct is not null)"))
        {
            directWriter.AppendLine("return direct;");
        }

        if (flags.Length == 0)
        {
            methodWriter.AppendLine("return string.Empty;");
            return 0;
        }

        using (var unknownWriter = methodWriter.StartBraced($"if ({HasUndefinedFlagBits(model)})"))
        {
            unknownWriter.AppendLine("return string.Empty;");
        }

        // Reserve one separator per matched name, minus the leading separator.
        methodWriter.AppendLine("var length = -1;");
        foreach (var member in flags)
        {
            using var flagWriter = methodWriter.StartBraced($"if ((value & {EnumTypeAlias}.{member.Name}) != 0)");
            flagWriter.AppendLine($"length += {values[member].Text.Length + 1};");
        }

        using (var emptyWriter = methodWriter.StartBraced("if (length < 0)"))
        {
            emptyWriter.AppendLine("return string.Empty;");
        }

        methodWriter.AppendLine("#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER");
        using (var createWriter = methodWriter.StartBraced("return string.Create(length, (Flags: value, Separator: separator), static (destination, state) =>", new_line: false))
        {
            AppendFlagsCharacters(createWriter, flags, values, "state.Flags", "state.Separator", "destination");
        }
        methodWriter.AppendLine(");");

        methodWriter.AppendLine("#else");
        methodWriter.AppendLine("global::System.Span<char> formatted = length <= 1024 ? stackalloc char[length] : new char[length];");
        AppendFlagsCharacters(methodWriter, flags, values, "value", "separator", "formatted");
        methodWriter.AppendLine("return formatted.ToString();");
        methodWriter.AppendLine("#endif");
        return flags.Sum(member => values[member].Text.Length) + flags.Length - 1;
    }

    private static void AppendFlagsCharacters(CodeWriter.BracedWriter writer, EnumMemberModel[] flags, Dictionary<EnumMemberModel, (string Expression, string Text)> values, string value, string separator, string destination)
    {
        writer.AppendLine("var written = 0;");
        writer.AppendLine("var first = true;");
        foreach (var member in flags)
        {
            using var flagWriter = writer.StartBraced($"if (({value} & {EnumTypeAlias}.{member.Name}) != 0)");
            using (var separatorWriter = flagWriter.StartBraced("if (!first)"))
            {
                separatorWriter.AppendLine($"{destination}[written++] = {separator};");
            }
            // Track the first name separately from its length: custom labels may be empty.
            flagWriter.AppendLine("first = false;");
            // Slice rather than a range (destination[written..]): System.Range doesn't exist on netstandard2.0/net4x.
            flagWriter.AppendLine($"{values[member].Expression}.AsSpan().CopyTo({destination}.Slice(written));");
            flagWriter.AppendLine($"written += {values[member].Text.Length};");
        }
    }

    /// <summary>Why <see cref="PlanLookup"/> found no layout, for HENUM018.</summary>
    private static string ScatteredValues(TargetFeatures target) => Code($"its values are in more than {(target.HasCreateSpan ? MaxLookupGroups : 1)} groups with wide gaps between them{(target.HasCreateSpan ? "" : ", the most there can be before .NET 7")}");

    /// <summary>
    /// A method or property that indexes a static array by value (<c>EnableToStringFancyCache</c>, <c>EnableStaticLookupCache</c>). The array
    /// is in a class of its own, so it's only created when this is first used, not along with the enum's other caches.
    /// </summary>
    private static void AppendCachedLookup(CodeWriter.BracedWriter writer, EnumModel model, LookupLayout layout, string elementType, string signature, bool isPublic, string name, Dictionary<EnumMemberModel, string> values, string fallback, PrivateMembers classMembers)
    {
        var cacheName = classMembers.FreeName($"{name}Cache");
        var lowest = layout.Groups[0].Lowest;
        var entries = Enumerable.Repeat(fallback, layout.Count).ToArray();
        foreach (var value in values.Where(value => layout.Has(value.Key, model)))
        {
            entries[layout.IndexOf(value.Key.NumericValue)] = value.Value;
        }
        // Declared combinations of flags aren't in an array indexed by bit.
        var others = string.Concat(values.Where(value => !layout.Has(value.Key, model)).Select(static value => $"{EnumTypeAlias}.{value.Key.Name} => {value.Value}, "));
        var otherwise = others.Length == 0 ? fallback : $"value switch {{ {others}_ => {fallback} }}";
        classMembers.Add(classWriter =>
        {
            using var cacheWriter = classWriter.StartBraced($"private static class {cacheName}");
            cacheWriter.WriteComment(Code($"Indexed by {(layout.ByBit is not null ? "the flag's bit, plus 1" : "value")}{(layout.Groups.Count > 1 ? ", one group after another" : lowest == 0 ? "" : Code($", less {lowest}"))}{(layout.Step > 1 ? Code($", divided by {layout.Step}") : "")}. Created on first use, and never freed."));
            cacheWriter.AppendLine($"internal static readonly {elementType}[] Values = [{string.Join(", ", entries)}];");
        });

        var isMethod = signature.EndsWith("()", StringComparison.Ordinal);
        using var memberWriter = writer.StartBraced($"{(isPublic ? "public" : "private")} {signature}");
        if (isMethod)
        {
            AppendBody(memberWriter);
            return;
        }
        using var getterWriter = memberWriter.StartBraced("get");
        AppendBody(getterWriter);

        void AppendBody(CodeWriter.BracedWriter body)
        {
            body.AppendLine($"var values = {cacheName}.Values;");
            AppendLookupIndex(body, model, layout);
            body.AppendLine($"return index < (uint)values.Length ? values[(int)index] : {otherwise};");
        }
    }

    private static void AppendMappingSwitch(CodeWriter.BracedWriter writer, EnumModel model, string returnType, string propertyName, Dictionary<EnumMemberModel, string> mappings, string fallback)
    {
        // Only merge identical emitted expressions; computed mappings must retain their behavior.
        var groups = mappings.Where(mapping => !string.Equals(mapping.Value, fallback, StringComparison.Ordinal))
            .GroupBy(static mapping => mapping.Value, StringComparer.Ordinal)
            .Select(group => new { Expression = group.Key, Runs = GetConsecutiveMappingRuns(group.Select(static mapping => mapping.Key)).ToArray() }).ToArray();
        if (groups.Length == 0)
        {
            writer.AppendLine($"public {returnType} {propertyName} => {fallback};");
            return;
        }

        // Relational patterns require a numeric input, not an enum. Preserve its signedness and width.
        var useRanges = groups.Any(static group => group.Runs.Any(static run => run.Count >= 3));
        var input = useRanges ? $"(({model.UnderlyingType})value)" : "value";
        string Constant(EnumMemberModel member) => useRanges ? $"({model.UnderlyingType}){EnumTypeAlias}.{member.Name}" : $"{EnumTypeAlias}.{member.Name}";
        using var switchWriter = writer.StartSwitchValue($"public {returnType} {propertyName} => {input} switch");
        foreach (var group in groups)
        {
            var patterns = new List<string>();
            foreach (var run in group.Runs)
            {
                if (run.Count >= 3)
                {
                    patterns.Add($">= {Constant(run.First)} and <= {Constant(run.Last)}");
                }
                else
                {
                    patterns.Add(Constant(run.First));
                    if (run.Count == 2)
                    {
                        patterns.Add(Constant(run.Last));
                    }
                }
            }
            switchWriter.AddBranch(string.Join(" or ", patterns), group.Expression);
        }
        switchWriter.AddDefaultArm(fallback);
    }

    private static IEnumerable<(EnumMemberModel First, EnumMemberModel Last, int Count)> GetConsecutiveMappingRuns(IEnumerable<EnumMemberModel> members)
    {
        var sorted = members.OrderBy(static member => member.NumericValue).ToArray();
        for (var start = 0; start < sorted.Length;)
        {
            var end = start;
            // NumericValue is decimal, so adjacency checks also work at long/ulong boundaries.
            while (end + 1 < sorted.Length && sorted[end + 1].NumericValue - sorted[end].NumericValue == 1)
            {
                end++;
            }
            yield return (sorted[start], sorted[end], end - start + 1);
            start = end + 1;
        }
    }

    private static void AppendMappingProperty(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, string fieldName, TargetFeatures target, List<DiagnosticInfo> diagnostics, List<(string Name, int Length)> fieldFormatLengths, PrivateMembers classMembers)
    {
        var settings = model.MappingSettings.FirstOrDefault(setting => setting.FieldName == fieldName) ?? new MappingSettingsModel { FieldName = fieldName };
        var explicitMappings = members.Select(member => (Member: member, Mapping: member.Mappings.FirstOrDefault(mapping => mapping.FieldName == fieldName))).ToArray();
        var declaredReturnTypes = explicitMappings.Where(static item => item.Mapping is not null).Select(static item => item.Mapping!.ReturnType).ToList();
        if (settings.ReturnType is not null)
        {
            declaredReturnTypes.Add(settings.ReturnType);
        }
        else if (settings.NotDefined != FancyEnumMemberFallbackOption.Skip || settings.NotMatchedExpression is not null)
        {
            declaredReturnTypes.Add("string");
        }
        var returnTypes = declaredReturnTypes.Distinct(StringComparer.Ordinal).ToArray();
        if (returnTypes.Length > 1)
        {
            diagnostics.Add(new DiagnosticInfo(EnumGeneratorDiagnostics.InvalidMapping, null, model.FullyQualifiedName, fieldName, "member mappings use different return types"));
            return;
        }

        var returnType = returnTypes.FirstOrDefault() ?? "string";
        // A non-string reference-typed field (Type, object, ...) with no NotMatched/Throw can only fall back to null - and
        // the fallback is always reachable, via any undeclared value - so the property has to say it's nullable.
        var isNonStringReferenceType = settings.IsNonStringReferenceType || explicitMappings.Any(static item => item.Mapping?.IsNonStringReferenceType == true);
        var fallsBackToNull = !settings.ThrowOnNotMatched && settings.NotMatchedExpression is null && (settings.ReturnNullOnNotMatched || isNonStringReferenceType);
        var propertyReturnType = fallsBackToNull && !returnType.EndsWith("?", StringComparison.Ordinal) ? $"{returnType}?" : returnType;
        var mappings = new Dictionary<EnumMemberModel, string>();
        foreach (var (member, mapping) in explicitMappings)
        {
            if (mapping is not null)
            {
                mappings[member] = mapping.Expression;
                continue;
            }
            if (settings.NotDefinedExpression is not null)
            {
                mappings[member] = settings.NotDefinedExpression;
            }
            else if (returnType == "string" && settings.NotDefined != FancyEnumMemberFallbackOption.Skip)
            {
                mappings[member] = settings.NotDefined switch
                {
                    FancyEnumMemberFallbackOption.NameOf => $"nameof({EnumTypeAlias}.{member.Name})",
                    FancyEnumMemberFallbackOption.NameOfLower => member.Name.ToLowerInvariant().ToCSharpStringLiteral(),
                    FancyEnumMemberFallbackOption.NameOfUpper => member.Name.ToUpperInvariant().ToCSharpStringLiteral(),
                    _ => "string.Empty"
                };
            }
            else if (returnType != "string" && settings.NotDefined != FancyEnumMemberFallbackOption.Skip)
            {
                diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.InvalidMapping, member.Location, model.FullyQualifiedName, fieldName, "NotDefined name fallbacks require a string mapping"));
            }
        }

        // FormatConstant emits a null attribute argument as `default`, and only reference types can be null in an
        // attribute, so any `default` value means the property can return null and must say so (else CS8603 in
        // generated code for consumers with nullable enabled).
        if (!propertyReturnType.EndsWith("?", StringComparison.Ordinal) && (mappings.Values.Any(static expression => expression == "default") || !settings.ThrowOnNotMatched && settings.NotMatchedExpression == "default"))
        {
            propertyReturnType = $"{returnType}?";
        }
        var propertyName = fieldName.ToSafeCSharpIdentifier().EscapeCSharpIdentifier();
        var fallback = settings.ThrowOnNotMatched
            ? "throw new global::System.ArgumentOutOfRangeException(nameof(value), value, null)"
            : settings.NotMatchedExpression ?? (fallsBackToNull ? "null" : returnType == "string" ? "string.Empty" : "default");
        var fieldDoc = XmlDoc(fieldName);
        var fallbackDoc = settings.ThrowOnNotMatched
            ? "throws <see cref=\"global::System.ArgumentOutOfRangeException\"/>"
            : settings.NotMatchedExpression is not null
                ? settings.NotMatchedStringValue is { } notMatchedText ? $"returns <c>\"{XmlDoc(notMatchedText)}\"</c>" : "returns the configured <c>NotMatched</c> value"
                : fallsBackToNull ? "returns <see langword=\"null\"/>" : returnType == "string" ? "returns an empty string" : "returns <see langword=\"default\"/>";
        AppendDoc(writer, $"This member's <c>{fieldDoc}</c> value. For a member without one (or a value that isn't a declared member), {fallbackDoc}.");
        var cacheLayout = settings.EnableStaticLookupCache ? PlanLookup(model, members, target, fillGaps: !settings.ThrowOnNotMatched) : null;
        var cacheProblem = !settings.EnableStaticLookupCache || members.Length == 0 ? null
            : explicitMappings.Any(static item => item.Mapping?.HasStaticMemberSource == true) ? "a member mapping is computed at runtime"
            : settings.ThrowOnNotMatched && mappings.Count < members.Length ? "a declared member has no value, and ThrowOnNotMatched is set"
            : cacheLayout is null ? ScatteredValues(target) : null;
        if (cacheProblem is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.LookupCacheUnavailable, settings.Location, $"Mapping field '{fieldName}'", cacheProblem));
        }
        var isCached = cacheLayout is not null && cacheProblem is null && mappings.Count > 0;
        if (isCached)
        {
            AppendCachedLookup(writer, model, cacheLayout!, propertyReturnType, $"{propertyReturnType} {propertyName}", true, fieldName.ToSafeCSharpIdentifier(), mappings, fallback, classMembers);
        }
        else
        {
            AppendMappingSwitch(writer, model, propertyReturnType, propertyName, mappings, fallback);
        }

        if (settings.IncludeUtf8Value)
        {
            var utf8UnavailableReasons = new List<string>();
            if (returnType != "string")
            {
                utf8UnavailableReasons.Add("the mapping does not return string");
            }
            if (explicitMappings.Any(static item => item.Mapping is { ReturnType: "string", StringValue: null }))
            {
                utf8UnavailableReasons.Add("a member mapping is computed at runtime");
            }
            if (utf8UnavailableReasons.Count > 0)
            {
                diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.Utf8ValueUnavailable, settings.Location, fieldName, string.Join(" and ", utf8UnavailableReasons)));
            }
            else
            {
                var utf8Mappings = new Dictionary<EnumMemberModel, string>();
                foreach (var (member, mapping) in explicitMappings)
                {
                    string? value = mapping?.StringValue;
                    if (mapping is null)
                    {
                        value = settings.NotDefinedExpression is not null
                            ? settings.NotDefinedStringValue
                            : settings.NotDefined switch
                            {
                                FancyEnumMemberFallbackOption.NameOf => member.Name,
                                FancyEnumMemberFallbackOption.NameOfLower => member.Name.ToLowerInvariant(),
                                FancyEnumMemberFallbackOption.NameOfUpper => member.Name.ToUpperInvariant(),
                                _ => null
                            };
                    }
                    if (value is not null)
                    {
                        utf8Mappings[member] = $"{value.ToCSharpStringLiteral()}u8";
                    }
                }
                var utf8PropertyName = $"{fieldName.ToSafeCSharpIdentifier()}Bytes".EscapeCSharpIdentifier();
                var utf8Fallback = settings.ThrowOnNotMatched
                    ? "throw new global::System.ArgumentOutOfRangeException(nameof(value), value, null)"
                    : settings.NotMatchedStringValue is { } notMatched ? $"{notMatched.ToCSharpStringLiteral()}u8" : "\"\"u8";
                AppendDoc(writer, $"This member's <c>{fieldDoc}</c> value as UTF-8 bytes, from a <c>u8</c> literal: no allocation or transcoding. Falls back the same way as <c>{propertyName}</c>, with an empty span in place of <see langword=\"null\"/>.");
                AppendMappingSwitch(writer, model, ByteSpanAlias, utf8PropertyName, utf8Mappings, utf8Fallback);
            }
        }

        if (!settings.CreateTryFormat)
        {
            return;
        }

        var unavailableReasons = new List<string>();
        if (returnType != "string")
        {
            unavailableReasons.Add("the mapping does not return string");
        }
        if (explicitMappings.Any(static item => item.Mapping?.HasStaticMemberSource == true))
        {
            unavailableReasons.Add("a member mapping defines StaticMethodSource");
        }
        if (unavailableReasons.Count > 0)
        {
            diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.TryFormatUnavailable, settings.Location, fieldName, string.Join(" and ", unavailableReasons)));
            return;
        }

        var knownValues = new List<string>();
        foreach (var (member, mapping) in explicitMappings)
        {
            if (mapping is not null)
            {
                knownValues.Add(mapping.StringValue ?? "");
            }
            else if (settings.NotDefinedExpression is not null)
            {
                knownValues.Add(settings.NotDefinedStringValue ?? "");
            }
            else if (settings.NotDefined != FancyEnumMemberFallbackOption.Skip)
            {
                knownValues.Add(settings.NotDefined switch
                {
                    FancyEnumMemberFallbackOption.NameOf => member.Name,
                    FancyEnumMemberFallbackOption.NameOfLower => member.Name.ToLowerInvariant(),
                    FancyEnumMemberFallbackOption.NameOfUpper => member.Name.ToUpperInvariant(),
                    _ => ""
                });
            }
            else if (!settings.ThrowOnNotMatched)
            {
                knownValues.Add(settings.NotMatchedStringValue ?? "");
            }
        }
        // A member that throws has no string, and leaves the counts different.
        var table = knownValues.Count == explicitMappings.Length
            ? explicitMappings.Zip(knownValues, static (item, text) => (item.Member, Text: text)).OrderBy(static item => item.Member.NumericValue).ToArray()
            : [];
        if (!settings.ThrowOnNotMatched)
        {
            knownValues.Add(settings.NotMatchedStringValue ?? "");
        }

        var formatName = fieldName.ToPascalCaseCSharpIdentifier();
        fieldFormatLengths.Add((formatName, knownValues.Count == 0 ? 0 : knownValues.Max(static value => value.Length)));
        AppendDoc(writer,
            $"Writes this member's <c>{fieldDoc}</c> value into <paramref name=\"destination\"/>. Size the buffer with <c>{formatName}_LongestCharLength</c>.",
            "<see langword=\"true\"/> if the value fit; otherwise <see langword=\"false\"/>, with nothing written.",
            ("destination", "The buffer to write into."),
            ("charsWritten", "Receives the number of characters written, or 0 on failure."));
        using var methodWriter = writer.StartBraced($"public bool TryFormat_{formatName}(global::System.Span<char> destination, out int charsWritten)");
        var handled = AppendTableFormat(methodWriter, model, target, table, gapsAreEmpty: false);
        AppendCopy(methodWriter, handled.Count == 0 && !isCached ? $"value.{propertyName}" : Unhandled(mappings, handled, fallback));
    }

    /// <summary>
    /// Values and AsSpan for the chosen ValuesType. A span over constant elements is static data in the assembly. When
    /// that needs RuntimeHelpers.CreateSpan (.NET 7+, for anything wider than a byte), the span members sit under #if,
    /// so the same generated file still compiles, without them, on older targets.
    /// </summary>
    private static void AppendValuesAndAsSpan(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, string arrayType, string valuesInitializer, bool spanNeedsCreateSpan)
    {
        var spanType = $"global::System.ReadOnlySpan<{model.FullyQualifiedName}>";
        switch (model.ValuesType)
        {
            case FancyEnumValuesType.StaticCollection:
                // IReadOnlyList<T> rather than T[], so callers can't mutate the shared array. An array implements it
                // natively, so there's no wrapper object.
                AppendDoc(writer, $"{ValuesDocPrefix}, as a read-only list over an array created once and cached in a static field.");
                writer.AppendLine($"public static global::System.Collections.Generic.IReadOnlyList<{model.FullyQualifiedName}> Values => s_values;");
                AppendDoc(writer, "The same members as <c>Values</c>, as a read-only span over the cached array: no copy, no allocation.");
                writer.AppendLine($"public static {spanType} AsSpan => s_values;");
                break;
            case FancyEnumValuesType.InlineArray:
                if (!model.NoInlineArray)
                {
                    writer.AppendLine("#if NET8_0_OR_GREATER");
                    AppendFreshInlineValues(writer, model, members, arrayType);
                    writer.AppendLine("#endif");
                }
                AppendStaticDataSpan(writer, "AsSpan", $"The same members as <c>Values</c>, as a read-only span over static data in the assembly: no copy, no allocation. {SpanLimitationsDoc}", spanType, valuesInitializer, spanNeedsCreateSpan);
                break;
            default:
                // Values is already the span, so there's no separate AsSpan.
                AppendStaticDataSpan(writer, "Values", $"{ValuesDocPrefix}, as a read-only span over static data in the assembly: no copy, no allocation. {SpanLimitationsDoc} Set <c>ValuesType</c> to <c>InlineArray</c> or <c>StaticCollection</c> for a storable collection.", spanType, valuesInitializer, spanNeedsCreateSpan);
                break;
        }
    }

    private static void AppendStaticDataSpan(CodeWriter.BracedWriter writer, string name, string doc, string spanType, string valuesInitializer, bool needsCreateSpan)
    {
        if (needsCreateSpan)
        {
            writer.AppendLine("#if NET7_0_OR_GREATER");
        }
        AppendDoc(writer, doc);
        writer.AppendLine($"public static {spanType} {name} => [{valuesInitializer}];");
        if (needsCreateSpan)
        {
            writer.AppendLine("#endif");
        }
    }

    /// <summary>Values for ValuesType = InlineArray: a fresh copy on every access, so there's no static storage, and the caller can store it or keep it across an await.</summary>
    private static void AppendFreshInlineValues(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, string arrayType)
    {
        AppendDoc(writer, $"{ValuesDocPrefix}, as a fresh copy in an inline value-type buffer: no heap allocation and no static storage, and unlike <c>AsSpan</c> it can be stored or kept across an <c>await</c>. Each access copies every member.");
        using (var propertyWriter = writer.StartBraced($"public static {arrayType} Values"))
        {
            using (var getterWriter = propertyWriter.StartBraced("get"))
            {
                getterWriter.AppendLine($"{arrayType} values = default;");
                for (var index = 0; index < members.Length; index++)
                {
                    getterWriter.AppendLine($"values[{index}] = {EnumTypeAlias}.{members[index].Name};");
                }
                getterWriter.AppendLine("return values;");
            }
        }
    }

    /// <summary>
    /// HENUM017: an explicitly chosen ValuesType that can't be generated here. A warning rather than an error, so a
    /// multi-targeted project still builds its other targets; the default (Span) is left out silently, as before.
    /// </summary>
    private static void AppendValuesTypeDiagnostics(EnumModel model, TargetFeatures target, bool hasValues, bool spanNeedsCreateSpan, List<DiagnosticInfo> diagnostics)
    {
        if (!model.ValuesTypeIsExplicit || !hasValues)
        {
            return;
        }
        var reason = model.ValuesType switch
        {
            FancyEnumValuesType.Span when spanNeedsCreateSpan && !target.HasCreateSpan => $"a span of '{model.UnderlyingType}' values only compiles to static data on .NET 7+ (older targets support it for 1-byte enums only)",
            FancyEnumValuesType.InlineArray when model.NoInlineArray => "NoInlineArray is also set",
            FancyEnumValuesType.InlineArray when !target.HasInlineArray => "inline arrays need .NET 8+",
            _ => null
        };
        if (reason is not null)
        {
            diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.ValuesTypeUnavailable, model.Location, model.FullyQualifiedName, model.ValuesType.ToString(), reason));
        }
    }

    private static void AppendParsers(CodeWriter.BracedWriter writer, EnumModel model, EnumMemberModel[] members, MappingSettingsModel settings, List<DiagnosticInfo> diagnostics, bool useTable, PrivateMembers classMembers)
    {
        var fieldMappings = members.Select(member => (Member: member, Mapping: member.Mappings.FirstOrDefault(mapping => mapping.FieldName == settings.FieldName))).Where(static item => item.Mapping is not null).ToArray();
        var unavailableReasons = new List<string>();
        if (settings.ReturnType is not null && settings.ReturnType != "string" || fieldMappings.Any(static item => item.Mapping!.ReturnType != "string"))
        {
            unavailableReasons.Add("the mapping does not return string");
        }
        if (fieldMappings.Any(static item => item.Mapping!.HasStaticMemberSource))
        {
            unavailableReasons.Add("a member mapping defines StaticMethodSource");
        }
        var parserMembers = new List<(EnumMemberModel Member, string Token)>();
        foreach (var member in members)
        {
            var mapping = member.Mappings.FirstOrDefault(mapping => mapping.FieldName == settings.FieldName);
            if (mapping?.StringValue is { } mappedToken)
            {
                parserMembers.Add((member, mappedToken));
                continue;
            }
            if (mapping is not null)
            {
                continue;
            }
            var fallbackToken = settings.NotDefinedExpression is not null
                ? settings.NotDefinedStringValue
                : settings.NotDefined switch
                {
                    FancyEnumMemberFallbackOption.NameOf => member.Name,
                    FancyEnumMemberFallbackOption.NameOfLower => member.Name.ToLowerInvariant(),
                    FancyEnumMemberFallbackOption.NameOfUpper => member.Name.ToUpperInvariant(),
                    _ => null
                };
            if (fallbackToken is not null)
            {
                parserMembers.Add((member, fallbackToken));
            }
        }
        if (parserMembers.Count == 0)
        {
            unavailableReasons.Add("the mapping has no string values to parse");
        }
        if (unavailableReasons.Count > 0)
        {
            diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.ParseUnavailable, settings.Location, settings.FieldName, string.Join(" and ", unavailableReasons)));
            return;
        }

        AppendParserOverloads(writer, model, parserMembers, $"TryParseFrom_{settings.FieldName.ToSafeCSharpIdentifier()}", settings.FieldName, $"a member's <c>{XmlDoc(settings.FieldName)}</c> value", settings.ParseCaseSensitive ?? model.ParseCaseSensitive, diagnostics, useTable, classMembers);
    }

    private static void AppendParserOverloads(CodeWriter.BracedWriter writer, EnumModel model, IEnumerable<(EnumMemberModel Member, string Token)> parserMembers, string methodName, string parserSource, string acceptsDoc, bool caseSensitive, List<DiagnosticInfo> diagnostics, bool useTable, PrivateMembers classMembers, bool includeBytePrefixParser = false)
    {
        static (EnumMemberModel Member, string Token) PreferNonUnknown(IEnumerable<(EnumMemberModel Member, string Token)> candidates) =>
            candidates.OrderBy(static item => IsUnknownMember(item.Member) ? 1 : 0).First();

        // Ambiguity is judged by the enum's default case sensitivity: that's what an unqualified parse call uses...
        parserMembers = parserMembers.ToList();
        foreach (var group in parserMembers.GroupBy(static item => item.Token, caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
        {
            if (group.Where(static item => !IsUnknownMember(item.Member)).Select(static item => item.Member.NumericValue).Distinct().Skip(1).Any())
            {
                var selected = PreferNonUnknown(group);
                diagnostics.Add(DiagnosticInfo.Create(EnumGeneratorDiagnostics.AmbiguousParserToken, selected.Member.Location, parserSource, selected.Token, selected.Member.Name));
            }
        }
        // ...but every exact spelling is kept, even when the default ignores case: the explicit ignoreCase: false
        // overload must still match each one exactly (e.g. a member Te whose wire name is "TE"). The ignore-case
        // lookups collapse spellings on their own.
        var uniqueMembers = parserMembers.GroupBy(static item => item.Token, StringComparer.Ordinal).Select(PreferNonUnknown).ToList();

        AppendParser(writer, model, uniqueMembers, methodName, acceptsDoc, caseSensitive, isBytes: false, useTable, classMembers);
        if (model.CreateByteParsing)
        {
            AppendParser(writer, model, uniqueMembers, methodName, acceptsDoc, caseSensitive, isBytes: true, useTable, classMembers);
        }
        // Opt-in (CreateIsValidPrefix) and independent of CreateByteParsing: it's for incremental/streaming decoders
        // (docs/is-valid-prefix.md), a niche most enums don't need.
        if (includeBytePrefixParser)
        {
            const string prefixSummary = "Whether <paramref name=\"prefix\"/> followed by <paramref name=\"next\"/> is the start of some member's parseable string (see <c>TryParseFancy</c>), for incremental parsing of UTF-8 input without first concatenating the pieces. Checks every token in turn, so its cost grows with the enum's size.";
            const string prefixReturns = "<see langword=\"true\"/> if at least one member's string starts with the combined bytes.";
            AppendDoc(writer, $"{prefixSummary} {(caseSensitive ? "Case-sensitive." : "Ignores ASCII case.")}", prefixReturns,
                ("prefix", "The bytes seen so far."),
                ("next", "The bytes that follow <paramref name=\"prefix\"/>."));
            writer.AppendLine(Code($"public static bool IsValidPrefixFancy({ByteSpanAlias} prefix, {ByteSpanAlias} next) => {EnumTypeAlias}.IsValidPrefixFancy(prefix, next, {!caseSensitive});"));
            AppendDoc(writer, prefixSummary, prefixReturns,
                ("prefix", "The bytes seen so far."),
                ("next", "The bytes that follow <paramref name=\"prefix\"/>."),
                ("ignoreCase", "Whether to ignore ASCII case."));
            using var prefixWriter = writer.StartBraced($"public static bool IsValidPrefixFancy({ByteSpanAlias} prefix, {ByteSpanAlias} next, bool ignoreCase)");
            foreach (var member in uniqueMembers.OrderBy(static member => member.Token, StringComparer.Ordinal))
            {
                prefixWriter.AppendSimpleIf($"{ParsingHelpersType}.AsciiStartsWithCombined({member.Token.ToCSharpStringLiteral()}u8, prefix, next, ignoreCase)", "return true;");
            }
            prefixWriter.AppendLine("return false;");
        }
    }

    private static void AppendParser(CodeWriter.BracedWriter writer, EnumModel model, List<(EnumMemberModel Member, string Token)> members, string methodName, string acceptsDoc, bool caseSensitive, bool isBytes, bool useTable, PrivateMembers classMembers)
    {
        var spanType = isBytes ? ByteSpanAlias : CharSpanAlias;
        var summary = $"Parses {acceptsDoc}{(isBytes ? ", from UTF-8 bytes" : "")}. Exact matches only: no numeric strings, whitespace trimming, or comma-separated flags.";
        const string returns = "<see langword=\"true\"/> if <paramref name=\"input\"/> matched a member; otherwise <see langword=\"false\"/>.";
        var inputDoc = ("input", isBytes ? "The UTF-8 bytes to parse." : "The text to parse.");
        var resultDoc = ("result", "Receives the matched member, or <see langword=\"default\"/> if there was no match.");
        AppendDoc(writer, $"{summary} {(caseSensitive ? "Case-sensitive." : "Ignores case.")}", returns, inputDoc, resultDoc);
        writer.AppendLine(Code($"public static bool {methodName}({spanType} input, out {model.FullyQualifiedName} result) => {EnumTypeAlias}.{methodName}(input, {!caseSensitive}, out result);"));
        AppendDoc(writer, summary, returns, inputDoc, ("ignoreCase", "Whether to ignore case."), resultDoc);
        var signature = $"public static bool {methodName}({spanType} input, bool ignoreCase, out {model.FullyQualifiedName} result)";
        if (members.Count < DirectParserComparisonThreshold)
        {
            using var methodWriter = writer.StartBraced(signature);
            foreach (var member in members.OrderBy(static member => member.Token, StringComparer.Ordinal))
            {
                methodWriter.AppendSimpleIf(GetDirectParserCondition(member.Token, isBytes), $"result = {EnumTypeAlias}.{member.Member.Name}; return true;");
            }
            methodWriter.AppendLine("result = default;");
            methodWriter.AppendLine("return false;");
        }
        else
        {
            // A one-liner, so it inlines into its callers; where ignoreCase is a constant (as in the overload above), the
            // branch folds away and the call goes straight to the right parser.
            writer.AppendLine($"{signature} => ignoreCase ? {ParserModeName(classMembers, methodName, ignoreCase: true)}(input, out result) : {ParserModeName(classMembers, methodName, ignoreCase: false)}(input, out result);");
            AppendPackedParser(model, members, methodName, isBytes, useTable, classMembers);
        }
    }

    private static string ParserMatch(EnumMemberModel member) => $"result = {EnumTypeAlias}.{member.Name}; return true;";

    /// <summary>
    /// The tokens an ignore-case parser must distinguish: one per case-insensitively distinct token (keyed by its
    /// upper-cased form), preferring a non-Unknown member, as the case-sensitive dedupe does. Without this, tokens
    /// differing only by case would become duplicate case labels.
    /// </summary>
    private static IEnumerable<(string Upper, EnumMemberModel Member)> DistinctIgnoringCase(IEnumerable<(EnumMemberModel Member, string Token)> members) =>
        members.GroupBy(static member => member.Token.ToUpperInvariant(), StringComparer.Ordinal)
            .Select(static group => (group.Key, group.OrderBy(static member => IsUnknownMember(member.Member) ? 1 : 0).First().Member))
            .OrderBy(static member => member.Key, StringComparer.Ordinal);

    /// <summary>Above this many tokens in total, each input length gets its own private helper method per case mode, so no single method nears the size at which the JIT stops optimizing.</summary>
    private const int PackedHelperThreshold = 256;

    /// <summary>One input length's tokens, split by what the packed switches can match.</summary>
    private sealed class PackedBucket
    {
        public int Length;
        /// <summary>All-ASCII spellings, for the case-sensitive switch.</summary>
        public List<(EnumMemberModel Member, string Token)> ExactAscii = [];
        /// <summary>All-ASCII spellings upper-cased, one per case-insensitively distinct token, for the ignore-case switch.</summary>
        public List<(EnumMemberModel Member, string Token)> IgnoreAscii = [];
        /// <summary>Spellings with a non-ASCII character, compared directly and case-sensitively.</summary>
        public List<(EnumMemberModel Member, string Token)> ExactNonAscii = [];
        /// <summary>Spellings with a non-ASCII character, compared directly when ignoring case (see <see cref="AppendPackedParser"/>).</summary>
        public List<(EnumMemberModel Member, string Token)> IgnoreNonAscii = [];

        /// <summary>How the case-sensitive switch hashes, or <see langword="null"/> for the binary search.</summary>
        public HashPlan? ExactHash;
        /// <summary>How the ignore-case switch hashes, or <see langword="null"/> for the binary search.</summary>
        public HashPlan? IgnoreHash;

        public List<(EnumMemberModel Member, string Token)> Ascii(bool ignoreCase) => ignoreCase ? IgnoreAscii : ExactAscii;
        public List<(EnumMemberModel Member, string Token)> NonAscii(bool ignoreCase) => ignoreCase ? IgnoreNonAscii : ExactNonAscii;
        public HashPlan? Hash(bool ignoreCase) => ignoreCase ? IgnoreHash : ExactHash;
    }

    /// <summary>
    /// A hash the generator found for one length's tokens: combine the first <see cref="Windows"/> packed windows,
    /// multiply by <see cref="Multiplier"/>, and keep the top <see cref="Bits"/> bits as a slot.
    /// </summary>
    private sealed class HashPlan
    {
        public int Windows;
        public ulong Multiplier;
        public int Bits;
        /// <summary>The tokens in each slot, at most <see cref="MaxHashChain"/> of them.</summary>
        public List<(EnumMemberModel Member, string Token)>[] Slots = [];
    }

    /// <summary>
    /// A length with more ASCII tokens than this gets a hashed switch (unless <c>NoHashedParsing</c>). Measured on the
    /// 25-member benchmark enum: hashing its 16 same-length names made varied input 24% faster and nothing slower;
    /// also hashing its 6 others gained nothing, as a binary search over that few is already about 3 comparisons.
    /// </summary>
    private const int HashedBucketThreshold = 8;

    /// <summary>The most tokens one slot may hold; the generator falls back to the binary search if no multiplier it tries gets there.</summary>
    private const int MaxHashChain = 3;

    /// <summary>How many multipliers the generator tries before settling for the best it found.</summary>
    private const int HashCandidates = 512;

    /// <summary>
    /// Folds packed windows into one value: each window shifted left by its index, XORed together. Packed ASCII never
    /// sets a byte's top bit, so the shifts lose little; tokens whose folds collide just share a slot.
    /// </summary>
    private static ulong FoldWindows(string token, int windows, bool ignoreCase)
    {
        ulong folded = 0;
        var offsets = WindowOffsets(token.Length);
        for (var window = 0; window < windows; window++)
        {
            folded ^= PackAsciiConstant(token, offsets[window], ignoreCase) << window;
        }
        return folded;
    }

    /// <summary>
    /// Finds a multiply-shift hash for one length's tokens. A collision-free one would need about n² slots (the
    /// birthday problem), so it aims instead for a table about twice the token count with no slot holding more than
    /// <see cref="MaxHashChain"/> tokens, trying a fixed sequence of odd multipliers so the output is deterministic. It
    /// hashes only as many leading 8-character windows as tell the tokens apart (so a miss on long tokens with distinct
    /// starts packs only the start), and returns <see langword="null"/> when no candidate is good enough.
    /// </summary>
    private static HashPlan? FindHashPlan(int length, List<(EnumMemberModel Member, string Token)> tokens, bool ignoreCase)
    {
        if (tokens.Count <= HashedBucketThreshold)
        {
            return null;
        }
        var totalWindows = (length + 7) / 8;
        var windows = 1;
        var bestDistinct = -1;
        for (var candidate = 1; candidate <= totalWindows; candidate++)
        {
            var distinct = tokens.Select(token => FoldWindows(token.Token, candidate, ignoreCase)).Distinct().Count();
            if (distinct > bestDistinct)
            {
                bestDistinct = distinct;
                windows = candidate;
            }
        }
        var folded = tokens.Select(token => FoldWindows(token.Token, windows, ignoreCase)).ToArray();

        var bits = 1;
        while ((1 << bits) < tokens.Count * 2)
        {
            bits++;
        }
        var counts = new int[1 << bits];
        ulong bestMultiplier = 0;
        var bestScore = (MaxChain: int.MaxValue, Squares: long.MaxValue);
        var seed = 0x9E3779B97F4A7C15UL;
        for (var attempt = 0; attempt < HashCandidates; attempt++)
        {
            var multiplier = NextRandom(ref seed) | 1;

            Array.Clear(counts, 0, counts.Length);
            var maxChain = 0;
            long squares = 0;
            foreach (var value in folded)
            {
                var count = ++counts[(int)((value * multiplier) >> (64 - bits))];
                maxChain = Math.Max(maxChain, count);
                squares += 2 * count - 1;
            }
            if (maxChain < bestScore.MaxChain || (maxChain == bestScore.MaxChain && squares < bestScore.Squares))
            {
                bestScore = (maxChain, squares);
                bestMultiplier = multiplier;
                if (maxChain == 1)
                {
                    break;
                }
            }
            // With hundreds of tokens, no slot holding more than one is out of reach (the birthday problem again), so
            // settle for two once a fair number of candidates have had their chance.
            if (bestScore.MaxChain <= 2 && attempt >= 63)
            {
                break;
            }
        }
        if (bestScore.MaxChain > MaxHashChain)
        {
            return null;
        }

        var slots = new List<(EnumMemberModel Member, string Token)>[1 << bits];
        for (var index = 0; index < slots.Length; index++)
        {
            slots[index] = [];
        }
        for (var index = 0; index < tokens.Count; index++)
        {
            slots[(int)((folded[index] * bestMultiplier) >> (64 - bits))].Add(tokens[index]);
        }
        return new HashPlan { Windows = windows, Multiplier = bestMultiplier, Bits = bits, Slots = slots };
    }

    /// <summary>
    /// Where a length's 8-character windows start. A tail of 2 to 7 characters is covered by the last 8 characters
    /// instead, overlapping the window before it: one full-width load rather than several narrow ones. A 1-character
    /// tail stays as it is, because comparing that character directly is cheaper still.
    /// </summary>
    private static List<int> WindowOffsets(int length)
    {
        var offsets = new List<int>();
        for (var offset = 0; offset < length; offset += 8)
        {
            offsets.Add(offset > 0 && length - offset is > 1 and < 8 ? length - 8 : offset);
        }
        return offsets;
    }

    /// <summary>
    /// A lookup table for every ASCII token of 8 to 16 characters, whatever its length (.NET 10+; see
    /// <see cref="AppendTable"/>). <see cref="Shifts"/> gives each group of tokens an offset that moves them all to free
    /// slots, so each slot holds at most one token and a lookup never searches.
    /// </summary>
    private sealed class TablePlan
    {
        public ulong Seed;
        public byte[] Shifts = [];
        public (EnumMemberModel Member, string Token)?[] Slots = [];
    }

    /// <summary>The fewest tokens of 8 to 16 characters worth a table; below this, the switches are at least as fast.</summary>
    private const int TableThreshold = 8;

    /// <summary>How many seeds the generator tries before falling back to the switches. In practice the first few do.</summary>
    private const int TableSeeds = 64;

    private static bool FitsTable(int length) => length is >= 8 and <= 16;

    /// <summary>
    /// Places the tokens by "hash and displace": hash each to a group, then, largest group first, find the shift (0 to
    /// 255) that lands the whole group on free slots. The arithmetic must match the generated <c>FindSlot</c>'s.
    /// </summary>
    private static TablePlan? FindTablePlan(List<(EnumMemberModel Member, string Token)> tokens, bool ignoreCase)
    {
        if (tokens.Count < TableThreshold)
        {
            return null;
        }
        var slotCount = 8;
        while (slotCount * 4 < tokens.Count * 5)
        {
            slotCount *= 2;
        }
        var groupCount = 4;
        while (groupCount * 3 < tokens.Count)
        {
            groupCount *= 2;
        }
        var state = 0UL;
        for (var attempt = 0; attempt < TableSeeds; attempt++)
        {
            var seed = NextRandom(ref state);
            var plan = new TablePlan { Seed = seed, Shifts = new byte[groupCount], Slots = new (EnumMemberModel, string)?[slotCount] };
            var groups = tokens
                .Select(token => (Token: token, Hash: HashEnds(PackAsciiConstant(token.Token, 0, ignoreCase), PackAsciiConstant(token.Token, token.Token.Length - 8, ignoreCase), token.Token.Length, seed)))
                .GroupBy(item => (int)(item.Hash & (ulong)(groupCount - 1)))
                .OrderByDescending(static group => group.Count()).ThenBy(static group => group.Key);
            if (groups.All(group => TryPlace(plan, group.Key, group.ToList())))
            {
                return plan;
            }
        }
        return null;

        static bool TryPlace(TablePlan plan, int group, List<((EnumMemberModel Member, string Token) Token, ulong Hash)> items)
        {
            var slots = new int[items.Count];
            for (var shift = 0; shift <= byte.MaxValue; shift++)
            {
                var placed = 0;
                for (; placed < slots.Length; placed++)
                {
                    var hash = items[placed].Hash;
                    var slot = unchecked((int)(hash >> 32) + shift * ((int)(hash >> 48) | 1)) & (plan.Slots.Length - 1);
                    if (plan.Slots[slot] is not null || Array.IndexOf(slots, slot, 0, placed) >= 0)
                    {
                        break;
                    }
                    slots[placed] = slot;
                }
                if (placed < slots.Length)
                {
                    continue;
                }
                plan.Shifts[group] = (byte)shift;
                for (var index = 0; index < slots.Length; index++)
                {
                    plan.Slots[slots[index]] = items[index].Token;
                }
                return true;
            }
            return false;
        }
    }

    /// <summary>The generated <c>FindSlot</c>'s hash: both halves of a 128-bit product, XORed (netstandard2.0 has no <c>Math.BigMul</c> for <c>ulong</c>).</summary>
    private static ulong HashEnds(ulong head, ulong tail, int length, ulong seed)
    {
        unchecked
        {
            var left = head ^ seed;
            var right = tail + (ulong)length;
            ulong leftLow = (uint)left, leftHigh = left >> 32, rightLow = (uint)right, rightHigh = right >> 32;
            var middle = leftHigh * rightLow + ((leftLow * rightLow) >> 32);
            var middleLow = leftLow * rightHigh + (uint)middle;
            var high = leftHigh * rightHigh + (middle >> 32) + (middleLow >> 32);
            return high ^ (left * right);
        }
    }

    /// <summary>splitmix64: a fixed, well-mixed sequence of candidate multipliers and seeds, so the output is deterministic.</summary>
    private static ulong NextRandom(ref ulong state)
    {
        unchecked
        {
            state += 0x9E3779B97F4A7C15UL;
            var mixed = state;
            mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9UL;
            mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EBUL;
            return mixed ^ (mixed >> 31);
        }
    }

    private static bool IsAsciiToken(string token) => token.All(static character => character <= 0x7f);

    /// <summary>
    /// Parsing for enough tokens that comparing them one by one would be slow, for text and UTF-8 alike. The public method
    /// calls a private parser per case mode (<c>{Method}CaseSensitive</c>, <c>{Method}CaseInsensitive</c>), which
    /// switches on the input's length. Per length, it packs the input's first 8 characters (or bytes) into a
    /// <c>ulong</c> and switches on that (which the compiler lowers to a binary search over constants the generator
    /// computed), then confirms a candidate by packing and comparing the rest of the input 8 characters at a time; or,
    /// for a length with many tokens, hashes the packed input into a jump table (see <see cref="AppendHashedSwitch"/>).
    /// Ignoring case upper-cases eight packed characters at once, against pre-upper-cased constants.
    /// </summary>
    /// <remarks>
    /// The approach is inspired by StackExchange.Redis's AsciiHash (eng/StackExchange.Redis.Build/AsciiHash.md). It
    /// replaced a C# <c>switch</c> over string constants for text, which Roslyn lowers to a hash of the whole input once
    /// there are many same-length cases, and which needed the input upper-cased into a buffer first to ignore case.
    /// <para>
    /// Only ASCII packs; a token with any other character is compared directly. Ignoring case, text compares those with
    /// <see cref="StringComparison.OrdinalIgnoreCase"/>, like the small-enum path and <c>Enum.TryParse</c>. That never
    /// equates a non-ASCII character with an ASCII one (not even 'ſ' with 'S', which invariant upper-casing would), so
    /// non-ASCII input can never match an ASCII token, and packing text simply returns a value no token has for it.
    /// UTF-8 keeps its rule: non-ASCII tokens match case-sensitively.
    /// </para>
    /// </remarks>
    private static void AppendPackedParser(EnumModel model, List<(EnumMemberModel Member, string Token)> members, string methodName, bool isBytes, bool useTable, PrivateMembers classMembers)
    {
        var buckets = members.GroupBy(member => GetInputLength(member.Token, isBytes)).OrderBy(static group => group.Key).Select(group =>
        {
            var bucket = new PackedBucket { Length = group.Key };
            foreach (var member in group.OrderBy(static member => member.Token, StringComparer.Ordinal))
            {
                (IsAsciiToken(member.Token) ? bucket.ExactAscii : bucket.ExactNonAscii).Add(member);
            }
            bucket.IgnoreAscii = DistinctIgnoringCase(bucket.ExactAscii).Select(static member => (member.Member, Token: member.Upper)).ToList();
            bucket.IgnoreNonAscii = isBytes
                ? bucket.ExactNonAscii
                : bucket.ExactNonAscii.GroupBy(static member => member.Token, StringComparer.OrdinalIgnoreCase)
                    .Select(static group => group.OrderBy(static member => IsUnknownMember(member.Member) ? 1 : 0).First())
                    .ToList();
            return bucket;
        }).ToList();

        // On .NET 10+, a table takes the ASCII tokens of 8 to 16 characters; the switches keep the rest.
        var tableName = classMembers.FreeName($"{methodName}Table");
        TablePlan? exactTable = null, ignoreTable = null;
        if (useTable && !model.NoHashedParsing)
        {
            exactTable = FindTablePlan(buckets.Where(static bucket => FitsTable(bucket.Length)).SelectMany(static bucket => bucket.ExactAscii).ToList(), ignoreCase: false);
            ignoreTable = FindTablePlan(buckets.Where(static bucket => FitsTable(bucket.Length)).SelectMany(static bucket => bucket.IgnoreAscii).ToList(), ignoreCase: true);
            foreach (var bucket in buckets.Where(static bucket => FitsTable(bucket.Length)))
            {
                if (exactTable is not null)
                {
                    bucket.ExactAscii = [];
                }
                if (ignoreTable is not null)
                {
                    bucket.IgnoreAscii = [];
                }
            }
            // Text and UTF-8 pack to the same values, so the two parsers share one set of tables.
            if (!isBytes && (exactTable ?? ignoreTable) is not null)
            {
                classMembers.Add(classWriter =>
                {
                    using var tableWriter = classWriter.StartBraced($"private static class {tableName}");
                    AppendTable(tableWriter, model, exactTable, "Exact", ignoreCase: false);
                    AppendTable(tableWriter, model, ignoreTable, "IgnoreCase", ignoreCase: true);
                });
            }
        }
        if (!model.NoHashedParsing)
        {
            foreach (var bucket in buckets)
            {
                bucket.ExactHash = FindHashPlan(bucket.Length, bucket.ExactAscii, ignoreCase: false);
                bucket.IgnoreHash = FindHashPlan(bucket.Length, bucket.IgnoreAscii, ignoreCase: true);
            }
        }
        List<PackedBucket> Searched(bool ignoreCase) => buckets.Where(bucket => bucket.Ascii(ignoreCase).Count > 0 || bucket.NonAscii(ignoreCase).Count > 0).ToList();

        var useHelpers = Math.Max(buckets.Sum(static bucket => bucket.ExactAscii.Count + bucket.ExactNonAscii.Count), buckets.Sum(static bucket => bucket.IgnoreAscii.Count + bucket.IgnoreNonAscii.Count)) > PackedHelperThreshold;
        var spanType = isBytes ? ByteSpanAlias : CharSpanAlias;
        string HelperName(bool ignoreCase, int length) => classMembers.FreeName(Code($"{methodName}__{(ignoreCase ? "IgnoreCase" : "Exact")}{length}"));

        classMembers.Add(classWriter =>
        {
            foreach (var ignoreCase in new[] { false, true })
            {
                using var modeWriter = classWriter.StartBraced($"private static bool {ParserModeName(classMembers, methodName, ignoreCase)}({spanType} input, out {model.FullyQualifiedName} result)");
                var searched = Searched(ignoreCase);
                if ((ignoreCase ? ignoreTable : exactTable) is { } table)
                {
                    AppendTableLookup(modeWriter, table, $"{tableName}.{(ignoreCase ? "IgnoreCase" : "Exact")}", ignoreCase, missIsFinal: searched.Count > 0 && !searched.Any(static bucket => FitsTable(bucket.Length)));
                }
                if (!useHelpers)
                {
                    AppendHashLocals(modeWriter, searched, ignoreCase);
                }
                if (searched.Count > 0)
                {
                    using var lengthSwitch = modeWriter.StartSwitchCases("switch (input.Length)");
                    foreach (var bucket in searched)
                    {
                        var caseValue = Code($"{bucket.Length}");
                        if (bucket.Length == 0)
                        {
                            // The empty string: the length alone is the match, so there's nothing to compare.
                            var (emptyMember, _) = bucket.Ascii(ignoreCase)[0];
                            lengthSwitch.AddCase(caseValue, "\"\"", caseWriter => caseWriter.AppendLine(ParserMatch(emptyMember)), "");
                        }
                        else if (useHelpers)
                        {
                            lengthSwitch.AddCase(caseValue, caseWriter => caseWriter.AppendLine($"return {HelperName(ignoreCase, bucket.Length)}(input, out result);"), "");
                        }
                        else
                        {
                            lengthSwitch.AddCase(caseValue, caseWriter => AppendPackedBucket(caseWriter, bucket, ignoreCase, isBytes), "break;");
                        }
                    }
                }
                modeWriter.AppendLine("result = default;");
                modeWriter.AppendLine("return false;");
            }
        });

        if (useHelpers)
        {
            classMembers.Add(classWriter =>
            {
                foreach (var ignoreCase in new[] { true, false })
                {
                    foreach (var bucket in Searched(ignoreCase).Where(static bucket => bucket.Length > 0))
                    {
                        using var helperWriter = classWriter.StartBraced($"private static bool {HelperName(ignoreCase, bucket.Length)}({spanType} input, out {model.FullyQualifiedName} result)");
                        AppendHashLocals(helperWriter, [bucket], ignoreCase);
                        AppendPackedBucket(helperWriter.Writer, bucket, ignoreCase, isBytes);
                        helperWriter.AppendLine("result = default;");
                        helperWriter.AppendLine("return false;");
                    }
                }
            });
        }
    }

    /// <summary>
    /// The lookup in a <see cref="TablePlan"/>, ahead of the length switch. No branch in it depends on which token the
    /// input is, or on its length within 8 to 16, so varied input gives the CPU nothing to mispredict.
    /// </summary>
    private static void AppendTableLookup(CodeWriter.BracedWriter writer, TablePlan plan, string table, bool ignoreCase, bool missIsFinal)
    {
        using var rangeWriter = writer.StartBraced("if (input.Length is >= 8 and <= 16)");
        rangeWriter.AppendLine(Code($"var slot = {ParsingHelpersType}.FindSlot(input, {ignoreCase}, 0x{plan.Seed:X16}UL, {table}Shifts, {table}Windows, {table}Lengths);"));
        rangeWriter.AppendSimpleIf("slot >= 0", $"result = {table}Values[slot]; return true;");
        if (missIsFinal)
        {
            // Nothing below has these lengths, so skip the switch.
            rangeWriter.AppendLine("result = default;");
            rangeWriter.AppendLine("return false;");
        }
    }

    /// <summary>
    /// One case mode's table, as spans over static data in the assembly: per slot, the token's first and last 8 characters
    /// packed (side by side, to compare as one vector), its length (0 for an empty slot) and its member; and the shifts.
    /// </summary>
    private static void AppendTable(CodeWriter.BracedWriter writer, EnumModel model, TablePlan? plan, string prefix, bool ignoreCase)
    {
        if (plan is null)
        {
            return;
        }
        string Property(string type, string name) => $"internal static global::System.ReadOnlySpan<{type}> {prefix}{name} => ";
        writer.WriteComment(Code($"{plan.Slots.Count(static slot => slot is not null)} names of 8 to 16 characters{(ignoreCase ? ", upper-cased," : "")} in {plan.Slots.Length} slots."));
        if (plan.Slots.Any(static slot => slot is null))
        {
            writer.WriteComment("An empty slot has zero windows, length 0 and value `default`; no input matches length 0, so it's never returned.");
        }
        writer.AppendLine(Code($"{Property("byte", "Shifts")}[{string.Join(", ", plan.Shifts)}];"));
        writer.AppendLine($"{Property("ulong", "Windows")}[").Indent();
        foreach (var slot in plan.Slots)
        {
            writer.AppendLine(slot is { } used
                ? Code($"{PackAsciiConstant(used.Token, 0, ignoreCase)}UL, {PackAsciiConstant(used.Token, used.Token.Length - 8, ignoreCase)}UL, // {used.Token.ToCSharpStringLiteral()}")
                : "0UL, 0UL,");
        }
        writer.Unindent().AppendLine("];");
        writer.AppendLine(Code($"{Property("byte", "Lengths")}[{string.Join(", ", plan.Slots.Select(static slot => slot?.Token.Length ?? 0))}];"));
        writer.AppendLine($"{Property(model.FullyQualifiedName, "Values")}[{string.Join(", ", plan.Slots.Select(static slot => slot is { } used ? $"{EnumTypeAlias}.{used.Member.Name}" : "default"))}];");
    }

    /// <summary>
    /// Declares <c>hash0</c> for the binary-search switches (a length with one first window gets an <c>if</c> instead), and <c>hash1</c> if some of their candidates share their
    /// first 8 characters and are longer than that. Hashed switches declare their own locals.
    /// </summary>
    private static void AppendHashLocals(CodeWriter.BracedWriter writer, IEnumerable<PackedBucket> buckets, bool ignoreCase)
    {
        var searched = buckets.Where(bucket => bucket.Ascii(ignoreCase).Count > 0 && bucket.Hash(ignoreCase) is null).ToList();
        if (searched.Any(bucket => bucket.Ascii(ignoreCase).Select(token => PackAsciiConstant(token.Token, 0, ignoreCase)).Distinct().Count() > 1))
        {
            writer.AppendLine("ulong hash0;");
        }
        if (searched.Any(bucket => NeedsHash1(bucket.Length, bucket.Ascii(ignoreCase), ignoreCase)))
        {
            writer.AppendLine("ulong hash1;");
        }
    }

    private static bool NeedsHash1(int length, List<(EnumMemberModel Member, string Token)> tokens, bool ignoreCase) =>
        length - 8 > 1 && tokens.GroupBy(token => PackAsciiConstant(token.Token, 0, ignoreCase)).Any(static group => group.Count() > 1);

    /// <summary>One input length in one case mode: the packed switch over its ASCII tokens, then its non-ASCII tokens compared directly.</summary>
    private static void AppendPackedBucket(CodeWriter writer, PackedBucket bucket, bool ignoreCase, bool isBytes)
    {
        if (bucket.Hash(ignoreCase) is { } plan)
        {
            AppendHashedSwitch(writer, bucket.Length, plan, ignoreCase);
        }
        else if (bucket.Ascii(ignoreCase).Count > 0)
        {
            AppendPackedSwitch(writer, bucket.Length, bucket.Ascii(ignoreCase), ignoreCase);
        }
        foreach (var (member, token) in bucket.NonAscii(ignoreCase))
        {
            var literal = token.ToCSharpStringLiteral();
            var condition = isBytes
                ? $"input.SequenceEqual({literal}u8)"
                : ignoreCase
                    ? $"input.Equals({literal}.AsSpan(), {StringComparisonAlias}.OrdinalIgnoreCase)"
                    : $"input.SequenceEqual({literal}.AsSpan())";
            writer.AppendSimpleIf(condition, ParserMatch(member));
        }
    }

    /// <summary>
    /// <c>switch (hash0)</c> over the tokens' packed first 8 characters. Tokens sharing those (a common prefix) share a
    /// case, and are told apart by the rest of the input, packed and compared 8 characters at a time. When every token
    /// of the length has the same first 8 characters (often there's just one token), it's an <c>if</c> instead.
    /// </summary>
    private static void AppendPackedSwitch(CodeWriter writer, int length, List<(EnumMemberModel Member, string Token)> tokens, bool ignoreCase)
    {
        string Pack(int offset) => Code($"{ParsingHelpersType}.PackAscii{Math.Min(8, length - offset)}(input, {offset}, {ignoreCase})");
        string Constant(string token, int offset) => Code($"{PackAsciiConstant(token, offset, ignoreCase)}UL");

        var offsets = WindowOffsets(length);
        var groups = tokens.GroupBy(token => PackAsciiConstant(token.Token, 0, ignoreCase)).OrderBy(static group => group.Key).ToList();

        // Writes the checks for the tokens sharing one first window, once that window is known to match.
        void WriteGroup(CodeWriter groupWriter, List<(EnumMemberModel Member, string Token)> groupTokens, bool unconditional, bool sharedHash1)
        {
            if (sharedHash1)
            {
                groupWriter.AppendLine($"hash1 = {Pack(offsets[1])};");
            }
            foreach (var (member, token) in groupTokens)
            {
                if (unconditional)
                {
                    groupWriter.AppendLine(ParserMatch(member));
                    continue;
                }
                var conditions = new List<string>();
                foreach (var offset in offsets.Skip(1))
                {
                    conditions.Add(offset == offsets[1] && sharedHash1 ? $"hash1 == {Constant(token, offset)}" : WindowCondition(length, offset, token, ignoreCase));
                }
                groupWriter.WriteComment($"...{token.Substring(offsets[1]).ToCSharpStringLiteral()}");
                groupWriter.AppendSimpleIf(string.Join(" && ", conditions), ParserMatch(member));
            }
        }

        if (groups.Count == 1)
        {
            // One first window for the whole length: an if, not a one-case switch.
            var groupTokens = groups[0].ToList();
            if (groupTokens.Count == 1)
            {
                var (member, token) = groupTokens[0];
                var conditions = new List<string>();
                foreach (var offset in offsets)
                {
                    conditions.Add(WindowCondition(length, offset, token, ignoreCase));
                }
                writer.WriteComment(token.ToCSharpStringLiteral());
                writer.AppendSimpleIf(string.Join(" && ", conditions), ParserMatch(member));
                return;
            }
            writer.WriteComment(groupTokens[0].Token.Substring(0, Math.Min(8, length)).ToCSharpStringLiteral());
            writer.AppendIf($"{Pack(0)} == {Constant(groupTokens[0].Token, 0)}", groupWriter => WriteGroup(groupWriter, groupTokens, unconditional: false, sharedHash1: length - 8 > 1));
            return;
        }

        writer.AppendLine($"hash0 = {Pack(0)};");
        using var switchWriter = writer.StartSwitchCases("switch (hash0)");
        foreach (var group in groups)
        {
            var groupTokens = group.ToList();
            // A 1-character tail is compared directly, never packed, so it needs no hash1.
            var sharedHash1 = length - 8 > 1 && groupTokens.Count > 1;
            // A lone token of at most 8 characters is fully identified by its length and hash0 alone. Anything else ends
            // in a conditional check, so it needs a break (and a lone unconditional match mustn't get one: CS0162).
            var unconditional = groupTokens.Count == 1 && length <= 8;
            var comment = groupTokens[0].Token.Substring(0, Math.Min(8, length)).ToCSharpStringLiteral();
            switchWriter.AddCase(Code($"{group.Key}UL"), comment, caseWriter => WriteGroup(caseWriter, groupTokens, unconditional, sharedHash1), unconditional ? "" : "break;");
        }
    }

    private const string ParsingHelpersAliasLine = $"using {ParsingHelpersType} = global::FancyEnumGenerator.Generated.FancyEnumParsingHelpers;";

    /// <summary>Drops the parsing helpers' alias from a file that never calls them (an enum without parsers, or only small ones).</summary>
    private static string WithoutUnusedHelpersAlias(string source) =>
        source.Contains(ParsingHelpersType + ".") ? source : source.Replace(ParsingHelpersAliasLine + "\n", "").Replace(ParsingHelpersAliasLine + "\r\n", "");

    /// <summary>
    /// The hashed alternative to <see cref="AppendPackedSwitch"/> for lengths with many tokens: pack the input's leading
    /// windows, fold and multiply them into a slot, and <c>switch</c> on that. The slots run from 0 with none missing (the
    /// empty ones listed together), so the compiler emits a single jump table: one indirect jump, wherever the input falls
    /// and however much its candidates share, then at most <see cref="MaxHashChain"/> candidates checked in full.
    /// </summary>
    private static void AppendHashedSwitch(CodeWriter writer, int length, HashPlan plan, bool ignoreCase)
    {
        string Pack(int offset) => Code($"{ParsingHelpersType}.PackAscii{Math.Min(8, length - offset)}(input, {offset}, {ignoreCase})");
        string Window(int window) => Code($"window{window}");

        var offsets = WindowOffsets(length);
        using var block = writer.StartBraced(null);
        block.WriteComment(Code($"Hashed: {plan.Slots.Sum(static slot => slot.Count)} candidates in {plan.Slots.Length} slots, at most {plan.Slots.Max(static slot => slot.Count)} per slot."));
        for (var window = 0; window < plan.Windows; window++)
        {
            block.AppendLine($"var {Window(window)} = {Pack(offsets[window])};");
        }
        var folded = string.Join(" ^ ", Enumerable.Range(0, plan.Windows).Select(window => window == 0 ? Window(0) : Code($"({Window(window)} << {window})")));
        if (plan.Windows > 1)
        {
            folded = $"({folded})";
        }
        var slotExpression = Code($"(int)(unchecked({folded} * 0x{plan.Multiplier:X16}UL) >> {64 - plan.Bits})");
        using var switchWriter = block.StartSwitchCases($"switch ({slotExpression})");
        var empty = new List<string>();
        for (var slot = 0; slot < plan.Slots.Length; slot++)
        {
            var slotTokens = plan.Slots[slot];
            if (slotTokens.Count == 0)
            {
                empty.Add(Code($"{slot}"));
                continue;
            }
            var comment = string.Join(", ", slotTokens.Select(static token => token.Token.ToCSharpStringLiteral()));
            switchWriter.AddCase(Code($"{slot}"), comment, caseWriter =>
            {
                foreach (var (member, token) in slotTokens)
                {
                    var conditions = new List<string>();
                    for (var window = 0; window < offsets.Count; window++)
                    {
                        var offset = offsets[window];
                        conditions.Add(window < plan.Windows ? Code($"{Window(window)} == {PackAsciiConstant(token, offset, ignoreCase)}UL") : WindowCondition(length, offset, token, ignoreCase));
                    }
                    caseWriter.AppendSimpleIf(string.Join(" && ", conditions), ParserMatch(member));
                }
            }, "break;");
        }
        if (empty.Count > 0)
        {
            // Listed so the slots are contiguous and the switch compiles to one jump table, not a search over runs of slots.
            switchWriter.AddCase(string.Join(": case ", empty), "(empty)", static _ => { }, "break;");
        }
    }

    /// <summary>
    /// The check that the input's window at <paramref name="offset"/> matches <paramref name="token"/>'s: packed and
    /// compared, or for a window of one character, that character compared directly, which needs no ASCII check or
    /// upper-casing. Ignoring case, a letter is compared with its case bit (0x20) set, which only its two cases pass.
    /// </summary>
    private static string WindowCondition(int length, int offset, string token, bool ignoreCase)
    {
        var width = Math.Min(8, length - offset);
        if (width == 1)
        {
            var character = token[offset];
            return ignoreCase && character is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                ? Code($"(input[{offset}] | 0x20) == {ToCharLiteral((char)(character | 0x20))}")
                : Code($"input[{offset}] == {ToCharLiteral(character)}");
        }
        return Code($"{ParsingHelpersType}.PackAscii{width}(input, {offset}, {ignoreCase}) == {PackAsciiConstant(token, offset, ignoreCase)}UL");
    }

    private static string ToCharLiteral(char character) => character switch
    {
        '\\' => "'\\\\'",
        '\'' => "'\\''",
        >= ' ' and <= '~' => $"'{character}'",
        _ => Code($"'\\u{(int)character:X4}'"),
    };

    private static string GetDirectParserCondition(string token, bool isBytes)
    {
        var literal = token.ToCSharpStringLiteral();
        if (!isBytes)
        {
            return $"!ignoreCase ? input.SequenceEqual({literal}.AsSpan()) : input.Equals({literal}.AsSpan(), {StringComparisonAlias}.OrdinalIgnoreCase)";
        }
        return token.All(static character => character <= 0x7f)
            ? $"(!ignoreCase && input.SequenceEqual({literal}u8)) || (ignoreCase && {ParsingHelpersType}.AsciiEqualsIgnoreCase(input, {literal}u8))"
            : $"input.SequenceEqual({literal}u8)";
    }

    private static int GetInputLength(string token, bool isBytes) => isBytes ? global::System.Text.Encoding.UTF8.GetByteCount(token) : token.Length;

    private static ulong PackAsciiConstant(string value, int offset, bool ignoreCase)
    {
        ulong packed = 0;
        for (var index = 0; index < 8 && offset + index < value.Length; index++)
        {
            var character = value[offset + index];
            if (ignoreCase && character is >= 'a' and <= 'z')
            {
                character = (char)(character - 32);
            }
            packed |= (ulong)(byte)character << (index * 8);
        }
        return packed;
    }
}
