using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace FancyEnumGenerator.Internal;

internal readonly record struct GeneratorLocationInfo(
    string? FilePath,
    int Start,
    int Length,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn)
{
    /// <summary>
    /// Set instead of a position in the models code generation sees (see <see cref="EnumModel.WithoutLocations"/>):
    /// what this points at (the enum, one of its members, or a mapping), resolved to a position only when a diagnostic
    /// is reported. Positions shift whenever text above them changes; keeping them out of those models keeps the
    /// generated source cached through such edits.
    /// </summary>
    public string? Reference { get; init; }

    public static GeneratorLocationInfo ReferenceTo(string reference) => new(null, 0, 0, 0, 0, 0, 0) { Reference = reference };

    public static GeneratorLocationInfo? FromLocation(Location? location)
    {
        if (location is null || location == Location.None || !location.IsInSource)
        {
            return null;
        }

        var sourceSpan = location.SourceSpan;
        var lineSpan = location.GetLineSpan();
        return new GeneratorLocationInfo(
            lineSpan.Path,
            sourceSpan.Start,
            sourceSpan.Length,
            lineSpan.StartLinePosition.Line,
            lineSpan.StartLinePosition.Character,
            lineSpan.EndLinePosition.Line,
            lineSpan.EndLinePosition.Character);
    }

    public Location ToLocation()
    {
        if (Reference is not null)
        {
            return Location.None;
        }
        return Location.Create(
            FilePath ?? string.Empty,
            new TextSpan(Start, Length),
            new LinePositionSpan(
                new LinePosition(StartLine, StartColumn),
                new LinePosition(EndLine, EndColumn)));
    }
}
