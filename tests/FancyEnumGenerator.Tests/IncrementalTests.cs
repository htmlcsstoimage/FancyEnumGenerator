using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FancyEnumGenerator.Tests;

/// <summary>
/// The generator runs on every keystroke in the IDE, so an edit that doesn't affect an enum must not re-emit its
/// source. That only holds if every model flowing through the pipeline is value-equatable; one stray symbol, syntax
/// node or Location in a model would silently make every run a cache miss, which these tests catch.
/// </summary>
public class IncrementalTests
{
    private const string EnumSource = """
        using FancyEnumGenerator.Attributes;

        namespace Demo;

        [FancyEnum, FancyEnumMemberMappingSettings("Label", ParseFrom = true)]
        public enum Fruit { Unknown, [FancyEnumMember("Label", "apple")] Apple, Banana }
        """;

    private static IncrementalStepRunReason[] OutputReasons(GeneratorRun run) =>
        run.Result.Results.Single().TrackedOutputSteps
            .SelectMany(static step => step.Value)
            .SelectMany(static step => step.Outputs)
            .Select(static output => output.Reason)
            .ToArray();

    /// <summary>
    /// The reasons for a named step's outputs. <see cref="IncrementalStepRunReason.Cached"/> means the step didn't run
    /// at all; <see cref="IncrementalStepRunReason.Unchanged"/> means it ran again and produced an equal result.
    /// </summary>
    private static IncrementalStepRunReason[] StepReasons(GeneratorRun run, string stepName) =>
        run.Result.Results.Single().TrackedSteps[stepName]
            .SelectMany(static step => step.Outputs)
            .Select(static output => output.Reason)
            .ToArray();

    /// <summary>
    /// <c>ForAttributeWithMetadataName</c> pairs every match with the new compilation, so reading an enum's symbols
    /// into its model reruns on every edit by design; that's cheap. Emitting its source (building the code, and
    /// searching for each hashed length's multiplier) must not: it reruns only when the model itself changes.
    /// </summary>
    [Fact]
    public void UnrelatedEditDoesNotReEmit()
    {
        var first = GeneratorHarness.Run(MemberSetSource);
        var second = first.Rerun(compilation => AddTree(compilation, "namespace Demo; public class Unrelated { }", first.ParseOptions));
        Assert.All(StepReasons(second, "FancyEnumModels"), static reason => Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"model was {reason}"));
        Assert.All(StepReasons(second, "FancyEnumEmit"), static reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
    }

    /// <summary>A real edit to one enum re-emits that enum only.</summary>
    [Fact]
    public void EditingOneEnumReEmitsOnlyThatEnum()
    {
        const string twoEnums = EnumSource + "\n[FancyEnum] public enum Other { Unknown, One, Two }";
        var first = GeneratorHarness.Run(twoEnums);
        var second = first.Rerun(compilation => ReplaceFirstTree(compilation, twoEnums.Replace("Banana }", "Banana, Cherry }"), first.ParseOptions));
        var reasons = StepReasons(second, "FancyEnumEmit");
        Assert.Equal(1, reasons.Count(static reason => reason == IncrementalStepRunReason.Modified));
        Assert.Equal(1, reasons.Count(static reason => reason == IncrementalStepRunReason.Cached));
    }

    private const string DiagnosedSource = """
        using FancyEnumGenerator.Attributes;

        namespace Demo;

        [FancyEnum(DefaultToStringBehavior = FancyEnumDefaultToStringBehavior.CustomFieldRequired, DefaultToStringCustomField = "Code")]
        public enum Coded
        {
            [FancyEnumMember("Code", "u")] Unknown,
            Missing,
        }
        """;

