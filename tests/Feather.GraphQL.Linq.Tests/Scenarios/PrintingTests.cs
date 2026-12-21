using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Printing a query rather than sending it: <c>ToGraphQLQuery</c> ends a chain with the document
/// the compiler printed.
/// </summary>
/// <remarks>
/// The terminal is replaced by a constant, so these cases assert both that the string is the one
/// a sending terminal would post and that nothing reached the acceptor on the way.
/// </remarks>
[TestFixture]
public class PrintingTests
{
    /// <summary>The document is the one <c>ToArrayAsync</c> sends, byte for byte.</summary>
    [Test]
    public void The_document_is_the_one_the_sequence_sends()
    {
        var printed = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Genre == "poetry")
                .OrderBy(b => b.Title)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .ToGraphQLQuery();

        var sent = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Genre == "poetry")
                .OrderBy(b => b.Title)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .Replies("""{"data":{"books":[]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(printed.Printed, Is.EqualTo(sent.Document));
            Assert.That(printed.Printed, Is.EqualTo(
                "query($order: [BookSortInput!]) { books(where: { genre: { eq: \"poetry\" } }, order: $order) "
                + "{ title author { name } price } }"));
            Assert.That(printed.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A value the method is handed stays a variable: the document declares it, and its value is
    /// the caller's to send alongside.
    /// </summary>
    [Test]
    public void A_parameter_stays_a_variable()
    {
        string title = "Emma";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Title == title))
            .Variable(title)
            .ToGraphQLQuery();

        Assert.That(query.Printed, Does.StartWith("query($title: String) { books(where: { title: { eq: $title } })"));
    }

    /// <summary>
    /// Nothing is sent, so a type with no acceptor can print its queries — and gets no method to
    /// send them through.
    /// </summary>
    [Test]
    public void Printing_needs_no_acceptor()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .WithoutAcceptor()
            .ToGraphQLQuery();

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.Empty);
            Assert.That(query.Sender, Is.Null);
            Assert.That(query.Printed, Is.EqualTo("query { books { title author { name } price } }"));
        });
    }

    /// <summary>Sending still needs one, and says so at the method.</summary>
    [Test]
    public void Sending_without_an_acceptor_is_still_FGQL020()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price)))
            .WithoutAcceptor();

        Assert.Multiple(() =>
        {
            Assert.That(query.Diagnostics, Is.EqualTo(new[] { "FGQL020" }));
            Assert.That(query.IsCompiled, Is.False);
        });
    }

    /// <summary>An operator a query is not compiled from, between the call and the terminal, is FGQL018 here too.</summary>
    [Test]
    public void An_operator_after_the_call_is_FGQL018()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books"))
            .Ending("Distinct().ToGraphQLQuery()");

        Assert.That(query.Diagnostics, Does.Contain("FGQL018"));
    }

    /// <summary>Paging at the call is part of the call's own document.</summary>
    [Test]
    public void Paging_at_the_call_is_printed()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books"))
            .Ending("Skip(1).ToGraphQLQuery()");

        Assert.That(query.Printed, Does.Contain("skip: 1"));
    }
}
