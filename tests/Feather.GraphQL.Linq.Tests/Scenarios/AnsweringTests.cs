using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// The questions a page asks of the catalogue: one book, whether there are any, how many.
/// </summary>
/// <remarks>
/// One query method can be asked each of these by the terminal its caller applies, and each asks
/// the server for only what it needs: a lookup is a page of two — enough to prove there was not a
/// second — and a count asks the connection and selects no rows at all.
/// </remarks>
[TestFixture]
public class AnsweringTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";

    /// <summary>A product page looks a book up by its ISBN.</summary>
    [Test]
    public void Looking_up_one_book()
    {
        string isbn = "978-0441013593";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Isbn == isbn))
            .Variable(isbn)
            .SingleOrDefault()
            .Replies("""{"data":{"books":[{"isbn":"978-0441013593","title":"Dune","price":9.99,"pages":688,"inPrint":true,"published":"1965-08-01T00:00:00","genre":"sf","tags":[]}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($isbn: String) { books(where: { isbn: { eq: $isbn } }, take: 2) { " + Fields + " } }"));
            Assert.That(((Book)query.Result!).Title, Is.EqualTo("Dune"));
        });
    }

    /// <summary>An ISBN nobody stocks is no book, not an error.</summary>
    [Test]
    public void Looking_up_a_book_that_is_not_there()
    {
        string isbn = "000";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Isbn == isbn))
            .Variable(isbn)
            .SingleOrDefault()
            .Replies("""{"data":{"books":[]}}""");

        Assert.That(query.Result, Is.Null);
    }

    /// <summary>The newest book by an author: an ordering and a page of one.</summary>
    [Test]
    public void The_newest_book_by_an_author()
    {
        string author = "Ursula K. Le Guin";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Author.Name == author)
                .OrderByDescending(b => b.Published)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .Variable(author)
            .First()
            .Replies("""{"data":{"books":[{"title":"Lavinia","author":{"name":"Ursula K. Le Guin"},"price":12}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($author: String, $order: [BookSortInput!]) "
                + "{ books(where: { author: { name: { eq: $author } } }, order: $order, take: 1) { title author { name } price } }"));
            Assert.That(query.Result, Is.EqualTo(new BookCard("Lavinia", "Ursula K. Le Guin", 12m)));
        });
    }

    /// <summary>First over nothing fails the way LINQ says it does.</summary>
    [Test]
    public void The_first_of_nothing_fails()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Genre == "none"))
            .First()
            .Replies("""{"data":{"books":[]}}""");

        Assert.That(query.Failure, Is.InstanceOf<InvalidOperationException>()
            .With.Message.EqualTo("The query returned no elements."));
    }

    /// <summary>Whether to show a "pre-order" badge: are any of this title not yet in print?</summary>
    [Test]
    public void Whether_any_book_matches()
    {
        string title = "Dune";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Title == title && !b.InPrint))
            .Variable(title)
            .Any()
            .Replies("""{"data":{"books":[{"isbn":"1","title":"Dune","price":1,"pages":1,"inPrint":false,"published":"2000-01-01T00:00:00","genre":"sf","tags":[]}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Does.Contain("take: 1"));
            Assert.That(query.Result, Is.True);
        });
    }

    /// <summary>A results header: how many books match, without fetching any of them.</summary>
    [Test]
    public void Counting_the_matches()
    {
        string genre = "sf";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Offset)
                .Where(b => b.Genre == genre))
            .Variable(genre)
            .Count()
            .Replies("""{"data":{"books":{"totalCount":42}}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($genre: String) { books(where: { genre: { eq: $genre } }) { totalCount } }"));
            Assert.That(query.Result, Is.EqualTo(42));
        });
    }

    /// <summary>
    /// A count needs a connection to ask. Over a plain list there is nothing to count but rows,
    /// and the compiler says so where the count is asked for.
    /// </summary>
    [Test]
    public void Counting_a_field_that_does_not_page_is_refused()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Genre == "sf")).Count();

        Assert.Multiple(() =>
        {
            Assert.That(query.IsCompiled, Is.False);
            Assert.That(query.Diagnostics, Is.EqualTo(new[] { "FGQL015" }));
            Assert.That(query.Declined, Does.Contain("with CountAsync"));
        });
    }
}
