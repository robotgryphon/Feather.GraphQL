using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>A filter written as GraphQL, for what no predicate can say.</summary>
[TestFixture]
public class RawFilterTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";
    private const string Alone = "it has to be the only Where in the chain";

    private static string Books(string filter, string variables = "")
        => "query" + variables + " { books(where: " + filter + ") { " + Fields + " } }";

    /// <summary>The string is the argument, as it was written.</summary>
    [Test]
    public void The_string_is_the_filter()
    {
        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("{ title: { startsWith: \"The $5 (\\\"Dune\\\") }\" } }"))
            .Replies("""{"data":{"books":[]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books("{ title: { startsWith: \"The $5 (\\\"Dune\\\") }\" } }")));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Result, Is.Empty);
        });
    }

    /// <summary>A <c>$name</c> is the method's parameter, one variable however often it is read.</summary>
    [Test]
    public void A_name_in_it_is_the_methods_parameter()
    {
        string term = "Dune";
        decimal budget = 20m;

        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("{ or: [{ title: { contains: $term } }, { genre: { contains: $term } }], price: { nlt: $budget } }"))
            .Variable(term)
            .Variable(budget);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "{ or: [{ title: { contains: $term } }, { genre: { contains: $term } }], price: { nlt: $budget } }",
                "($term: String, $budget: Decimal)")));
            Assert.That(query.Variables, Is.EqualTo("""{"term":"Dune","budget":20}"""));
        });
    }

    /// <summary>Lists and enums are declared and written as a predicate's are.</summary>
    [Test]
    public void Lists_and_enums_are_written_as_the_schema_names_them()
    {
        ReviewSource source = ReviewSource.StaffPick;
        ReviewSource[] banned = [ReviewSource.Customer, ReviewSource.VerifiedPurchase];
        string[] genres = ["sf"];

        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("{ genre: { nin: $genres }, reviews: { some: { source: { eq: $source } }, none: { source: { in: $banned } } } }"))
            .Variable(source)
            .Variable(banned)
            .Variable(genres);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.StartWith(
                "query($genres: [String], $source: ReviewSource, $banned: [ReviewSource]) "));
            Assert.That(query.Variables, Is.EqualTo(
                """{"genres":["sf"],"source":"STAFF_PICK","banned":["CUSTOMER","VERIFIED_PURCHASE"]}"""));
        });
    }

    /// <summary>A constant is as good as a literal, and its line breaks survive the trip.</summary>
    [Test]
    public void A_constant_over_several_lines()
    {
        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where(Unsaid))
            .Declare("private const string Unsaid = \"\\n{\\n  title: { nstartsWith: \\\"A\\\" }\\n}\\n\";");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books("{\n  title: { nstartsWith: \"A\" }\n}")));
            Assert.That(query.Body, Does.Contain("{\\n  title: { nstartsWith: "));
        });
    }

    private const string Unsaid = "\n{\n  title: { nstartsWith: \"A\" }\n}\n";

    /// <summary>The filter argument's name can come with it, as it can with a predicate.</summary>
    [Test]
    public void The_argument_can_be_named_with_it()
    {
        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where("search", "{ title: { contains: \"x\" } }"));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(search: { title: { contains: \"x\" } }) { " + Fields + " } }"));
    }

    /// <summary>It has no form but the literal, so keeping filters in one variable does not reach it.</summary>
    [Test]
    public void It_is_in_the_document_even_when_filters_are_not()
    {
        string term = "Dune";

        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where("{ title: { contains: $term } }"))
            .Variable(term);

        Assert.That(query.Document, Is.EqualTo(Books("{ title: { contains: $term } }", "($term: String)")));
    }

    /// <summary>The rest of the chain is untouched by it.</summary>
    [Test]
    public void The_chain_around_it_works_as_ever()
    {
        string term = "Dune";
        int size = 5;

        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("{ title: { contains: $term } }").OrderBy(b => b.Title).Take(size).Select(b => b.Title))
            .Variable(term)
            .Variable(size);

        Assert.That(query.Document, Is.EqualTo(
            "query($term: String, $order: [BookSortInput!], $size: Int) "
            + "{ books(where: { title: { contains: $term } }, order: $order, take: $size) { title } }"));
    }

    [Test]
    public void A_predicate_after_it_is_refused()
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where("{ inPrint: { eq: true } }").Where(b => b.Pages > 3)),
            says: Alone, at: "Where");

    [Test]
    public void A_predicate_before_it_is_refused()
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where(b => b.Pages > 3).Where("{ inPrint: { eq: true } }")),
            says: Alone, at: "Where");

    [Test]
    public void A_predicate_of_another_shape_beside_it_is_refused()
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("{ inPrint: { eq: true } }").Where((BookSearch s) => s.AuthorName == "x")),
            says: Alone, at: "Where");

    [Test]
    public void Two_of_them_are_refused()
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where("{ inPrint: { eq: true } }").Where("{ pages: { gt: 3 } }")),
            says: Alone, at: "Where");

    [Test]
    public void A_string_known_only_at_run_time_is_refused()
    {
        string filter = "{ inPrint: { eq: true } }";

        CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where(filter)).Variable(filter),
            says: "has to be a constant", at: "filter");
    }

    [Test]
    public void A_name_that_is_no_parameter_is_refused()
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where("{ title: { eq: $term } }")),
            says: "reads '$term'");

    [Test]
    public void A_parameter_the_schema_may_call_anything_is_refused()
    {
        TimeSpan length = TimeSpan.Zero;

        CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books").Where("{ length: { eq: $length } }")).Variable(length),
            says: "would be a guess");
    }

    /// <summary>Anything but one closed object would run into the document around it.</summary>
    [TestCase("title: { eq: 1 }", "has to start with '{'")]
    [TestCase("{ title: { eq: 1 }", "missing a closing '}'")]
    [TestCase("{ a: [1 }", "closes nothing")]
    [TestCase("{ a: 1 }) { isbn } x: books(where: { a: 1 }", "goes on after its closing '}'")]
    [TestCase("{ a: \"x }", "not closed")]
    [TestCase("{ a: 1 # one\n }", "has a comment")]
    [TestCase("{ a: b(c: 1) }", "outside a string")]
    [TestCase("{ \"title\": { \"eq\": 1 } }", "without quotes")]
    public void Text_that_is_not_an_input_object_is_refused(string filter, string says)
        => CompiledQueryAssert.Declines(
            CompiledQuery.Unbuilt(
                () => GraphQLQueryable.For<Book>("books").Where(filter),
                "() => GraphQLQueryable.For<Book>(\"books\").Where("
                    + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(filter, quote: true) + ")"),
            says: says);

    private const string Base = """
        [GraphQLQuery]
        private static IQueryable<Book> Titled(string who)
            => GraphQLQueryable.For<Book>("books").Where("{ title: { contains: $who } }");
        """;

    /// <summary>A base's parameter is what it was handed, even where the outer method has one of the same name.</summary>
    [Test]
    public void A_bases_parameter_is_what_it_was_handed()
    {
        string term = "Dune";
        int who = 3;

        var query = CompiledQuery.Written<Book>("Titled(term).Take(who)").Declare(Base).Variable(term).Variable(who);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.StartWith(
                "query($term: String, $who: Int) { books(where: { title: { contains: $term } }, take: $who)"));
            Assert.That(query.Variables, Is.EqualTo("""{"term":"Dune","who":3}"""));
        });
    }

    [Test]
    public void A_constant_handed_to_a_base_is_written_in()
        => Assert.That(CompiledQuery.Written<Book>("Titled(\"Dune\").Take(3)").Declare(Base).Document,
            Does.StartWith("query { books(where: { title: { contains: \"Dune\" } }, take: 3)"));

    [Test]
    public void A_predicate_over_such_a_base_is_refused()
    {
        string term = "Dune";

        CompiledQueryAssert.Declines(
            CompiledQuery.Written<Book>("Titled(term).Where(b => b.InPrint)").Declare(Base).Variable(term),
            says: Alone);
    }

    [Test]
    public void A_string_at_the_call_reads_the_methods_parameter()
    {
        string term = "Dune";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Take(3), "GraphQLQueryable.For<Book>(\"books\")")
            .Variable(term)
            .Ending("Where(\"{ title: { contains: $term } }\").ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.StartWith("query($term: String) { books(where: { title: { contains: $term } })"));
            Assert.That(query.Variables, Is.EqualTo("""{"term":"Dune"}"""));
        });
    }
}
