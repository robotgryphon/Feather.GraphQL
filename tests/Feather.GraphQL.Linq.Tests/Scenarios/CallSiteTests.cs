using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Operators written where a query method is called, before its terminal: each call customizing
/// the shared query with values of its own.
/// </summary>
/// <remarks>
/// The call's operators are compiled into a query of the call's own, printed at build time like
/// any other. What the call's lambdas capture is read back out of the expression tree C# builds for
/// them, and sent as variables named after what it was written as.
/// </remarks>
[TestFixture]
public class CallSiteTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";

    private static CompiledQuery ByAuthor(string author)
        => new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Author.Name == author))
            .Variable(author);

    /// <summary>A filter of the call's own joins the method's, its value a local of the caller.</summary>
    [Test]
    public void A_filter_at_the_call_reads_a_local()
    {
        decimal budget = 20m;

        var query = ByAuthor("Herbert")
            .Local(budget)
            .Ending("Where(b => b.Price <= budget).ToArrayAsync(default)")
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

    /// <summary>The call orders, pages by a local and projects: the projection runs over what comes back.</summary>
    [Test]
    public void The_call_orders_pages_and_projects()
    {
        int size = 3;

        var query = ByAuthor("Herbert")
            .Local(size)
            .Ending("OrderBy(b => b.Title).ThenByDescending(b => b.Price).Take(size).Select(b => b.Title).ToListAsync(default)")
            .Replies("""{"data":{"books":[{"title":"Dune"},{"title":"Dune Messiah"}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Does.Contain("take: $size"));
            Assert.That(query.Document, Does.Contain("{ title }"));
            Assert.That(query.Variables, Does.Contain("\"size\":3"));
            Assert.That((List<string>)query.Result!, Is.EqualTo(new[] { "Dune", "Dune Messiah" }));
        });
    }

    /// <summary>A constant at the call is written into the document, as it would be in the method.</summary>
    [Test]
    public void A_constant_at_the_call_is_written_in()
    {
        var query = ByAuthor("Herbert")
            .Ending("Where(b => b.InPrint).Take(10).ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.Contain("inPrint: { eq: true }"));
            Assert.That(query.Document, Does.Contain("take: 10"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Herbert"}"""));
        });
    }

    /// <summary>A member read through a local is one value, named after its path.</summary>
    [Test]
    public void A_member_of_a_local_is_read_through_it()
    {
        var search = new BookSearchFixture { Pages = 300 };

        var query = ByAuthor("Herbert")
            .Local(search)
            .Ending("Where(b => b.Pages >= search.Pages).FirstOrDefaultAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Does.Contain("pages: { gte: $searchPages }"));
            Assert.That(query.Variables, Does.Contain("\"searchPages\":300"));
        });
    }

    /// <summary>A value read inside a nested lambda at the call is captured by the operator's lambda, and read through it.</summary>
    [Test]
    public void A_local_inside_a_nested_lambda_is_read()
    {
        string critic = "Le Guin";

        var query = ByAuthor("Herbert")
            .Local(critic)
            .Ending("Where(b => b.Reviews.Any(r => r.Reviewer == critic)).ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Document, Does.Contain("reviews: { some: { reviewer: { eq: $critic } } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Herbert","critic":"Le Guin"}"""));
        });
    }

    /// <summary>A local named like something the replacement declares is a variable of another name.</summary>
    [Test]
    public void A_local_named_like_a_generated_one_is_numbered()
    {
        string body = "Dune";

        var query = ByAuthor("Herbert")
            .Local(body)
            .Ending("Where(b => b.Title != body).ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.Contain("title: { neq: $body2 }"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Herbert","body2":"Dune"}"""));
        });
    }

    /// <summary>Each call compiles to its own query, and calls without operators are untouched.</summary>
    [Test]
    public void The_document_is_printed_for_the_call()
    {
        decimal budget = 20m;

        var query = ByAuthor("Herbert")
            .Local(budget)
            .Ending("Where(b => b.Price <= budget).ToGraphQLQuery()");

        Assert.That(query.Printed, Is.EqualTo(
            "query($author: String, $budget: Decimal) { books(where: { author: { name: { eq: $author } }, "
            + "price: { lte: $budget } }) { " + Fields + " } }"));
    }

    /// <summary>A value the expression tree cannot be read back for is refused at the call.</summary>
    [Test]
    public void A_computed_value_at_the_call_is_refused()
    {
        string title = "dune";

        var query = ByAuthor("Herbert")
            .Local(title)
            .Ending("Where(b => b.Title == title.ToUpperInvariant()).ToArrayAsync(default)");

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Does.Contain("FGQL015"));
            Assert.That(query.Declined, Does.Contain("where it is called"));
        });
    }

    /// <summary>A projection at the call runs where the rows are, which cannot see the caller's locals.</summary>
    [Test]
    public void A_projection_reading_a_local_is_refused()
    {
        string prefix = "> ";

        var query = ByAuthor("Herbert")
            .Local(prefix)
            .Ending("Select(b => prefix + b.Title).ToArrayAsync(default)");

        Assert.That(query.Diagnostics, Does.Contain("FGQL015"));
    }

    /// <summary>The operators at the call with nothing to run them is still reported.</summary>
    [Test]
    public void Operators_without_a_terminal_are_reported()
    {
        var query = ByAuthor("Herbert")
            .Ending("Where(b => b.InPrint).ToArray()");

        Assert.That(query.Diagnostics, Does.Contain("FGQL018"));
    }
}

/// <summary>A caller's own object, whose member a call-site lambda reads.</summary>
public sealed class BookSearchFixture
{
    public int Pages { get; set; }
}
