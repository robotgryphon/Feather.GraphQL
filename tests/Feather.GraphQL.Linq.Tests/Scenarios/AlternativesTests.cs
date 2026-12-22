using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Searches that say "or", and ones that say "and" about the same field twice: HotChocolate's
/// <c>or:</c> and <c>and:</c> lists.
/// </summary>
[TestFixture]
public class AlternativesTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";

    private const string Refusal = "its predicate is outside the shape the compiler prints";

    private static string Books(string filter, string variables = "")
        => "query" + variables + " { books(where: { " + filter + " }) { " + Fields + " } }";

    /// <summary>One search box over two fields: one parameter, so one variable, in two places.</summary>
    [Test]
    public void A_search_box_over_title_or_author()
    {
        string term = "Dune";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Title == term || b.Author.Name == term))
            .Variable(term);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "or: [{ title: { eq: $term } }, { author: { name: { eq: $term } } }]", "($term: String)")));
            Assert.That(query.Variables, Is.EqualTo("""{"term":"Dune"}"""));
        });
    }

    /// <summary>However a run of <c>||</c> is parenthesized, it is one list.</summary>
    [Test]
    public void A_run_of_alternatives_is_one_list()
    {
        var plain = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf" || b.Genre == "fantasy" || b.Pages < 200));
        var grouped = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf" || (b.Genre == "fantasy" || b.Pages < 200)));

        Assert.Multiple(() =>
        {
            Assert.That(plain.Document, Is.EqualTo(Books(
                "or: [{ genre: { eq: \"sf\" } }, { genre: { eq: \"fantasy\" } }, { pages: { lt: 200 } }]")));
            Assert.That(grouped.Document, Is.EqualTo(plain.Document));
        });
    }

    /// <summary>Alternatives beside other conditions: the list is one more member of the object.</summary>
    [Test]
    public void Alternatives_beside_a_condition()
    {
        string genre = "sf";
        decimal budget = 10m;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.InPrint && (b.Genre == genre || b.Price < budget)))
            .Variable(genre)
            .Variable(budget);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "inPrint: { eq: true }, or: [{ genre: { eq: $genre } }, { price: { lt: $budget } }]",
                "($genre: String, $budget: Decimal)")));
            Assert.That(query.Variables, Is.EqualTo("""{"genre":"sf","budget":10}"""));
            Assert.That(query.Tree, Does.Contain("where inPrint eq true and (genre eq $genre or price lt $budget)"));
        });
    }

    /// <summary><c>&amp;&amp;</c> binds tighter, so each alternative may be several conditions.</summary>
    [Test]
    public void Alternatives_of_several_conditions_each()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf" && b.Price < 10m || b.InPrint && (b.Pages < 200 || b.Pages > 900)));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "or: [{ genre: { eq: \"sf\" }, price: { lt: 10 } }, "
                + "{ inPrint: { eq: true }, or: [{ pages: { lt: 200 } }, { pages: { gt: 900 } }] }]")));
            Assert.That(query.Tree, Does.Contain(
                "where ((genre eq \"sf\" and price lt 10) or (inPrint eq true and (pages lt 200 or pages gt 900)))"));
        });
    }

    /// <summary>Two sets of alternatives both have to hold, and one object has one <c>or</c>.</summary>
    [Test]
    public void Two_sets_of_alternatives_are_an_and_of_ors()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf" || b.Genre == "fantasy")
            .Where(b => b.Price < 10m || b.Pages > 500));

        Assert.That(query.Document, Is.EqualTo(Books(
            "or: [{ genre: { eq: \"sf\" } }, { genre: { eq: \"fantasy\" } }], "
            + "and: [{ or: [{ price: { lt: 10 } }, { pages: { gt: 500 } }] }]")));
    }

    /// <summary>The same operation on one field twice: the repeats go in the <c>and:</c> list.</summary>
    [Test]
    public void Excluding_several_titles()
    {
        string first = "Dune";
        string second = "Emma";
        string third = "Ulysses";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Title != first && b.Title != second && b.Title != third && b.InPrint))
            .Variable(first)
            .Variable(second)
            .Variable(third);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "title: { neq: $first }, inPrint: { eq: true }, and: [{ title: { neq: $second } }, { title: { neq: $third } }]",
                "($first: String, $second: String, $third: String)")));
            Assert.That(query.Variables, Is.EqualTo("""{"first":"Dune","second":"Emma","third":"Ulysses"}"""));
        });
    }

    /// <summary>Alternatives about one element, under each quantifier.</summary>
    [Test]
    public void Alternatives_inside_a_quantifier()
    {
        string critic = "Ursula";
        ReviewSource[] trusted = [ReviewSource.StaffPick];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => r.Rating == 5 && (r.Reviewer == critic || trusted.Contains(r.Source)))
                    && !b.Reviews.Any(r => r.Rating == 1 || r.Rating == 2)))
            .Variable(critic)
            .Variable(trusted);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(Books(
                "reviews: { some: { rating: { eq: 5 }, or: [{ reviewer: { eq: $critic } }, { source: { in: $trusted } }] }, "
                + "none: { or: [{ rating: { eq: 1 } }, { rating: { eq: 2 } }] } }",
                "($critic: String, $trusted: [ReviewSource])")));
            Assert.That(query.Variables, Is.EqualTo("""{"critic":"Ursula","trusted":["STAFF_PICK"]}"""));
        });
    }

    /// <summary>Quantifiers as the alternatives.</summary>
    [Test]
    public void Quantifiers_as_alternatives()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => !b.Reviews.Any() || b.Reviews.All(r => r.Rating > 3)));

        Assert.That(query.Document, Is.EqualTo(Books(
            "or: [{ reviews: { any: false } }, { reviews: { all: { rating: { gt: 3 } } } }]")));
    }

    /// <summary>A string's own filter has both lists, so an element of a list of strings does too.</summary>
    [Test]
    public void Alternatives_over_a_list_of_strings()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Tags.Any(t => t == "classic" || t == "signed") && b.Tags.All(t => t != "worn" && t != "torn")));

        Assert.That(query.Document, Is.EqualTo(Books(
            "tags: { some: { or: [{ eq: \"classic\" }, { eq: \"signed\" }] }, "
            + "all: { neq: \"worn\", and: [{ neq: \"torn\" }] } }")));
    }

    /// <summary>A number's filter has neither, and the server would reject one.</summary>
    [Test]
    public void Alternatives_over_a_list_of_numbers_are_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<BookRatings>("books").Where(b => b.Ratings.Any(r => r == 1 || r == 5))),
            says: Refusal);

    /// <summary>An alternative the compiler cannot read refuses the whole filter, not just itself.</summary>
    [Test]
    public void An_unreadable_alternative_is_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.InPrint || b.Title.StartsWith("D"))),
            says: Refusal);

    /// <summary>
    /// A superset shares the <c>and</c> with a repeated condition: its list becomes one filter of it.
    /// </summary>
    [Test]
    public void A_superset_beside_a_repeated_condition()
    {
        HashSet<string> wanted = ["classic", "signed"];

        var query = new CompiledQuery(GraphQLQueryable.For<Shelved>("books")
                .Where(b => b.Tags.IsSupersetOf(wanted) && b.Title != "Dune" && b.Title != "Emma"))
            .Variable(wanted);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.Contain(
                "(where: { title: { neq: \"Dune\" }, and: [{ and: $wanted }, { title: { neq: \"Emma\" } }] })"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"wanted":[{"tags":{"some":{"eq":"classic"}}},{"tags":{"some":{"eq":"signed"}}}]}"""));
        });
    }

    /// <summary>
    /// With no values a superset is always true, but its empty list is dropped by the server, which
    /// would make the alternative vanish instead.
    /// </summary>
    [Test]
    public void A_superset_as_an_alternative_is_refused()
    {
        HashSet<string> wanted = [];

        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Shelved>("books")
                    .Where(b => b.Tags.IsSupersetOf(wanted) || b.Title == "Dune"))
                .Variable(wanted),
            says: Refusal);
    }

    /// <summary>Both lists travel in the filter's JSON the same way.</summary>
    [Test]
    public void Both_lists_in_a_filter_kept_in_one_variable()
    {
        string term = "Dune";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where(b => (b.Title == term || b.Author.Name == term) && b.Pages != 1 && b.Pages != 2))
            .Variable(term);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($where: BookFilterInput) { books(where: $where) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"where":{"or":[{"title":{"eq":"Dune"}},{"author":{"name":{"eq":"Dune"}}}],"pages":{"neq":1},"and":[{"pages":{"neq":2}}]}}"""));
        });
    }

    /// <summary>Alternatives written at the call read its locals, as any condition there does.</summary>
    [Test]
    public void Alternatives_at_the_call_read_its_locals()
    {
        decimal budget = 20m;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books"))
            .Local(budget)
            .Ending("Where(b => b.InPrint || b.Price <= budget).ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.Contain("(where: { or: [{ inPrint: { eq: true } }, { price: { lte: $budget } }] })"));
            Assert.That(query.Variables, Is.EqualTo("""{"budget":20}"""));
        });
    }

    /// <summary>Alternatives in a method and in one built on it both have to hold.</summary>
    [Test]
    public void Alternatives_in_two_layers()
    {
        string author = "Herbert";
        decimal budget = 20m;

        var query = CompiledQuery.Written<Book>("Listed(author).Where(b => b.Price <= budget || b.Title == author)")
            .Declare("""
                [GraphQLQuery]
                private static IQueryable<Book> Listed(string who)
                    => GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == who || b.InPrint);
                """)
            .Variable(author)
            .Variable(budget);

        Assert.That(query.Document, Is.EqualTo(Books(
            "or: [{ author: { name: { eq: $author } } }, { inPrint: { eq: true } }], "
            + "and: [{ or: [{ price: { lte: $budget } }, { title: { eq: $author } }] }]",
            "($author: String, $budget: Decimal)")));
    }
}
