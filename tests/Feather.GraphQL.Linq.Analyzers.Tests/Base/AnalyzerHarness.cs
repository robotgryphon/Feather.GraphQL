using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Feather.GraphQL.Linq.Analyzers.Tests.Base;

/// <summary>
/// Compiles a snippet against the real library and runs the analyzer over it.
/// </summary>
/// <remarks>
/// Hand-rolled rather than pulled from Microsoft.CodeAnalysis.Testing: the whole harness is one
/// compilation and one call, and the diagnostics it must not report are as interesting as the
/// ones it must, so the assertions read better written out.
/// </remarks>
internal static class AnalyzerHarness
{
    private static readonly ImmutableArray<MetadataReference> _references = BuildReferences();

    /// <summary>The library IDs the analyzer raised, in source order.</summary>
    public static string[] Diagnose(string snippet)
    {
        string source = $"{Preamble}\n        return {snippet}\n    }}\n}}\n";

        var compilation = CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source)],
            _references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        // A snippet that does not compile would make any analyzer result meaningless.
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();

        Assert.That(errors, Is.Empty, $"snippet did not compile: {string.Join("; ", errors.Select(e => e.ToString()))}");

        var analyzed = compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new ProjectionAnalyzer(), new UnboundedQueryAnalyzer()))
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

        return [.. analyzed.OrderBy(d => d.Location.SourceSpan.Start).Select(d => d.Id)];
    }

    /// <summary>
    /// The bookstore the snippets project over: a book whose author leads back to it, a member
    /// that nests without cycling, and one that is scalars all the way down.
    /// </summary>
    private const string Preamble = """
        using System.Collections.Generic;
        using System.Linq;
        using Feather.GraphQL.Linq.Query;

        public class Book
        {
            public string Title { get; set; } = "";
            public Author Author { get; set; } = new();
            public Dimensions? Size { get; set; }
            public Contents? Contents { get; set; }
            public Contents? Appendix { get; set; }
            public string[] Tags { get; set; } = [];

            /// <summary>The shape FGQL014 is for, with a converter saying it is one value.</summary>
            public Excerpt Excerpt { get; set; } = new();

            /// <summary>The shape FGQL014 is for, with the converter on the member instead.</summary>
            [System.Text.Json.Serialization.JsonConverter(typeof(ContentsConverter))]
            public Contents? Preview { get; set; }
        }

        [System.Text.Json.Serialization.JsonConverter(typeof(ExcerptConverter))]
        public class Excerpt
        {
            public Chapter[] Chapters { get; set; } = [];
        }

        public sealed class ExcerptConverter : System.Text.Json.Serialization.JsonConverter<Excerpt>
        {
            public override Excerpt Read(
                ref System.Text.Json.Utf8JsonReader reader,
                System.Type typeToConvert,
                System.Text.Json.JsonSerializerOptions options) => new();

            public override void Write(
                System.Text.Json.Utf8JsonWriter writer,
                Excerpt value,
                System.Text.Json.JsonSerializerOptions options) => writer.WriteNullValue();
        }

        public sealed class ContentsConverter : System.Text.Json.Serialization.JsonConverter<Contents>
        {
            public override Contents Read(
                ref System.Text.Json.Utf8JsonReader reader,
                System.Type typeToConvert,
                System.Text.Json.JsonSerializerOptions options) => new();

            public override void Write(
                System.Text.Json.Utf8JsonWriter writer,
                Contents value,
                System.Text.Json.JsonSerializerOptions options) => writer.WriteNullValue();
        }

        public class Author
        {
            public string Name { get; set; } = "";
            public string Country { get; set; } = "";
            public IReadOnlyCollection<Book> Books { get; set; } = [];
        }

        public class Dimensions
        {
            public string Width { get; set; } = "";
            public string Height { get; set; } = "";
        }

        public class Contents
        {
            public Chapter[] Chapters { get; set; } = [];
        }

        public class Chapter
        {
            public string Title { get; set; } = "";
        }

        public class NotQueryable
        {
            public Contents? Contents { get; set; }
        }

        public static class Snippet
        {
            // A snippet writes its own chain, so the analyzer can see where it starts — which is
            // now the only thing marking a queryable as this library's.
            public static object? Run(IQueryable<Book> loose, IQueryable<NotQueryable> others)
            {
        """;

    private static ImmutableArray<MetadataReference> BuildReferences()
    {
        var references = ImmutableArray.CreateBuilder<MetadataReference>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                references.Add(MetadataReference.CreateFromFile(assembly.Location));
        }

        // Loaded on demand, so it may not be in the AppDomain yet.
        references.Add(MetadataReference.CreateFromFile(
            typeof(Feather.GraphQL.Linq.Query.GraphQLQueryable).Assembly.Location));

        string core = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (string name in new[] { "System.Runtime.dll", "netstandard.dll", "System.Linq.Expressions.dll", "System.Collections.dll" })
        {
            string path = Path.Combine(core, name);
            if (File.Exists(path))
                references.Add(MetadataReference.CreateFromFile(path));
        }

        return references.Distinct().ToImmutableArray();
    }
}
