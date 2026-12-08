namespace FancyEnumGenerator.Internal;

internal sealed record GenResult
{
    public string SourceCode { get; init; } = "";
    public string? FileName { get; init; }
    /// <summary>The enum's fully-qualified name, to match these diagnostics back to its full model.</summary>
    public string EnumName { get; init; } = "";
    public EquatableArray<DiagnosticInfo> Diagnostics { get; init; }
}
