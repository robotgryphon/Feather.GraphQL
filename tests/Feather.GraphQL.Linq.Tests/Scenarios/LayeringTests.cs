using Feather.GraphQL.Linq.Compiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Building one query on another: a base chain written once, and each scenario adding its own
/// filters, ordering, page and projection to it.
/// </summary>
/// <remarks>
/// The base is a <c>[GraphQLQuery]</c> method like any other, and the scenario is one whose chain
/// starts from a call to it. Nothing is called at run time: the base's chain is read as the start
/// of the scenario's, so the scenario compiles to one document, with the values the base was handed
/// written in or bound to the scenario's own variables.
/// </remarks>
[TestFixture]
public class LayeringTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";

    private const string ByAuthor = """
        [GraphQLQuery]
        private static IQueryable<Book> ByAuthor(string author)
            => GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == author);
        """;

    /// <summary>A scenario adds a filter of its own, which joins the base's in one conjunction.</summary>
    [Test]
    public void A_scenario_adds_a_filter_to_its_base()
    {
        string author = "Herbert";
        decimal budget = 20m;

        var query = CompiledQuery.Written<Book>("ByAuthor(author).Where(b => b.Price <= budget)")
            .Declare(ByAuthor)
            .Variable(author)
            .Variable(budget)
            .Replies("""{"data":{"books":[]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Is.EqualTo(
                "query($author: String, $budget: Decimal) { books(where: { author: { name: { eq: $author } }, "
                + "price: { lte: $budget } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Herbert","budget":20}"""));
        });
    }

    /// <summary>A scenario projects, orders and pages what its base filters.</summary>
    [Test]
    public void A_scenario_projects_orders_and_pages_its_base()
    {
        string author = "Herbert";

        var query = CompiledQuery.Written<string>(
                "ByAuthor(author).OrderBy(b => b.Title).Take(5).Select(b => b.Title)")
            .Declare(ByAuthor)
            .Variable(author)
            .Replies("""{"data":{"books":[{"title":"Dune"}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Does.Contain("where: { author: { name: { eq: $author } } }"));
            Assert.That(query.Document, Does.Contain("take: 5"));
            Assert.That(query.Document, Does.Contain("{ title }"));
            Assert.That((string[])query.Result!, Is.EqualTo(new[] { "Dune" }));
        });
    }

    /// <summary>A constant handed to the base is written into the document, as it would be in the base.</summary>
    [Test]
    public void A_constant_handed_to_the_base_is_written_in()
    {
        var query = CompiledQuery.Written<Book>("ByAuthor(\"Herbert\").Where(b => b.InPrint)")
            .Declare(ByAuthor);

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Is.EqualTo(
                "query { books(where: { author: { name: { eq: \"Herbert\" } }, inPrint: { eq: true } }) { "
                + Fields + " } }"));
            Assert.That(query.Variables, Is.Null);
        });
    }

    /// <summary>A parameter of another name stays a variable, named after the scenario's parameter.</summary>
    [Test]
    public void A_renamed_parameter_is_the_scenarios_variable()
    {
        string writer = "Herbert";

        var query = CompiledQuery.Written<Book>("ByAuthor(writer)")
            .Declare(ByAuthor)
            .Variable(writer);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.StartWith("query($writer: String) { books(where: { author: { name: { eq: $writer } } })"));
            Assert.That(query.Variables, Is.EqualTo("""{"writer":"Herbert"}"""));
        });
    }

    /// <summary>Layers stack: a scenario may build on a method that builds on another.</summary>
    [Test]
    public void Layers_stack()
    {
        string author = "Herbert";
        int pages = 300;

        var query = CompiledQuery.Written<Book>("Long(author, pages).Where(b => b.InPrint)")
            .Declare(ByAuthor)
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<Book> Long(string author, int pages)
                    => ByAuthor(author).Where(b => b.Pages >= pages);
                """)
            .Variable(author)
            .Variable(pages);

        Assert.That(query.Document, Does.Contain(
            "where: { author: { name: { eq: $author } }, pages: { gte: $pages }, inPrint: { eq: true } }"));
    }

    /// <summary>A base's projection is copied as written, so the parameters it reads have to be passed on by name.</summary>
    [Test]
    public void A_base_projection_reading_a_renamed_parameter_is_refused()
    {
        string writer = "Herbert";

        var query = CompiledQuery.Written<string>("Labelled(writer)")
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<string> Labelled(string author)
                    => GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == author).Select(b => author + b.Title);
                """)
            .Variable(writer);

        Assert.Multiple(() =>
        {
            Assert.That(query.Declined, Does.Contain("pass it on as a parameter of the same name"));
            Assert.That(query.Underlined, Is.EqualTo("author"));
        });
    }

    /// <summary>The same projection compiles when the parameter is passed on under its own name.</summary>
    [Test]
    public void A_base_projection_reading_a_forwarded_parameter_compiles()
    {
        string author = "Herbert";

        var query = CompiledQuery.Written<string>("Labelled(author).Take(1)")
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<string> Labelled(string author)
                    => GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == author).Select(b => author + b.Title);
                """)
            .Variable(author)
            .Replies("""{"data":{"books":[{"title":"Dune"}]}}""");

        Assert.That((string[])query.Result!, Is.EqualTo(new[] { "HerbertDune" }));
    }

    /// <summary>A filter after the base's Select would name the projection's members as fields.</summary>
    [Test]
    public void A_filter_after_the_bases_select_is_refused()
    {
        var query = CompiledQuery.Written<string>("Titles().Where(t => t != \"\")")
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<string> Titles()
                    => GraphQLQueryable.For<Book>("books").Select(b => b.Title);
                """);

        Assert.Multiple(() =>
        {
            Assert.That(query.Declined, Does.Contain("after the chain's Select"));
            Assert.That(query.Underlined, Is.EqualTo("Where"));
        });
    }

    /// <summary>A filter after the base's page would be sent as one before it, which asks something else.</summary>
    [Test]
    public void A_filter_after_the_bases_page_is_refused()
    {
        var query = CompiledQuery.Written<Book>("FirstFive().Where(b => b.InPrint)")
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<Book> FirstFive()
                    => GraphQLQueryable.For<Book>("books").Take(5);
                """);

        Assert.That(query.Declined, Does.Contain("after the chain took a page"));
    }

    /// <summary>A value the scenario computes is not one a document can carry.</summary>
    [Test]
    public void A_computed_argument_is_refused()
    {
        string author = "Herbert";

        var query = CompiledQuery.Written<Book>("ByAuthor(author.ToUpperInvariant())")
            .Declare(ByAuthor)
            .Variable(author);

        Assert.Multiple(() =>
        {
            Assert.That(query.Declined, Does.Contain("neither one of its own parameters nor a constant"));
            Assert.That(query.Underlined, Is.EqualTo("author.ToUpperInvariant()"));
        });
    }

    /// <summary>Calling the base inside a scenario is not a call left without a terminal.</summary>
    [Test]
    public void The_base_call_is_not_reported_as_unterminated()
    {
        string author = "Herbert";

        var query = CompiledQuery.Written<Book>("ByAuthor(author).Where(b => b.InPrint)")
            .Declare(ByAuthor)
            .Variable(author);

        Assert.That(query.Diagnostics, Does.Not.Contain("FGQL018"));
    }
}

