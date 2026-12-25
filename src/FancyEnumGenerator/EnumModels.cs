namespace FancyEnumGenerator;

internal sealed record EnumModel
{
    public string Namespace { get; init; } = "";
    public string Name { get; init; } = "";
    public string GeneratedName { get; init; } = "";
    public string HintName { get; init; } = "";
    public string FullyQualifiedName { get; init; } = "";
    public string UnderlyingType { get; init; } = "int";
    public string Accessibility { get; init; } = "internal";
    public bool NoInlineArray { get; init; }
    public FancyEnumValuesType ValuesType { get; init; }
    /// <summary>Whether ValuesType was set explicitly (enum, assembly or MSBuild), so an unavailable choice is worth reporting.</summary>
    public bool ValuesTypeIsExplicit { get; init; }
    public GeneratorLocationInfo? Location { get; init; }
    public bool AllowNonContiguous { get; init; }
    public bool AllowNoUnknown { get; init; }
    public bool IncludeObsolete { get; init; }
    public FancyEnumDefaultToStringBehavior DefaultToStringBehavior { get; init; }
    public string? DefaultToStringCustomField { get; init; }
    public bool CreateTryFormat { get; init; }
    public bool CreateByteParsing { get; init; }
    public bool CreateIsValidPrefix { get; init; }
    public bool NoHashedParsing { get; init; }
    public bool EnableToStringFancyCache { get; init; }
    /// <summary>Whether EnableToStringFancyCache was set on the enum itself, so not being able to is worth reporting.</summary>
    public bool EnableToStringFancyCacheIsOnEnum { get; init; }
    public bool ParseCaseSensitive { get; init; } = true;
    public bool GenerateParseMethods { get; init; } = true;
    public bool UseGeneratedFileSuffix { get; init; } = true;
    public bool IsFlags { get; init; }
    public EquatableArray<EnumMemberModel> Members { get; init; }
    public EquatableArray<MappingSettingsModel> MappingSettings { get; init; }
    public EquatableArray<DiagnosticInfo> Diagnostics { get; init; }
    /// <summary>Whether an unsupported container (HENUM007) means no source can be generated for this enum.</summary>
    public bool HasUnsupportedContainer { get; init; }

    private const string EnumReference = "enum";
    private static string MemberReference(string name) => "member:" + name;
    private static string MappingReference(string fieldName) => "mapping:" + fieldName;

    /// <summary>
    /// This model as code generation sees it: every location replaced by a reference to what it points at, and the
    /// extraction diagnostics left out (they're reported from the full model). Typing above an enum moves its locations
    /// but leaves this equal, so its source isn't regenerated. <see cref="ResolveLocation"/> turns references back
    /// into positions.
    /// </summary>
    public EnumModel WithoutLocations() => this with
    {
        Location = GeneratorLocationInfo.ReferenceTo(EnumReference),
        Members = Members.Select(static member => member with { Location = GeneratorLocationInfo.ReferenceTo(MemberReference(member.Name)) }).ToEquatableArray(),
        MappingSettings = MappingSettings.Select(static settings => settings with { Location = GeneratorLocationInfo.ReferenceTo(MappingReference(settings.FieldName)) }).ToEquatableArray(),
        Diagnostics = default,
    };

    /// <summary>The position a reference from <see cref="WithoutLocations"/> stands for in this (full) model.</summary>
    public GeneratorLocationInfo? ResolveLocation(GeneratorLocationInfo? location)
    {
        if (location?.Reference is not { } reference)
        {
            return location;
        }
        if (reference == EnumReference)
        {
            return Location;
        }
        foreach (var member in Members)
        {
            if (reference == MemberReference(member.Name))
            {
                return member.Location;
            }
        }
        foreach (var settings in MappingSettings)
        {
            if (reference == MappingReference(settings.FieldName))
            {
                return settings.Location;
            }
        }
        return Location;
    }
}

