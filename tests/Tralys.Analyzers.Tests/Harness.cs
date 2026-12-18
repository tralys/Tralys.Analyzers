using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tralys.Analyzers.Tests;

static class Harness
{
    static readonly MetadataReference[] References =
    [
        .. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "harness.references"))
            .Select(path => MetadataReference.CreateFromFile(path)),
    ];

    static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    public static async Task<IEnumerable<(string Id, int Line)>> Analyze(
        DiagnosticAnalyzer analyzer,
        string source,
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? options = null
    )
    {
        var reported = await Compile(source, options)
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync();
        return reported.Select(Located);
    }

    public static async Task<IEnumerable<(string Id, int Line)>> AnalyzeGenerated(
        DiagnosticAnalyzer analyzer,
        IIncrementalGenerator generator,
        string source,
        params MetadataReference[] references
    ) => (await ReportGenerated(analyzer, generator, source, references)).Select(Located);

    public static async Task<ImmutableArray<Diagnostic>> ReportGenerated(
        DiagnosticAnalyzer analyzer,
        IIncrementalGenerator generator,
        string source,
        params MetadataReference[] references
    ) =>
        await CompileGenerated("Sample", generator, source, references)
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync();

    public static MetadataReference ReferenceGenerated(
        string name,
        IIncrementalGenerator generator,
        string source
    ) => CompileGenerated(name, generator, source, []).ToMetadataReference();

    static Compilation CompileGenerated(
        string name,
        IIncrementalGenerator generator,
        string source,
        MetadataReference[] references
    )
    {
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source, Parse, name + ".cs")],
            [.. References, .. references],
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        CSharpGeneratorDriver
            .Create([generator.AsSourceGenerator()], parseOptions: Parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        var broken = generated
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (broken.Length > 0)
            throw new InvalidOperationException(
                string.Join("\n", broken.Select(d => d.ToString()))
            );
        return generated;
    }

    public static IEnumerable<(string Id, int Line)> Generate(
        IIncrementalGenerator generator,
        string source
    )
    {
        CSharpGeneratorDriver
            .Create([generator.AsSourceGenerator()], parseOptions: Parse)
            .RunGeneratorsAndUpdateCompilation(Compile(source), out _, out var reported);
        return reported.Select(Located);
    }

    static CSharpCompilation Compile(
        string source,
        Func<CSharpCompilationOptions, CSharpCompilationOptions>? options = null
    )
    {
        var defaults = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable
        );
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText(source, Parse, "Sample.cs")],
            References,
            options?.Invoke(defaults) ?? defaults
        );
        var broken = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (broken.Length > 0)
            throw new InvalidOperationException(
                string.Join("\n", broken.Select(d => d.ToString()))
            );
        return compilation;
    }

    static (string Id, int Line) Located(Diagnostic diagnostic) =>
        (diagnostic.Id, diagnostic.Location.GetLineSpan().StartLinePosition.Line);

    public static int LineOf(string source, string text) =>
        Array.FindIndex(source.Split('\n'), line => line.Contains(text, StringComparison.Ordinal));
}
