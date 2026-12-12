using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Compiler.Tests.Scenarios;

/// <summary>
/// Shaping what comes back: the projection decides the selection set, and then runs over the rows.
/// </summary>
/// <remarks>
/// Only what a projection reads is asked for. The rows are read as the book's own fields, and the
/// projection — the caller's lambda, copied as written — turns them into the caller's type, so a
/// rename, a nested path and a computed value all mean what they meant in the chain.
/// </remarks>
[TestFixture]
public class ShapingTests
{
    /// <summary>A listing card: three fields, one of them through the author.</summary>
    [Test]
    public void A_listing_card_asks_for_only_what_it_shows()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .Replies("""{"data":{"books":[{"title":"Dune","author":{"name":"Frank Herbert"},"price":9.99}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { books { title author { name } price } }"));
            Assert.That(query.Result, Is.EqualTo(new[] { new BookCard("Dune", "Frank Herbert", 9.99m) }));
        });
    }

    /// <summary>A review summary reaches into a list of objects, and keeps only what it reads there.</summary>
    [Test]
    public void A_summary_reaches_into_the_reviews()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Select(b => new BookRatings { Title = b.Title, Ratings = b.Reviews.Select(r => r.Rating).ToArray() }))
            .Replies("""{"data":{"books":[{"title":"Dune","reviews":[{"rating":5},{"rating":4}]}]}}""");

        var books = (BookRatings[])query.Result!;

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { books { title reviews { rating } } }"));
            Assert.That(books.Single().Ratings, Is.EqualTo(new[] { 5, 4 }));
        });
    }

    /// <summary>A computed value is the caller's code, run over the rows; it asks only for what it reads.</summary>
    [Test]
    public void A_computed_label_runs_where_the_rows_arrive()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Select(b => b.Title + " (" + b.Pages + " pages)"))
            .Replies("""{"data":{"books":[{"title":"Dune","pages":688}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { books { title pages } }"));
            Assert.That(query.Result, Is.EqualTo(new[] { "Dune (688 pages)" }));
        });
    }

    /// <summary>
    /// Grouping is something to do to rows, not something to ask a server for, so it is refused in
    /// the chain and named.
    /// </summary>
    [Test]
    public void Grouping_in_the_chain_is_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Book>("books").GroupBy(b => b.Genre)),
            says: "'GroupBy' is not one of the operators a query can be compiled from");
}