/// <summary>A base declared in another file of the same type, which is read against its own file.</summary>
[TestFixture]
public class LayeringAcrossFilesTests
{
    [Test]
    public void A_base_in_another_file_is_read_in_its_own()
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview)
            .WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", "Feather.GraphQL.Linq.Generated")]);

        const string basis = """
            using System.Linq;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Tests.Models.Bookstore;

            public static partial class Catalogue
            {
                [GraphQLQuery]
                private static IQueryable<Book> ByAuthor(string author)
                    => GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == author);
            }
            """;

        const string scenario = """
            using System.Linq;
            using System.Threading.Tasks;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Linq.Tests.Base;
            using Feather.GraphQL.Tests.Models.Bookstore;

            public static partial class Catalogue
            {
                [GraphQLQueryAcceptor]
                private static StringAcceptor _acceptor = new();

                [GraphQLQuery]
                private static IQueryable<string> Cheap(string author, decimal budget)
                    => ByAuthor(author).Where(b => b.Price <= budget).Select(b => b.Title);

                public static Task<string[]> Run() => Cheap("Herbert", 20m).ToArrayAsync(default);
            }
            """;

        var compilation = CSharpCompilation.Create(
            "Layered",
            [
                CSharpSyntaxTree.ParseText(basis, parse, path: "Basis.cs"),
                CSharpSyntaxTree.ParseText(scenario, parse, path: "Scenario.cs")
            ],
            SnippetReferences.All(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        CSharpGeneratorDriver
            .Create([new CompiledQueryGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var compiled, out var reported);

        var errors = compiled.GetDiagnostics().Concat(reported)
            .Where(d => d.Severity == DiagnosticSeverity.Error);

        string generated = string.Concat(compiled.SyntaxTrees.Skip(2).Select(t => t.ToString()));

        Assert.Multiple(() =>
        {
            Assert.That(errors, Is.Empty);
            Assert.That(generated, Does.Contain(
                "books(where: { author: { name: { eq: $author } }, price: { lte: $budget } }) { title }"));
        });
    }
}
