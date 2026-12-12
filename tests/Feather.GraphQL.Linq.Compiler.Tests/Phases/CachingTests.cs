using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Feather.GraphQL.Linq.Compiler.Tests.Phases;

/// <summary>
/// What a plain-data tree buys: an edit that does not change a query does not change what the
/// generator made of it.
/// </summary>
/// <remarks>
/// An incremental generator re-runs a step whose input changed, and then compares what the step
/// produced with what it produced last time. Only output compared by value can come out
/// <c>Unchanged</c> — which is what lets everything after it be skipped.
/// </remarks>
[TestFixture]
public class CachingTests
{
    private const string Query = """
        using System.Linq;
        using Feather.GraphQL;
        using Feather.GraphQL.Linq.Query;
        using Feather.GraphQL.Linq.Compiler.Tests.Base;
        using Feather.GraphQL.Tests.Models.Countries;
        using Feather.GraphQL.Tests.Models.Bookstore;
        using Feather.GraphQL.Tests.Models.People;
        using Feather.GraphQL.Tests.Models.EdgeCases;
        using Feather.GraphQL.Tests.Models.Client;

        public static partial class Snippet
        {
            [GraphQLQueryAcceptor]
            private static StringAcceptor _acceptor = new();

            [GraphQLQuery]
            private static IQueryable<BookCard> Cards(string title)
                => GraphQLQueryable.For<Book>("books")
                    .Where(b => b.Title == title && b.InPrint)
                    .Select(b => new BookCard(b.Title, b.Author.Name, b.Price));

            public static object Run() => Cards("Dune").ToArrayAsync(default);
            //EDIT
        }
        """;

    [Test]
    public void An_edit_that_does_not_change_the_query_leaves_its_tree_unchanged()
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview)
            .WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", "Feather.GraphQL.Linq.Generated")]);

        var tree = CSharpSyntaxTree.ParseText(Query, parse, path: "Snippet.cs");

        var compilation = CSharpCompilation.Create(
            "Caching", [tree], Base.SnippetReferences.All(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new CompiledQueryGenerator().AsSourceGenerator()],
            parseOptions: parse,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(compilation);

        // The same file, with a member added beside the query: the method is read again, and what
        // it reads as has to be found equal to last time.
        var edited = tree.WithChangedText(tree.GetText().WithChanges(
            new Microsoft.CodeAnalysis.Text.TextChange(
                new Microsoft.CodeAnalysis.Text.TextSpan(Query.IndexOf("//EDIT", StringComparison.Ordinal), "//EDIT".Length),
                "public static int Unrelated() => 42;")));

        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(tree, edited));

        var steps = driver.GetRunResult().Results.Single().TrackedSteps["Describe"];
        var reasons = steps.SelectMany(step => step.Outputs).Select(output => output.Reason).ToArray();

        Assert.That(reasons, Is.Not.Empty.And.All.EqualTo(IncrementalStepRunReason.Unchanged).Or.All.EqualTo(IncrementalStepRunReason.Cached));
    }
}