internal sealed record EnumMemberModel
{
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public string? DisplayName { get; init; }
    public string? EnumMemberValue { get; init; }
    public string? JsonStringEnumMemberName { get; init; }
    public decimal NumericValue { get; init; }
    public bool ExcludeFromValues { get; init; }
    public EquatableArray<MemberMappingModel> Mappings { get; init; }
    public GeneratorLocationInfo? Location { get; init; }
}

internal sealed record MappingSettingsModel
{
    public string FieldName { get; init; } = "";
    public GeneratorLocationInfo? Location { get; init; }
    public string? ReturnType { get; init; }
    /// <summary>Whether <see cref="ReturnType"/> is a reference type other than string, whose "not matched" fallback is therefore null.</summary>
    public bool IsNonStringReferenceType { get; init; }
    public FancyEnumMemberFallbackOption NotDefined { get; init; }
    public string? NotDefinedExpression { get; init; }
    public string? NotMatchedExpression { get; init; }
    public string? NotDefinedStringValue { get; init; }
    public string? NotMatchedStringValue { get; init; }
    public bool ReturnNullOnNotMatched { get; init; }
    public bool ThrowOnNotMatched { get; init; }
    public bool CreateTryFormat { get; init; }
    public bool IncludeUtf8Value { get; init; }
    public bool EnableStaticLookupCache { get; init; }
    public bool ParseFrom { get; init; }
    /// <summary>Explicitly set for this field, or null to inherit the enum's resolved <see cref="EnumModel.ParseCaseSensitive"/>.</summary>
    public bool? ParseCaseSensitive { get; init; }
}

/// <summary>
/// A <see cref="FancyEnumMemberSetAttribute"/>-marked attribute class, analyzed once (not once per enum using it):
/// its mapped fields, how each public constructor's parameters feed them, and any problems with the class itself.
/// </summary>
internal sealed record MemberSetShapeModel
{
    /// <summary>The attribute class, fully qualified: the key enums look shapes up by.</summary>
    public string FullyQualifiedName { get; init; } = "";
    public EquatableArray<MemberSetFieldModel> Fields { get; init; }
    public EquatableArray<MemberSetConstructorModel> Constructors { get; init; }
    public EquatableArray<DiagnosticInfo> Diagnostics { get; init; }
}

internal sealed record MemberSetFieldModel
{
    public string PropertyName { get; init; } = "";
    public string FieldName { get; init; } = "";
    public string ReturnType { get; init; } = "";
    /// <summary>The shape-level fallback settings from the property's FancyEnumMemberSetItem, if any.</summary>
    public MappingSettingsModel Settings { get; init; } = new();
}

internal sealed record MemberSetConstructorModel
{
    /// <summary>The constructor's parameter types, fully qualified and comma-joined: identifies which overload an attribute application bound to.</summary>
    public string Signature { get; init; } = "";
    /// <summary>For each parameter, in order, the name of the property it feeds, or "" if it resolves to none (reported as HENUM013).</summary>
    public EquatableArray<string> ParameterProperties { get; init; }
}

internal sealed record MemberMappingModel
{
    public string FieldName { get; init; } = "";
    public string ReturnType { get; init; } = "string";
    /// <summary>Whether <see cref="ReturnType"/> is a reference type other than string, whose "not matched" fallback is therefore null.</summary>
    public bool IsNonStringReferenceType { get; init; }
    public string Expression { get; init; } = "";
    public string? StringValue { get; init; }
    public bool HasStaticMemberSource { get; init; }
}

/// <summary>What the current target supports, read from its preprocessor symbols (the same ones the generated <c>#if</c> blocks test).</summary>
internal readonly record struct TargetFeatures(bool HasCreateSpan, bool HasInlineArray, bool HasSaturatingNarrow)
{
    public static TargetFeatures From(IEnumerable<string> preprocessorSymbols)
    {
        var symbols = preprocessorSymbols as ICollection<string> ?? preprocessorSymbols.ToArray();
        return new TargetFeatures(symbols.Contains("NET7_0_OR_GREATER"), symbols.Contains("NET8_0_OR_GREATER"), symbols.Contains("NET10_0_OR_GREATER"));
    }
}
