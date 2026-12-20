using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Browsing the catalogue: ordering, and the two ways a server pages.
/// </summary>
/// <remarks>
/// An ordering binds nothing — which fields and which directions are both written in the chain —
/// so it is part of the request's constant. A page size is a variable only when the caller hands
/// it over. Which paging the field uses decides where the rows arrive, and the reader is written
/// for that one shape.
/// </remarks>
[TestFixture]
public class BrowsingTests
{
    private const string PageInfo = "pageInfo { startCursor endCursor hasNextPage hasPreviousPage }";

    /// <summary>An author's shelf, newest first: an ordering is written out whole.</summary>
    [Test]
    public void A_shelf_ordered_by_author_then_newest()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .OrderBy(b => b.Author.Name)
            .ThenByDescending(b => b.Published)
            .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($order: [BookSortInput!]) { books(order: $order) { title author { name } price } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"order":[{"author":{"name":"ASC"}},{"published":"DESC"}]}"""));
        });
    }

    /// <summary>
    /// Page three of a listing, by offset: the page and its size are the caller's, and the rows
    /// arrive inside the connection's <c>items</c>.
    /// </summary>
    [Test]
    public void A_numbered_page_of_the_catalogue()
    {
        int skip = 40;
        int size = 20;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Offset)
                .OrderBy(b => b.Title)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price))
                .Skip(skip)
                .Take(size))
            .Variable(skip)
            .Variable(size)
            .Replies("""{"data":{"books":{"items":[{"title":"Emma","author":{"name":"Jane Austen"},"price":7.5}]}}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($order: [BookSortInput!], $size: Int, $skip: Int) "
                + "{ books(order: $order, take: $size, skip: $skip) { items { title author { name } price } } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"order":[{"title":"ASC"}],"size":20,"skip":40}"""));
            Assert.That(query.Result, Is.EqualTo(new[] { new BookCard("Emma", "Jane Austen", 7.5m) }));
        });
    }

    /// <summary>
    /// Infinite scroll, by cursor: the first page has no cursor, and the page carries where the
    /// next one starts.
    /// </summary>
    [Test]
    public void The_first_page_of_an_endless_list()
    {
        string? after = null;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Cursor)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price))
                .Take(2))
            .EndCursor(after)
            .ToPage()
            .Replies("""
                {"data":{"books":{"nodes":[
                    {"title":"Dune","author":{"name":"Frank Herbert"},"price":9.99},
                    {"title":"Emma","author":{"name":"Jane Austen"},"price":7.5}],
                  "pageInfo":{"startCursor":"a","endCursor":"b","hasNextPage":true,"hasPreviousPage":false}}}}
                """);

        var page = (GraphQLPage<BookCard>)query.Result!;

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($after: String) { books(first: 2, after: $after) { nodes { title author { name } price } " + PageInfo + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"after":null}"""));
            Assert.That(page.Items.Select(b => b.Title), Is.EqualTo(new[] { "Dune", "Emma" }));
            Assert.That(page.EndCursor, Is.EqualTo("b"));
            Assert.That(page.HasNextPage, Is.True);
        });
    }

    /// <summary>The next page continues after the cursor the last one ended at.</summary>
    [Test]
    public void The_next_page_continues_from_a_cursor()
    {
        string? after = "b";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Cursor)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price))
                .Take(2))
            .EndCursor(after)
            .ToPage();

        Assert.That(query.Variables, Is.EqualTo("""{"after":"b"}"""));
    }

    /// <summary>
    /// Scrolling both ways from one method: whichever cursor arrives decides the direction, and
    /// the size goes to <c>first</c> or <c>last</c> to match.
    /// </summary>
    [TestCase("b", null, """{"first":10,"last":null,"after":"b","before":null}""", TestName = "Scrolling forward")]
    [TestCase(null, "a", """{"first":null,"last":10,"after":null,"before":"a"}""", TestName = "Scrolling back")]
    public void Scrolling_in_either_direction(string? after, string? before, string variables)
    {
        int size = 10;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Cursor)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price))
                .Take(size))
            .Variable(size)
            .EndCursor(after)
            .StartCursor(before)
            .ToPage();

        Assert.That(query.Variables, Is.EqualTo(variables));
    }

    /// <summary>Skipping has no meaning under cursor paging, and the compiler says so.</summary>
    [Test]
    public void An_offset_into_a_cursor_list_is_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Cursor).Skip(20)),
            says: "Skip is not available under cursor paging");
}