    /// <summary>
    /// Typing above an enum moves it, which changes its model, but not its source: emit is cached. A diagnostic raised
    /// while emitting (HENUM005, at the member missing its custom string) still lands on the member, where it now is.
    /// </summary>
    [Fact]
    public void TypingAboveAnEnumKeepsItsSourceCachedAndMovesItsDiagnostics()
    {
        var first = GeneratorHarness.Run(DiagnosedSource);
        var before = Assert.Single(first.GeneratorDiagnostics, static diagnostic => diagnostic.Id == "HENUM005");
        Assert.Equal(8, before.Location.GetLineSpan().StartLinePosition.Line);

        var second = first.Rerun(compilation => ReplaceFirstTree(compilation, "// one\n// two\n" + DiagnosedSource, first.ParseOptions));
        Assert.All(StepReasons(second, "FancyEnumEmit"), static reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        var after = Assert.Single(second.GeneratorDiagnostics, static diagnostic => diagnostic.Id == "HENUM005");
        Assert.Equal(10, after.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Equal(("// one\n// two\n" + DiagnosedSource).IndexOf("Missing,", StringComparison.Ordinal), after.Location.SourceSpan.Start);
    }

    private static Compilation AddTree(Compilation compilation, string source, CSharpParseOptions parseOptions) =>
        compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(source, parseOptions, path: $"Added{compilation.SyntaxTrees.Count()}.cs"));

    private static Compilation ReplaceFirstTree(Compilation compilation, string newSource, CSharpParseOptions parseOptions)
    {
        var original = compilation.SyntaxTrees.First();
        return compilation.ReplaceSyntaxTree(original, CSharpSyntaxTree.ParseText(newSource, parseOptions, path: original.FilePath));
    }

    [Fact]
    public void UnrelatedEditIsFullyCached()
    {
        var first = GeneratorHarness.Run(EnumSource);
        var second = first.Rerun(compilation => AddTree(compilation, "namespace Demo; public class Unrelated { }", first.ParseOptions));
        Assert.All(OutputReasons(second), static reason => Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"output was {reason}"));
    }

    [Fact]
    public void TriviaOnlyEditToTheEnumIsFullyCached()
    {
        var first = GeneratorHarness.Run(EnumSource);
        var second = first.Rerun(compilation => ReplaceFirstTree(compilation, EnumSource.Replace("namespace Demo;", "// a comment\nnamespace Demo;"), first.ParseOptions));
        Assert.All(OutputReasons(second), static reason => Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"output was {reason}"));
    }

    [Fact]
    public void RealEditToTheEnumRegenerates()
    {
        var first = GeneratorHarness.Run(EnumSource);
        var second = first.Rerun(compilation => ReplaceFirstTree(compilation, EnumSource.Replace("Banana }", "Banana, Cherry }"), first.ParseOptions));
        Assert.Contains(IncrementalStepRunReason.Modified, OutputReasons(second));
        Assert.Contains("Cherry", second.GeneratedSource("Fruit.FancyEnum.g.cs"));
    }

    private const string MemberSetSource = """
        using FancyEnumGenerator.Attributes;

        namespace Demo;

        [FancyEnumMemberSet, System.AttributeUsage(System.AttributeTargets.Field)]
        public sealed class MetaAttribute : System.Attribute { public string? Label { get; set; } }

        [FancyEnum]
        public enum Vegetable { Unknown, [Meta(Label = "carrot")] Carrot }
        """;

    [Fact]
    public void MemberSetEnumIsCached()
    {
        var first = GeneratorHarness.Run(MemberSetSource);
        var second = first.Rerun(compilation => AddTree(compilation, "namespace Demo; public class Unrelated { }", first.ParseOptions));
        Assert.All(OutputReasons(second), static reason => Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"output was {reason}"));
    }

    [Fact]
    public void EditingAMemberSetClassRegeneratesItsEnums()
    {
        var first = GeneratorHarness.Run(MemberSetSource);
        var second = first.Rerun(compilation => ReplaceFirstTree(compilation, MemberSetSource.Replace("public string? Label { get; set; }", "public string? Label { get; set; } public int Size { get; set; }"), first.ParseOptions));
        Assert.Contains(IncrementalStepRunReason.Modified, OutputReasons(second));
        Assert.Contains("Size", second.GeneratedSource("Vegetable.FancyEnum.g.cs"));
    }
}
