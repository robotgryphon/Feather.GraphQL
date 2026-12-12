using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Feather.GraphQL.Linq.Compiler.Tests;

/// <summary>
/// Where a compiled query is declared, where it is sent, and how it has to be called.
/// </summary>
/// <remarks>
/// <para>
/// A compiled query is a pair: the call to a <c>[GraphQLQuery]</c> method, and the async terminal
/// applied straight to it. Both are replaced, and the request goes to the declaring type's
/// <c>[GraphQLQueryAcceptor]</c>. Everything here is about the shape around a chain rather than
/// the chain — the type it is declared in, the member it is sent through, the code that calls it
/// — which is why these cases write the whole type out instead of going through
/// <see cref="CompiledQuery"/>, whose type is always the one that works.
/// </para>
/// <para>
/// Each of the rules is reported rather than left to the compiler, because breaking one does not
/// fail a build on its own: a query nothing intercepts runs its real body, which builds a
/// queryable nothing can run, and the first anyone hears of it is a throw.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledQueryCallTests
{
    /// <summary>The acceptor every type here has unless a case says otherwise.</summary>
    private const string Acceptor = "[GraphQLQueryAcceptor] private static StringAcceptor _acceptor = new();";

    /// <summary>
    /// What one run of the generators produced.
    /// </summary>
    /// <param name="Source">The compiled query's file, or null when nothing was compiled.</param>
    /// <param name="Sender">The method added to the type to send its queries, or null.</param>
    /// <param name="Diagnostics">What the generators and the analyzer reported, as IDs.</param>
    /// <param name="Reported">The same diagnostics, for a case that reads a message or a location.</param>
    /// <param name="Trees">The compilation's files, which a diagnostic's location is found in.</param>
    private sealed record Result(
        string? Source, string? Sender, string[] Diagnostics, Diagnostic[] Reported, IEnumerable<SyntaxTree> Trees)
    {
        /// <summary>The source a diagnostic covers, which is what an editor draws a squiggle under.</summary>
        public string Under(Diagnostic diagnostic) => Squiggle.Under(diagnostic, Trees) ?? "";
    }

    /// <summary>
    /// Compiles a type's members, runs the generators and the analyzer, and returns what came out.
    /// </summary>
    /// <param name="members">The members, calls included: interception is by location, so a query nobody calls produces nothing.</param>
    /// <param name="type">The type's declaration, for a case about the type.</param>
    /// <param name="acceptor">The member queries are sent through, for a case about the acceptor.</param>
    private static Result Run(
        string members,
        string type = "public static partial class Snippet",
        string acceptor = Acceptor)
    {
        string source = $$"""
            using System;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Linq.Compiler.Tests;
            using Feather.GraphQL.Linq.Compiler.Tests.Base;
            using Feather.GraphQL.Tests.Models.Countries;
            using Feather.GraphQL.Tests.Models.Bookstore;
            using Feather.GraphQL.Tests.Models.People;
            using Feather.GraphQL.Tests.Models.EdgeCases;
            using Feather.GraphQL.Tests.Models.Client;

            {{type}}
            {
                {{acceptor}}

                {{members}}
            }
            """;

        // The same opt-in the package ships, because what is generated is an interceptor and a
        // compilation without it rejects every one of them.
        var parse = new CSharpParseOptions(LanguageVersion.Preview)
            .WithFeatures([new KeyValuePair<string, string>(
                "InterceptorsNamespaces", "Feather.GraphQL.Linq.Generated")]);

        var compilation = CSharpCompilation.Create(
            "Called" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source, parse, path: "Snippet.cs")],
            SnippetReferences.All(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        Assert.That(Errors(compilation), Is.Empty, "the snippet did not compile");

        CSharpGeneratorDriver
            .Create([new CompiledQueryGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out var generated);

        // What came out has to compile, which is the one thing reading the generated text cannot
        // tell. Asserted for every case rather than for the ones that think to ask.
        Assert.That(Errors(compiled), Is.Empty, "the generated code did not compile");

        var analyzed = compilation
            .WithAnalyzers([new CompilableQueryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

        var trees = compiled.SyntaxTrees.Skip(1)
            .Select(tree => (Path: Path.GetFileName(tree.FilePath), Text: tree.ToString()))
            .ToList();

        string? Find(Func<string, bool> path) => trees.Where(t => path(t.Path)).Select(t => t.Text).FirstOrDefault();

        Diagnostic[] reported = [.. generated, .. analyzed];

        return new Result(
            Find(p => p.StartsWith("GraphQLCompiledQuery", StringComparison.Ordinal)),
            Find(p => p.StartsWith("GraphQLAcceptor", StringComparison.Ordinal)),
            [.. reported.Select(d => d.Id)],
            reported,
            compiled.SyntaxTrees);
    }

    /// <summary>What a compilation rejects, as a message a failing case can read.</summary>
    private static string[] Errors(Compilation compilation)
        => [.. compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())];

    private static int Occurrences(string? text, string value)
    {
        int count = 0;

        for (int i = text?.IndexOf(value, StringComparison.Ordinal) ?? -1; i >= 0;
            i = text!.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
