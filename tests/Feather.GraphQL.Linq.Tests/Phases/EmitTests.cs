using Feather.GraphQL.Linq.Compiler.Emission;
using Feather.GraphQL.Linq.Compiler.Tree;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Phases;

/// <summary>
/// The third pass, from a tree written by hand: no C#, no compiler — a tree and a terminal in, a
/// request out.
/// </summary>
/// <remarks>
/// That this is possible at all is the point of the tree. Every case here builds the query the way
/// the second pass would have, and asserts what the planner makes of it under one terminal.
/// </remarks>
[TestFixture]
public class EmitTests
{
    private static QueryTree Books(
        FilterAnd? filter = null,
        Page? page = null,
        Paging paging = Paging.None,
        EquatableArray<OrderKey> order = default)
        => new(
            "books",
            "Book",
            "global::Book",
            new QueryOptions(paging, null, null, InlineFilter: true, new ArgumentNames()),
            filter,
            order,
            page ?? new Page(null, null, null, null),
            new Rows("title price", null, null, null, "global::Book", null, null, null, null),
            "title");

    private static FilterAnd Where(params FilterNode[] terms) => new(EquatableArray.From(terms));

    private static EquatableArray<string> Path(params string[] steps) => EquatableArray.From(steps);

    [Test]
    public void A_constant_is_written_into_the_document_and_a_parameter_is_a_variable()
    {
        var tree = Books(Where(
            new FilterCompare(Path("genre"), "eq", new Constant("\"sf\"", "\"sf\"")),
            new FilterCompare(Path("author", "name"), "eq", new Parameter("author", "string", "String"))));

        var variant = QueryPlanner.Plan(tree, ResultKind.Sequence);

        Assert.That(variant.Document, Is.EqualTo(
            "query($author: String) { books(where: { genre: { eq: \"sf\" }, author: { name: { eq: $author } } }) { title price } }"));
    }

    [Test]
    public void A_parameter_compared_twice_is_one_variable()
    {
        var tree = Books(Where(
            new FilterCompare(Path("title"), "eq", new Parameter("term", "string", "String")),
            new FilterCompare(Path("author", "name"), "eq", new Parameter("term", "string", "String"))));

        var variant = QueryPlanner.Plan(tree, ResultKind.Sequence);

        Assert.Multiple(() =>
        {
            Assert.That(variant.Document, Is.EqualTo(
                "query($term: String) { books(where: { title: { eq: $term }, author: { name: { eq: $term } } }) { title price } }"));
            Assert.That(variant.Payload.Select(part => part.Name), Is.EqualTo(new[] { "term" }));
        });
    }

    [Test]
    public void A_name_two_variables_want_is_numbered_from_the_second()
    {
        var tree = Books(
            Where(new FilterCompare(Path("title"), "eq", new Parameter("order", "string", "String"))),
            order: EquatableArray.From([new OrderKey(Path("title"), false)]));

        Assert.That(QueryPlanner.Plan(tree, ResultKind.Sequence).Document, Is.EqualTo(
            "query($order: String, $order2: [BookSortInput!]) { books(where: { title: { eq: $order } }, order: $order2) { title price } }"));
    }

    [Test]
    public void A_verbatim_parameter_loses_its_at_sign()
    {
        var tree = Books(Where(new FilterCompare(Path("title"), "eq", new Parameter("@class", "string", "String"))));

        Assert.That(QueryPlanner.Plan(tree, ResultKind.Sequence).Document, Does.StartWith("query($class: String)"));
    }

    [Test]
    public void First_asks_for_a_page_of_one()
        => Assert.That(QueryPlanner.Plan(Books(), ResultKind.First).Document,
            Is.EqualTo("query { books(take: 1) { title price } }"));

    [Test]
    public void Any_asks_for_the_cheapest_field()
        => Assert.That(QueryPlanner.Plan(Books(), ResultKind.Any).Document,
            Is.EqualTo("query { books(take: 1) { title } }"));

    [Test]
    public void A_count_asks_the_connection_and_selects_no_rows()
        => Assert.That(QueryPlanner.Plan(Books(paging: Paging.Offset), ResultKind.Count).Document,
            Is.EqualTo("query { books { totalCount } }"));

    [Test]
    public void An_ordering_is_one_constant_variable()
    {
        var variant = QueryPlanner.Plan(
            Books(order: EquatableArray.From([new OrderKey(Path("author", "name"), false), new OrderKey(Path("published"), true)])),
            ResultKind.Sequence);

        Assert.Multiple(() =>
        {
            Assert.That(variant.Document, Is.EqualTo("query($order: [BookSortInput!]) { books(order: $order) { title price } }"));
            Assert.That(variant.Payload.Single().Steps.Single().Json,
                Is.EqualTo("""[{"author":{"name":"ASC"}},{"published":"DESC"}]"""));
        });
    }

    /// <summary>
    /// <c>Take(n)</c> and then <c>FirstAsync()</c> ask for a page twice, and the planner declines
    /// rather than pick one. This was missed before the passes were separated, and sent
    /// <c>take: n</c> as though the terminal had asked for nothing.
    /// </summary>
    [Test]
    public void A_take_and_a_result_operator_both_asking_for_a_page_is_declined()
    {
        var variant = QueryPlanner.Plan(Books(page: new Page(new Constant("5", "5", 5), null, null, null)), ResultKind.First);

        Assert.That(variant.Declined?.Reason, Is.EqualTo("a Take in the chain and a First terminal both ask for a page"));
    }

    [Test]
    public void A_page_needs_cursor_paging()
        => Assert.That(QueryPlanner.Plan(Books(), ResultKind.Page).Declined?.Reason,
            Does.Contain("ToPageAsync reads a cursor page"));

    /// <summary>The same regression, end to end: the compiler refuses the chain where the terminal is.</summary>
    [Test]
    public void A_take_before_first_is_refused_where_first_is_applied()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Take(5)).First();

        Assert.Multiple(() =>
        {
            Assert.That(query.IsCompiled, Is.False);
            Assert.That(query.Diagnostics, Is.EqualTo(new[] { "FGQL015" }));
            Assert.That(query.Declined, Does.Contain("with FirstAsync, a Take in the chain and a First terminal both ask for a page"));
        });
    }
}
