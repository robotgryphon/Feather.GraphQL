using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Analyzers.Tests;

/// <summary>
/// The documents and variables compiled chains send, written with <see cref="CompiledQuery"/>.
/// </summary>
/// <remarks>
/// <para>
/// What is asserted here is what went to the acceptor — the document and the variables read back
/// out of the body the generated code wrote — rather than the code that wrote it. Two requests
/// that say the same thing to a server are the same request, however differently they were built.
/// </para>
/// <para>
/// The rule most of these cases turn on: a value known where the chain is written goes into the
/// document, and a value the caller hands the method is a variable. Which operator asked for it
/// does not matter; where it comes from does.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledDocumentTests
{
    private const string PageInfo = "pageInfo { startCursor endCursor hasNextPage hasPreviousPage }";

    /// <summary>A member of the method's type, which a chain names by its bare name.</summary>
    private const int PageSize = 25;

    /// <summary>
    /// A chain whose values are its method's parameters is compiled.
    /// </summary>
    /// <remarks>
    /// The value arrives as an argument, so the body is written from it directly — no tree,
    /// nothing read back out of one, and no payload type between the two. Everything around the
    /// value was printed by the compiler.
    /// </remarks>
    [Test]
    public void A_chain_bound_to_the_methods_parameters_is_compiled()
    {
        string name = "Canada";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => c.Name == name))
            .Variable(name);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: String) { countries(where: { name: { eq: $v0 } }) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"Canada"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A chain that binds nothing is a body with nothing to write into it.</summary>
    /// <remarks>
    /// No variables member, and so nothing at all left to do at run time: the whole body is one
    /// constant the compiler already wrote.
    /// </remarks>
    [Test]
    public void A_chain_that_binds_nothing_posts_the_shared_empty_payload()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries"));

        Assert.Multiple(() =>
        {
            Assert.That(query.Body, Is.EqualTo("""{"query":"query { countries { name code } }"}"""));
            Assert.That(query.Variables, Is.Null);
        });
    }

    /// <summary>
    /// A result operator asks the server for a page and reduces what comes back.
    /// </summary>
    /// <remarks>
    /// The page size is the compiler's own decision — First means one — so it goes into the
    /// document as the number it is, and binds nothing. The filter's value is still a variable,
    /// which is the difference the whole rule turns on: that one is the caller's.
    /// </remarks>
    [Test]
    public void A_result_operator_asks_for_its_page_and_reduces_to_it()
    {
        string name = "Canada";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => c.Name == name))
            .Variable(name)
            .First()
            .Replies("""{"data":{"countries":[]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String) { countries(where: { name: { eq: $v0 } }, take: 1) { name code } }"));

            // One variable, the filter's, and no second one carrying a 1 the document already says.
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"Canada"}"""));
            Assert.That(query.Failure?.Message, Is.EqualTo("The query returned no elements."));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    [Test]
    public void The_reply_is_read_into_the_queried_type()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries"))
            .Replies("""{"data":{"countries":[{"name":"Canada","code":"CA"}]}}""");

        Assert.That(((Country[])query.Result!).Select(c => c.Code), Is.EqualTo(new[] { "CA" }));
    }

    /// <summary>
    /// An ordering binds no value at all, so the whole sort argument is written out.
    /// </summary>
    /// <remarks>
    /// Which member and which direction are both in the syntax — unlike a filter, there is
    /// nothing left for the caller to supply, and the payload has no holes.
    /// </remarks>
    [Test]
    public void An_ordering_is_written_out_whole()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").OrderByDescending(c => c.Name));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: [CountrySortInput!]) { countries(order: $v0) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":[{"name":"DESC"}]}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- where a page size comes from -------------------------------------------------------

    /// <summary>A page size is a value like any other, and a parameter is where one can come from.</summary>
    [Test]
    public void A_page_is_bound_from_a_parameter()
    {
        int size = 10;

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Take(size))
            .Variable(size);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: Int) { countries(take: $v0) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":10}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A page the chain asked for with a number is written out too.
    /// </summary>
    /// <remarks>
    /// The rule is about where the number comes from, not which operator asked: a literal and a
    /// <c>const</c> are both known where the chain is written, and only a value handed to the
    /// method is not. A chain binding nothing else then posts the constant body, since there is
    /// no longer anything to write into it at run time.
    /// </remarks>
    [Test]
    public void A_page_written_as_a_number_is_written_into_the_document()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Skip(5).Take(10));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries(take: 10, skip: 5) { name code } }"));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A <c>const</c> is as known as a literal, and read through its name.</summary>
    [Test]
    public void A_page_from_a_const_is_written_into_the_document()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Take(PageSize))
            .Declare("private const int PageSize = 25;");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries(take: 25) { name code } }"));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A page the method was handed is the one case only a variable can carry.
    /// </summary>
    /// <remarks>
    /// The mirror of the cases above, and the reason the rule is about the value rather than the
    /// operator: the same <c>Take</c> binds a variable here and writes a number there.
    /// </remarks>
    [Test]
    public void A_page_from_a_parameter_stays_a_variable()
    {
        int size = 10;
        int from = 20;

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Skip(from).Take(size))
            .Variable(size)
            .Variable(from);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: Int, $v1: Int) { countries(take: $v0, skip: $v1) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":10,"v1":20}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A cursor-paged terminal names the connection's own argument, with the same number in it.
    /// </summary>
    /// <remarks>
    /// Which argument a page goes into is the paging kind's to decide — <c>first</c> here, where
    /// an unpaged field takes <c>take</c> — and the number in it is the compiler's either way.
    /// </remarks>
    [Test]
    public void A_cursor_paged_terminal_writes_its_page_into_first()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor))
            .FirstOrDefault();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries(first: 1) { nodes { name code } } }"));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A last page is the one nothing but a terminal can ask for, so it is never a variable.
    /// </summary>
    /// <remarks>
    /// There is no operator that hands <c>last</c> a size — <c>Last()</c> means one and nothing
    /// else does — which is why the document carries the number and no binding exists for it.
    /// </remarks>
    [Test]
    public void A_last_page_is_always_written_into_the_document()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor))
            .LastOrDefault();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries(last: 1) { nodes { name code } } }"));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- where the filter goes ----------------------------------------------------------------

    /// <summary>
    /// A value from outside the method's parameters is not knowable where the call is, which is
    /// the boundary the attribute exists to draw.
    /// </summary>
    [Test]
    public void A_value_the_method_does_not_take_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => c.Name == _name))
                .Declare("private static string _name = \"x\";"),
            says: "its predicate is outside the shape the compiler prints");

    private static readonly string _name = "x";

    /// <summary>
    /// A nested path is written out as the objects it nests through.
    /// </summary>
    /// <remarks>
    /// The point of writing the filter into the document rather than passing it whole: a server
    /// handed <c>where: $v0</c> sees an input object it knows nothing about until it coerces the
    /// variable, and a cost or complexity analyser that runs before that has to assume the worst
    /// of it. Written out, the predicate is in the document where such a rule can read it.
    /// </remarks>
    [Test]
    public void A_nested_filter_path_is_written_into_the_document()
    {
        string code = "EU";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => c.Continent.Code == code))
            .Variable(code);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String) "
                + "{ countries(where: { continent: { code: { eq: $v0 } } }) { name code } }"));

            // Nothing is left around the value: the shape that used to be the variable's is in
            // the document, so what the body writes is the value and nothing else.
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"EU"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>Each comparison gets a variable, named and typed for the value it carries.</summary>
    [Test]
    public void Every_comparison_declares_a_variable_of_its_own()
    {
        string name = "Canada";
        string code = "CA";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => c.Name == name && c.Code == code))
            .Variable(name)
            .Variable(code);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String, $v1: String) "
                + "{ countries(where: { name: { eq: $v0 }, code: { eq: $v1 } }) { name code } }"));

            // Declared in the order the predicate names them, which is the order they are written.
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"Canada","v1":"CA"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// "Has every one of these" has no operator of its own, so it becomes one <c>some</c> per value
    /// under <c>and</c> — a list whose length is the caller's, carried by one variable.
    /// </summary>
    [Test]
    public void A_superset_of_values_is_an_and_of_some_comparisons()
    {
        string[] tags = ["a", "b"];

        var query = new CompiledQuery(GraphQLQueryable.For<Article>("articles").Where(a => a.Tags.IsSupersetOf(tags)))
            .Variable(tags);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: [ArticleFilterInput!]) { articles(where: { and: $v0 }) { title tags } }"));

            // Each value is wrapped in the filter printed at build time; only the value is late.
            Assert.That(query.Variables, Is.EqualTo(
                """{"v0":[{"tags":{"some":{"eq":"a"}}},{"tags":{"some":{"eq":"b"}}}]}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A superset sits beside ordinary comparisons, and the numbering stays in source order.</summary>
    [Test]
    public void A_superset_combines_with_comparisons()
    {
        string title = "News";
        string[] tags = ["a"];

        var query = new CompiledQuery(GraphQLQueryable.For<Article>("articles")
                .Where(a => a.Title == title && a.Tags.IsSupersetOf(tags)))
            .Variable(title)
            .Variable(tags);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String, $v1: [ArticleFilterInput!]) "
                + "{ articles(where: { title: { eq: $v0 }, and: $v1 }) { title tags } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"News","v1":[{"tags":{"some":{"eq":"a"}}}]}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>The same predicate under a count, which asks the connection for its total.</summary>
    [Test]
    public void A_superset_filters_a_count()
    {
        string[] tags = ["a"];

        var query = new CompiledQuery(GraphQLQueryable.For<Article>("articles", o => o.Paging = PagingKind.Offset)
                .Where(a => a.Tags.IsSupersetOf(tags)))
            .Variable(tags)
            .Count();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: [ArticleFilterInput!]) { articles(where: { and: $v0 }) { totalCount } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>With the opt-out, the list is written inside the one filter variable.</summary>
    [Test]
    public void A_superset_under_the_opt_out_writes_the_list_into_the_filter()
    {
        string[] tags = ["a", "b"];

        var query = new CompiledQuery(GraphQLQueryable.For<Article>("articles", o => o.InlineFilter = false)
                .Where(a => a.Tags.IsSupersetOf(tags)))
            .Variable(tags);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document,
                Is.EqualTo("query($v0: ArticleFilterInput) { articles(where: $v0) { title tags } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"v0":{"and":[{"tags":{"some":{"eq":"a"}}},{"tags":{"some":{"eq":"b"}}}]}}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// Two supersets would both be the filter's <c>and</c>, and merging them is the merge this
    /// compiler does not reproduce — so the pair is declined rather than half-written.
    /// </summary>
    [Test]
    public void Two_supersets_are_declined()
    {
        string[] some = ["a"];
        string[] more = ["b"];

        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Article>("articles")
                    .Where(a => a.Tags.IsSupersetOf(some) && a.Tags.IsSupersetOf(more)))
                .Variable(some)
                .Variable(more));
    }

    /// <summary>A superset of values of another type than the set holds is not one the dialect can say.</summary>
    [Test]
    public void A_superset_of_another_element_type_is_declined()
    {
        int[] tags = [1];

        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Article>("articles")
                    .Where(a => System.Linq.Enumerable.Count(a.Tags) > 0 && a.Tags.IsSupersetOf(tags.Select(t => t.ToString()))))
                .Variable(tags));
    }

    /// <summary><c>values.Contains(e.Field)</c> is the dialect's <c>in</c>, with the values as a list variable.</summary>
    [Test]
    public void Contains_over_values_is_an_in_comparison()
    {
        string[] names = ["Canada", "Chile"];
        string code = "CA";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Where(c => names.Contains(c.Name) && c.Code == code))
            .Variable(names)
            .Variable(code);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: [String], $v1: String) { countries(where: { name: { in: $v0 }, code: { eq: $v1 } }) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":["Canada","Chile"],"v1":"CA"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>The instance spelling, on a list, means the same.</summary>
    [Test]
    public void Contains_on_a_list_is_an_in_comparison()
    {
        List<string> names = ["Canada"];

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries").Where(c => names.Contains(c.Name)))
            .Variable(names);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: [String]) { countries(where: { name: { in: $v0 } }) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":["Canada"]}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>Under the opt-out the list is written inside the filter variable.</summary>
    [Test]
    public void Contains_under_the_opt_out_writes_the_list_into_the_filter()
    {
        string[] names = ["Canada"];

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.InlineFilter = false)
                .Where(c => names.Contains(c.Name)))
            .Variable(names);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: CountryFilterInput) { countries(where: $v0) { name code } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":{"name":{"in":["Canada"]}}}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// The opt-out puts the whole filter back in one variable of the filter input type.
    /// </summary>
    /// <remarks>
    /// It exists because writing a variable into the document means declaring its type, and what
    /// the schema calls a comparison's value is inferred rather than known. A schema that types
    /// the field some other way — <c>ID</c> against a <c>string</c> here — rejects the query, and
    /// the form below never has to name a scalar at all.
    /// </remarks>
    [Test]
    public void The_opt_out_passes_the_whole_filter_as_one_variable()
    {
        string name = "Canada";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.InlineFilter = false)
                .Where(c => c.Name == name))
            .Variable(name);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document,
                Is.EqualTo("query($v0: CountryFilterInput) { countries(where: $v0) { name code } }"));

            // And the shape comes back with it, since the document no longer carries it.
            Assert.That(query.Variables, Is.EqualTo("""{"v0":{"name":{"eq":"Canada"}}}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A value whose schema name is not certain keeps the whole filter in one variable.
    /// </summary>
    /// <remarks>
    /// Not an error and not a decline: the query still compiles and still sends the same filter.
    /// <c>char</c> stands in for the whole class of types the schema might call any of several
    /// things, which <see cref="GraphQLTypeFacts.ScalarName"/> answers null for rather than guess.
    /// </remarks>
    [Test]
    public void A_value_with_no_certain_schema_name_keeps_the_whole_filter_in_one_variable()
    {
        char initial = 'C';

        // Naming the filter input is an operator that refuses to run outside a compiled call.
        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Country>("countries")
                .Where("where", (InitialFilter f) => f.Initial == initial)
                .Select(c => new Country { Name = c.Name, Code = c.Code }))
            .Variable(initial);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document,
                Is.EqualTo("query($v0: CountryFilterInput) { countries(where: $v0) { name code } }"));

            // How the value itself is spelled is the same open question the scalar name is, so
            // only where it went is pinned.
            Assert.That(query.Variables, Does.StartWith("""{"v0":{"initial":{"eq":"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- cursors and pages --------------------------------------------------------------------

    /// <summary>A Skip under cursor paging is declined with the reason, not a generic refusal.</summary>
    [Test]
    public void A_skip_under_cursor_paging_says_why_it_is_declined()
    {
        int skip = 5;

        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor)
                    .Skip(skip)
                    .Take(10))
                .Variable(skip),
            says: "Skip is not available under cursor paging");
    }

    /// <summary>A page reads the rows and the connection's pageInfo in one reply.</summary>
    [Test]
    public void A_page_asks_for_its_page_info()
    {
        string? after = "abc";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor).Take(25))
            .EndCursor(after)
            .ToPage();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String) { countries(first: 25, after: $v0) { nodes { name code } " + PageInfo + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"abc"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// With both cursors the direction is the caller's, so the size is sent as first or as last
    /// depending on which cursor arrived.
    /// </summary>
    [Test]
    public void Both_cursors_choose_the_direction_when_called()
    {
        string name = "Canada";
        int size = 10;
        string? after = null;
        string? before = "xyz";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor)
                .Where(c => c.Name == name)
                .Take(size))
            .Variable(name)
            .Variable(size)
            .EndCursor(after)
            .StartCursor(before)
            .ToPage();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String, $v1: Int, $v2: Int, $v3: String, $v4: String) "
                + "{ countries(where: { name: { eq: $v0 } }, first: $v1, last: $v2, after: $v3, before: $v4) "
                + "{ nodes { name code } " + PageInfo + " } }"));

            // A start cursor arrived, so the size went out as last and first went out empty.
            Assert.That(query.Variables, Is.EqualTo("""{"v0":"Canada","v1":null,"v2":10,"v3":null,"v4":"xyz"}"""));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>Paging back on its own counts back from the cursor.</summary>
    [Test]
    public void A_start_cursor_alone_pages_backward()
    {
        string? before = "xyz";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor).Take(10))
            .StartCursor(before)
            .ToPage();

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($v0: String) { countries(last: 10, before: $v0) { nodes { name code } " + PageInfo + " } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A cursor works with a plain sequence terminal too, for a caller with no use for pageInfo.</summary>
    [Test]
    public void A_cursor_pages_a_plain_sequence()
    {
        string? after = "abc";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor).Take(10))
            .EndCursor(after);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query($v0: String) { countries(first: 10, after: $v0) { nodes { name code } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    [Test]
    public void A_cursor_without_cursor_paging_is_declined()
    {
        string? after = null;

        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Offset).Take(10))
                .EndCursor(after));
    }

    [Test]
    public void A_cursor_that_is_not_a_string_is_declined()
    {
        CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor).Take(10))
                .Parameter("[EndCursor] int after", 0));
    }

    [Test]
    public void A_page_without_cursor_paging_is_declined()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Offset).Take(10))
                .ToPage(),
            says: "with ToPageAsync, ToPageAsync reads a cursor page");
}
