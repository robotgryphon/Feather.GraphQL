using Feather.GraphQL;
using Feather.GraphQL.Linq;
using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>
/// The chain shapes <c>[GraphQLQuery]</c> covers beyond a plain filtered sequence, as
/// <see cref="CompiledQueryShapeTests"/> runs them.
/// </summary>
/// <remarks>
/// Each method is only a chain; what reduces it is the terminal the test applies to the call, so
/// one method can be run as a sequence in one test and as a single row in another. The client the
/// requests go over is the acceptor, handed in per test so that no two tests share a handler.
/// </remarks>
public partial class ShapeQueries(HttpClient client)
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    // ---- ordering ---------------------------------------------------------------------------

    /// <summary>
    /// An ordering binds no value, so the whole sort argument is a constant.
    /// </summary>
    /// <remarks>
    /// Unbounded on purpose — FGQL012 is about the chain asking for every record, which is what
    /// keeps these two rows about the ordering and nothing else.
    /// </remarks>
#pragma warning disable FGQL012
    [GraphQLQuery]
    internal IQueryable<Person> Ordered()
        => GraphQLQueryable.For<Person>("people")
            .OrderBy(p => p.Name);

    [GraphQLQuery]
    internal IQueryable<Person> OrderedDown()
        => GraphQLQueryable.For<Person>("people")
            .OrderByDescending(p => p.Age)
            .ThenBy(p => p.Name);
#pragma warning restore FGQL012

    // ---- paging -----------------------------------------------------------------------------

    /// <summary>A page size the caller passes, which arrives as an argument rather than a tree.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> Paged(int size, int from)
        => GraphQLQueryable.For<Person>("people")
            .Skip(from)
            .Take(size);

    /// <summary>An ordering and a filter and a page together, to pin the numbering.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> Everything(int min, int size)
        => GraphQLQueryable.For<Person>("people")
            .Where(p => p.Age > min)
            .OrderBy(p => p.Name)
            .Take(size);

    // ---- set predicates ---------------------------------------------------------------------

    [GraphQLQuery]
    internal IQueryable<Article> Tagged(string[] tags)
        => GraphQLQueryable.For<Article>("articles")
            .Where(a => a.Tags.IsSupersetOf(tags));

    // ---- cursor pages -----------------------------------------------------------------------

    [GraphQLQuery]
    internal IQueryable<Person> Page(int size, [EndCursor] string? after, [StartCursor] string? before)
        => GraphQLQueryable.For<Person>("people", o => o.Paging = PagingKind.Cursor)
            .Take(size);

    /// <summary>
    /// A projected page, and an overload of <see cref="Names()"/> — which call is which is the
    /// generator's to tell apart, by signature.
    /// </summary>
    [GraphQLQuery]
    internal IQueryable<string> Names([EndCursor] string? after)
        => GraphQLQueryable.For<Person>("people", o => o.Paging = PagingKind.Cursor)
            .Select(p => p.Name)
            .Take(2);

    // ---- read-only members -----------------------------------------------------------------

    [GraphQLQuery]
    internal IQueryable<Listing> Listings()
        => GraphQLQueryable.For<Listing>("listings").Take(5);

    // ---- in --------------------------------------------------------------------------------

    [GraphQLQuery]
    internal IQueryable<Person> Named(string[] names)
        => GraphQLQueryable.For<Person>("people")
            .Where(p => names.Contains(p.Name));

    // ---- result operators -------------------------------------------------------------------

    /// <summary>
    /// The filter a <c>First(predicate)</c> would have carried, written into the chain.
    /// </summary>
    /// <remarks>
    /// A terminal handed a predicate is refused (FGQL018): its lambda would read values the
    /// method does not take. So the predicate is the chain's, and the terminal is bare.
    /// </remarks>
    [GraphQLQuery]
    internal IQueryable<Person> Called(string name)
        => GraphQLQueryable.For<Person>("people")
            .Where(p => p.Name == name);

#pragma warning disable FGQL012
    [GraphQLQuery]
    internal IQueryable<Person> People()
        => GraphQLQueryable.For<Person>("people");
#pragma warning restore FGQL012

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);

    // ---- projection -------------------------------------------------------------------------

    /// <summary>
    /// The projections that would drop data if the reply were read into the projected type.
    /// </summary>
    /// <remarks>
    /// Each of these has a member whose name is not the field's name, or is not a field at all.
    /// Read by name they would come back null; shaped by running the projection, they come back
    /// right — which is the whole reason the compiled path reads rows as the queried type and
    /// projects afterwards.
    /// </remarks>
#pragma warning disable FGQL012
    [GraphQLQuery]
    internal IQueryable<NameOnly> Names()
        => GraphQLQueryable.For<Person>("people")
            .Select(p => new NameOnly { Name = p.Name });

    /// <summary>A renamed member: the field is <c>name</c>, the property is <c>Title</c>.</summary>
    [GraphQLQuery]
    internal IQueryable<Renamed> RenamedPeople()
        => GraphQLQueryable.For<Person>("people")
            .Select(p => new Renamed { Title = p.Name, Years = p.Age });

    /// <summary>
    /// A member reached through another, which flattens in the projection but not in the JSON.
    /// </summary>
    /// <remarks>
    /// The strongest case for shaping rather than reading by name: the reply carries
    /// <c>{"lead":{"name":…}}</c> and the target has a flat <c>Title</c>, so there is no name to
    /// match at all. Read by name it would be null; projected, it is the lead's name.
    /// </remarks>
    [GraphQLQuery]
    internal IQueryable<Renamed> Leads()
        => GraphQLQueryable.For<Team>("teams")
            .Select(t => new Renamed { Title = t.Lead.Name, Years = t.Lead.Age });

    /// <summary>A bare member, where the row is not an object at all.</summary>
    [GraphQLQuery]
    internal IQueryable<string> JustNames()
        => GraphQLQueryable.For<Person>("people")
            .Select(p => p.Name);

    /// <summary>A constructor rather than an initializer, which names nothing at all.</summary>
    [GraphQLQuery]
    internal IQueryable<Pair> Pairs()
        => GraphQLQueryable.For<Person>("people")
            .Select(p => new Pair(p.Name, p.Age));

    // ---- a projection that ends in the caller's own code -------------------------------------

    /// <summary>
    /// A nested Select: the field the compiler has to trace is two levels down.
    /// </summary>
    /// <remarks>
    /// The inner chain runs client-side, over rows that have already arrived. What the compiler
    /// takes from it is which field to ask for; what it does with the field is copied into the
    /// shaping and runs there.
    /// </remarks>
    [GraphQLQuery]
    internal IQueryable<string[]> MemberNames()
        => GraphQLQueryable.For<Team>("teams")
            .Select(t => t.Members.Select(m => m.Name).ToArray());

    /// <summary>The same sequence, handed to a method of the caller's own.</summary>
    [GraphQLQuery]
    internal IQueryable<string> TeamRosters()
        => GraphQLQueryable.For<Team>("teams")
            .Select(t => t.Members.Select(m => m.Name).Roster());

    /// <summary>A method handed the members themselves, which may read any of them.</summary>
    [GraphQLQuery]
    internal IQueryable<string> TeamHeadcounts()
        => GraphQLQueryable.For<Team>("teams")
            .Select(t => t.Members.Headcount());

    // ---- what the caller does after its own await --------------------------------------------

    /// <summary>The oldest first, for a caller that reads the one row it keeps.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> Oldest()
        => GraphQLQueryable.For<Person>("people")
            .OrderByDescending(person => person.Age);
#pragma warning restore FGQL012

    // ---- a predicate written against the server's filter input -------------------------------

    /// <summary>
    /// A filter written against the server's own input model, compiled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The shape a real schema forces: a reply's <c>continent</c> is an object with a name, while
    /// the filter input's <c>continent</c> takes a string filter directly. A predicate over the
    /// element would lower one level too deep, so it is written against a model of the input
    /// instead — and the argument the server calls it by travels with it.
    /// </para>
    /// <para>
    /// Nothing about that is opaque to the compiler. The predicate is still a member path and an
    /// operation; only the type it is written against differs, and the lowering does not need to
    /// know that type to walk it.
    /// </para>
    /// </remarks>
    [GraphQLQuery]
    internal IQueryable<Person> InContinent(string continent)
        => GraphQLQueryable.For<Person>("people")
            .Where("filter", (PersonFilter f) => f.City == continent);

    /// <summary>The unnamed overload, which takes the argument name the options give.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> InCity(string city)
        => GraphQLQueryable.For<Person>("people")
            .Where((PersonFilter f) => f.City == city);

    // ---- paged fields -------------------------------------------------------------------------

    /// <summary>
    /// An offset-paged field wraps its rows in <c>items</c>, which the compiled read unwraps.
    /// </summary>
    /// <remarks>
    /// Unwrapped in the reader rather than by declaring a connection type: a generated wrapper
    /// would need a contract in this assembly's own <c>JsonSerializerContext</c>, which its
    /// generator cannot write for a type another generator emitted. The same method is counted
    /// by applying <c>CountAsync</c> to it, which asks the connection rather than the rows.
    /// </remarks>
    [GraphQLQuery]
    internal IQueryable<Person> PagedField(int min)
        => GraphQLQueryable.For<Person>("people", o => o.Paging = PagingKind.Offset)
            .Where(p => p.Age > min);
}

/// <summary>
/// The chain shapes <c>[GraphQLQuery]</c> covers beyond a plain filtered sequence.
/// </summary>
/// <remarks>
/// Each of these used to be a decline, and each asks a different question of the generated code:
/// an ordering has to be written out as a constant, a page has to be bound from a parameter, and
/// a terminal has to reduce the rows the way the runtime would — including by throwing the same
/// exception with the same message. Every one of them goes over a real <see cref="HttpClient"/>,
/// so what is asserted is what was posted and what was read back from the reply.
/// </remarks>
[TestFixture]
public class CompiledQueryShapeTests
{
    private const string Rows = """{"data":{"people":[{"name":"Ada","age":36}]}}""";
    private const string Two = """{"data":{"people":[{"name":"Ada","age":36},{"name":"Alan","age":41}]}}""";
    private const string Empty = """{"data":{"people":[]}}""";
    private const string Teams = """{"data":{"teams":[{"lead":{"name":"Ada","age":36}}]}}""";

    private static ShapeQueries Over(StubHandler handler) => new(handler.Client());

    // ---- ordering ---------------------------------------------------------------------------

    [Test]
    public async Task An_ordering_is_written_out_as_a_constant()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).Ordered().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: [PersonSortInput!]) { people(order: $v0) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":[{""name"":""ASC""}]}"));
        });
    }

    [Test]
    public async Task Several_keys_keep_their_order_and_direction()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).OrderedDown().ToArrayAsync(CancellationToken.None);

        Assert.That(handler.SentBody,
            Does.Contain(@"""v0"":[{""age"":""DESC""},{""name"":""ASC""}]"));
    }

    // ---- paging -----------------------------------------------------------------------------

    [Test]
    public async Task A_page_is_bound_from_the_methods_parameters()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).Paged(10, 20).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            // Binding order is the document's numbering: the page before the offset.
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: Int, $v1: Int) { people(take: $v0, skip: $v1) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":10,""v1"":20}"));
        });
    }

    [Test]
    public async Task Filter_order_and_page_are_numbered_as_the_document_declares_them()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).Everything(30, 5).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain(
                "query($v0: Int, $v1: [PersonSortInput!], $v2: Int) "
                + "{ people(where: { age: { gt: $v0 } }, order: $v1, take: $v2) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(
                @"""variables"":{""v0"":30,""v1"":[{""name"":""ASC""}],""v2"":5}"));
        });
    }

    // ---- set predicates ---------------------------------------------------------------------

    private const string Articles = """{"data":{"articles":[{"title":"Graphs","tags":["a","b"]}]}}""";

    [Test]
    public async Task A_superset_posts_one_some_comparison_per_value()
    {
        var handler = new StubHandler(Articles);

        var rows = await Over(handler).Tagged(["a", "b"]).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain(
                "query($v0: [ArticleFilterInput!]) { articles(where: { and: $v0 }) { title tags } }"));
            Assert.That(handler.SentBody, Does.Contain(
                @"""variables"":{""v0"":[{""tags"":{""some"":{""eq"":""a""}}},{""tags"":{""some"":{""eq"":""b""}}}]}"));

            Assert.That(rows.Single().Tags, Is.EquivalentTo(new[] { "a", "b" }));
        });
    }

    [Test]
    public async Task A_superset_of_nothing_posts_an_empty_list()
    {
        var handler = new StubHandler(Articles);
        var queries = Over(handler);

        await queries.Tagged([]).ToArrayAsync(CancellationToken.None);
        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":[]}"));

        await queries.Tagged(null!).ToArrayAsync(CancellationToken.None);
        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":[]}"));
    }

    [Test]
    public async Task A_superset_value_is_escaped_like_any_string()
    {
        var handler = new StubHandler(Articles);

        await Over(handler).Tagged(["say \"hi\""]).ToArrayAsync(CancellationToken.None);

        // The payload writer's own escaping, the same as for any other string value.
        Assert.That(handler.SentBody, Does.Contain(@"{""tags"":{""some"":{""eq"":""say \u0022hi\u0022""}}}"));
    }

    // ---- cursor pages -----------------------------------------------------------------------

    private const string PeoplePage = """
        {"data":{"people":{"nodes":[{"name":"Ada","age":36},{"name":"Alan","age":41}],
        "pageInfo":{"startCursor":"MA==","endCursor":"MQ==","hasNextPage":true,"hasPreviousPage":false}}}}
        """;

    [Test]
    public async Task A_page_reads_its_rows_and_cursors()
    {
        var handler = new StubHandler(PeoplePage);

        var page = await Over(handler).Page(2, null, null).ToPageAsync();

        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(p => p.Name), Is.EqualTo(new[] { "Ada", "Alan" }));
            Assert.That(page.StartCursor, Is.EqualTo("MA=="));
            Assert.That(page.EndCursor, Is.EqualTo("MQ=="));
            Assert.That(page.HasNextPage, Is.True);
            Assert.That(page.HasPreviousPage, Is.False);
        });
    }

    [Test]
    public async Task The_cursor_passed_decides_the_direction()
    {
        var handler = new StubHandler(PeoplePage);
        var queries = Over(handler);

        await queries.Page(2, null, null).ToPageAsync();
        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":2,""v1"":null,""v2"":null,""v3"":null}"));

        await queries.Page(2, "MQ==", null).ToPageAsync();
        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":2,""v1"":null,""v2"":""MQ=="",""v3"":null}"));

        await queries.Page(2, null, "Mg==").ToPageAsync();
        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":null,""v1"":2,""v2"":null,""v3"":""Mg==""}"));
    }

    [Test]
    public async Task A_projected_page_keeps_its_cursors()
    {
        var handler = new StubHandler("""
            {"data":{"people":{"nodes":[{"name":"Ada"}],"pageInfo":{"startCursor":"MA==","endCursor":"MA==","hasNextPage":false,"hasPreviousPage":true}}}}
            """);

        var page = await Over(handler).Names("x").ToPageAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain(
                "query($v0: String) { people(first: 2, after: $v0) { nodes { name } "
                + "pageInfo { startCursor endCursor hasNextPage hasPreviousPage } } }"));
            Assert.That(page.Items, Is.EqualTo(new[] { "Ada" }));
            Assert.That(page.HasPreviousPage, Is.True);
            Assert.That(page.EndCursor, Is.EqualTo("MA=="));
        });
    }

    [Test]
    public async Task An_empty_page_has_no_cursors()
    {
        var handler = new StubHandler("""
            {"data":{"people":{"nodes":[],"pageInfo":{"startCursor":null,"endCursor":null,"hasNextPage":false,"hasPreviousPage":false}}}}
            """);

        var page = await Over(handler).Page(2, null, null).ToPageAsync();

        Assert.Multiple(() =>
        {
            Assert.That(page.Items, Is.Empty);
            Assert.That(page.StartCursor, Is.Null);
            Assert.That(page.EndCursor, Is.Null);
        });
    }

    // ---- read-only members -----------------------------------------------------------------

    [Test]
    public async Task Computed_and_get_only_properties_are_left_to_the_type()
    {
        var handler = new StubHandler("""{"data":{"listings":[{"title":"graphs"}]}}""");

        var rows = await Over(handler).Listings().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("{ listings(take: 5) { title } }"));
            Assert.That(rows.Single().Title, Is.EqualTo("graphs"));
            Assert.That(rows.Single().Shouted, Is.EqualTo("GRAPHS"));
            Assert.That(rows.Single().Notes, Is.Empty);
        });
    }

    // ---- in --------------------------------------------------------------------------------

    [Test]
    public async Task Contains_posts_the_values_as_a_list()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).Named(["Ada", "Alan"]).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("query($v0: [String]) { people(where: { name: { in: $v0 } }) { name age } }"));
            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":[""Ada"",""Alan""]}"));
        });
    }

    // ---- result operators -------------------------------------------------------------------

    /// <summary>First asks the server for a page of one, and reduces to it.</summary>
    [Test]
    public async Task First_asks_for_one_row_and_returns_it()
    {
        var handler = new StubHandler(Rows);

        var person = await Over(handler).Called("Ada").FirstAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            // One is the compiler's number, so the document carries it and the payload has only
            // the filter's value in it.
            Assert.That(handler.SentBody, Does.Contain(
                @"query($v0: String) { people(where: { name: { eq: $v0 } }, take: 1) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":""Ada""}"));
            Assert.That(person.Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// The empty case throws what the runtime throws, message included — a compiled query has to
    /// mean the same thing as the chain it was written from.
    /// </summary>
    [Test]
    public void First_over_nothing_throws_what_the_runtime_throws()
    {
        var queries = Over(new StubHandler(Empty));

        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await queries.Called("Ada").FirstAsync(CancellationToken.None));

        Assert.That(thrown.Message, Is.EqualTo("The query returned no elements."));
    }

    [Test]
    public async Task FirstOrDefault_over_nothing_returns_null()
        => Assert.That(await Over(new StubHandler(Empty)).People().FirstOrDefaultAsync(CancellationToken.None),
            Is.Null);

    /// <summary>Single asks for two rows, which is how it can tell there was only one.</summary>
    [Test]
    public async Task Single_asks_for_two_rows()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).People().SingleAsync(CancellationToken.None);

        // Two, in the document, and nothing left for the payload to carry at all.
        Assert.That(handler.SentBody, Does.Contain(@"query { people(take: 2) { name age } }"));
        Assert.That(handler.SentBody, Does.Not.Contain(@"""variables"""));
    }

    [Test]
    public void Single_over_several_throws_what_the_runtime_throws()
    {
        var queries = Over(new StubHandler(Two));

        var thrown = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await queries.People().SingleAsync(CancellationToken.None));

        Assert.That(thrown.Message, Is.EqualTo("The query returned more than one element."));
    }

    /// <summary>An existence check selects one cheap scalar and reads no rows out at all.</summary>
    [Test]
    public async Task Any_selects_one_field_and_answers_from_the_row_count()
    {
        var present = new StubHandler(Rows);
        var absent = new StubHandler(Empty);

        bool found = await Over(present).OlderThan(30).AnyAsync(CancellationToken.None);
        bool none = await Over(absent).OlderThan(30).AnyAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(present.SentBody,
                Does.Contain("{ people(where: { age: { gt: $v0 } }, take: 1) { name } }"));
            Assert.That(found, Is.True);
            Assert.That(none, Is.False);
        });
    }

    // ---- projection -------------------------------------------------------------------------

    [Test]
    public async Task A_projection_narrows_the_selection_and_keeps_its_data()
    {
        var handler = new StubHandler(Rows);

        var names = await Over(handler).Names().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("{ people { name } }"));
            Assert.That(names[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>The case that used to be declined, and would have read as null if it were not.</summary>
    [Test]
    public async Task A_renamed_member_keeps_its_value()
    {
        var handler = new StubHandler(Rows);

        var rows = await Over(handler).RenamedPeople().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("{ people { name age } }"));
            Assert.That(rows[0].Title, Is.EqualTo("Ada"));
            Assert.That(rows[0].Years, Is.EqualTo(36));
        });
    }

    [Test]
    public async Task A_member_reached_through_another_keeps_its_value()
    {
        var handler = new StubHandler(Teams);

        var rows = await Over(handler).Leads().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("{ teams { lead { name age } } }"));
            Assert.That(rows[0].Title, Is.EqualTo("Ada"));
            Assert.That(rows[0].Years, Is.EqualTo(36));
        });
    }

    [Test]
    public async Task A_bare_member_projection_returns_the_member()
    {
        var handler = new StubHandler(Rows);

        var names = await Over(handler).JustNames().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("{ people { name } }"));
            Assert.That(names, Is.EqualTo(new[] { "Ada" }));
        });
    }

    /// <summary>A projection with a result operator, which shapes the one row it keeps.</summary>
    [Test]
    public async Task A_projection_with_a_result_operator_shapes_the_row_it_keeps()
    {
        var row = await Over(new StubHandler(Rows)).RenamedPeople().FirstAsync(CancellationToken.None);

        Assert.That(row.Title, Is.EqualTo("Ada"));
    }

    [Test]
    public async Task A_constructed_projection_keeps_its_arguments()
    {
        var rows = await Over(new StubHandler(Rows)).Pairs().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(rows[0].Name, Is.EqualTo("Ada"));
            Assert.That(rows[0].Age, Is.EqualTo(36));
        });
    }

    /// <summary>
    /// A projection, compiled, posts the bytes and gives the rows the runtime once agreed on.
    /// </summary>
    /// <remarks>
    /// The assertion that makes the shaping trustworthy. A projection that compiled to something
    /// subtly different would return data that looks plausible, which no amount of care in the
    /// generator rules out — only comparing it with a known-good answer does.
    /// </remarks>
    [Test]
    public async Task A_compiled_projection_gives_what_the_runtime_gives()
    {
        var compiled = new StubHandler(Rows);

        var mine = await Over(compiled).RenamedPeople().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            // Frozen from the runtime translation while both paths still existed. With the runtime
            // path gone, this literal is what is left of the comparison — the bytes the two agreed
            // on, rather than a guess at what the compiler ought to emit.
            const string Agreed =
                "{\"query\":\"query { people { name age } }\"}";

            Assert.That(compiled.SentBody, Is.EqualTo(Agreed));

            // The shaped values, which the runtime half used to supply for comparison. Frozen the
            // same way and for the same reason: they are what the two paths agreed on.
            Assert.That(mine[0].Title, Is.EqualTo("Ada"));
            Assert.That(mine[0].Years, Is.EqualTo(36));
        });
    }

    // ---- a projection that ends in the caller's own code -------------------------------------

    private const string Members =
        """{"data":{"teams":[{"members":[{"name":"Ada","age":36},{"name":"Alan","age":41}]}]}}""";

    [Test]
    public async Task A_nested_Select_asks_for_the_field_it_names()
    {
        var handler = new StubHandler(Members);

        var names = await Over(handler).MemberNames().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(
                """{"query":"query { teams { members { name } } }"}"""));

            Assert.That(names[0], Is.EqualTo(new[] { "Ada", "Alan" }));
        });
    }

    /// <summary>
    /// The case the compiler used to decline: a nested Select whose result the caller's own code
    /// processes.
    /// </summary>
    /// <remarks>
    /// Both halves are asserted because both were the complaint. The document names the one field
    /// the projection reads, and the method runs over what came back — which is the post-data
    /// shaping doing what the chain said, rather than the whole query being refused for a method
    /// the compiler was never going to understand.
    /// </remarks>
    [Test]
    public async Task A_method_of_the_callers_own_runs_over_what_came_back()
    {
        var handler = new StubHandler(Members);

        var rosters = await Over(handler).TeamRosters().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(
                """{"query":"query { teams { members { name } } }"}"""));

            Assert.That(rosters, Is.EqualTo(new[] { "Ada, Alan" }));
        });
    }

    /// <summary>
    /// A method given the objects gets all of their scalars, since which it reads is not visible.
    /// </summary>
    [Test]
    public async Task A_method_handed_the_objects_gets_their_fields_filled_in()
    {
        var handler = new StubHandler(Members);

        var lines = await Over(handler).TeamHeadcounts().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(
                """{"query":"query { teams { members { name age } } }"}"""));

            // Both fields arrived, which is the point: a method that reads more than the
            // projection names would otherwise be handed rows with the rest left empty.
            Assert.That(lines, Is.EqualTo(new[] { "Ada 36, Alan 41" }));
        });
    }

    // ---- what the caller does after its own await --------------------------------------------

    /// <summary>
    /// The rows awaited, and the answer processed by the caller's own code.
    /// </summary>
    /// <remarks>
    /// A query method no longer goes on after the await itself — it returns the chain, and the
    /// caller writes whatever follows after awaiting the terminal. What that has to prove is only
    /// that the document is still the chain's alone: what follows the await asks for nothing.
    /// </remarks>
    [Test]
    public async Task A_body_that_goes_on_after_the_await_runs_over_the_rows()
    {
        var handler = new StubHandler(Two);

        string roster = (await Over(handler).JustNames().ToArrayAsync(CancellationToken.None)).Roster();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo("""{"query":"query { people { name } }"}"""));
            Assert.That(roster, Is.EqualTo("Ada, Alan"));
        });
    }

    /// <summary>The rows as an argument rather than as a receiver.</summary>
    [Test]
    public async Task The_awaited_rows_are_substituted_where_the_await_was()
    {
        var handler = new StubHandler(Two);

        int total = Sum(await Over(handler).OlderThan(30).ToArrayAsync(CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain(
                "{ people(where: { age: { gt: $v0 } }) { name age } }"));

            Assert.That(total, Is.EqualTo(77));
        });
    }

    /// <summary>
    /// A terminal that reduces to one row reduces the same way when the caller reads it.
    /// </summary>
    [Test]
    public async Task A_body_reading_the_row_a_terminal_kept_gets_that_row()
    {
        var handler = new StubHandler(Two);

        string name = (await Over(handler).Oldest().FirstAsync(CancellationToken.None)).Name;

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Does.Contain("people(order: $v0, take: 1) { name age }"));
            Assert.That(name, Is.EqualTo("Ada"));
        });
    }

    private static int Sum(Person[] people) => people.Sum(person => person.Age);

    // ---- a predicate written against the server's filter input -------------------------------

    [Test]
    public async Task A_filter_shape_predicate_is_compiled()
    {
        var handler = new StubHandler(Rows);

        var people = await Over(handler).InContinent("London").ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            // The argument the overload named, and the filter written from the model's own field.
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: String) { people(filter: { city: { eq: $v0 } }) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":""London""}"));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    [Test]
    public async Task A_filter_shape_predicate_without_a_name_uses_the_default_argument()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).InCity("London").ToArrayAsync(CancellationToken.None);

        Assert.That(handler.SentBody, Does.Contain("people(where: { city: { eq: $v0 } })"));
    }

    /// <summary>
    /// A whole body, asserted byte for byte rather than by parts.
    /// </summary>
    /// <remarks>
    /// It was frozen from the runtime translation while both paths still existed; the filter has
    /// since moved out of a variable and into the document, so the two no longer agree about it and
    /// what this pins is the compiled output itself — nothing else asserts the envelope, the
    /// spacing and the variable numbering all at once.
    /// </remarks>
    [Test]
    public async Task A_compiled_filter_shape_is_what_composing_it_would_have_sent()
    {
        var compiled = new StubHandler(Rows);

        await Over(compiled).InContinent("London").ToArrayAsync(CancellationToken.None);

        const string Agreed =
            "{\"query\":\"query($v0: String) { people(filter: { city: { eq: $v0 } }) { name age } }\","
        + "\"variables\":{\"v0\":\"London\"}}";

        Assert.That(compiled.SentBody, Is.EqualTo(Agreed));
    }

    // ---- paged fields -------------------------------------------------------------------------

    [Test]
    public async Task A_paged_field_is_read_out_of_its_wrapper()
    {
        var handler = new StubHandler("""{"data":{"people":{"items":[{"name":"Ada","age":36}]}}}""");

        var people = await Over(handler).PagedField(30).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain("{ people(where: { age: { gt: $v0 } }) { items { name age } } }"));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>A count asks the connection rather than the rows, and reads no rows at all.</summary>
    [Test]
    public async Task A_count_reads_the_connections_own_field()
    {
        var handler = new StubHandler("""{"data":{"people":{"totalCount":42}}}""");

        int count = await Over(handler).PagedField(30).CountAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain("{ people(where: { age: { gt: $v0 } }) { totalCount } }"));
            Assert.That(count, Is.EqualTo(42));
        });
    }

    /// <inheritdoc cref="A_compiled_filter_shape_is_what_composing_it_would_have_sent"/>
    [Test]
    public async Task A_paged_field_posts_what_composing_it_would_have_posted()
    {
        var compiled = new StubHandler("""{"data":{"people":{"items":[]}}}""");

        await Over(compiled).PagedField(30).ToArrayAsync(CancellationToken.None);

        const string Agreed =
            "{\"query\":\"query($v0: Int) { people(where: { age: { gt: $v0 } }) { items { name age } } }\","
        + "\"variables\":{\"v0\":30}}";

        Assert.That(compiled.SentBody, Is.EqualTo(Agreed));
    }

    // ---- the whole bodies that pin the rest --------------------------------------------------

    /// <summary>
    /// The filter, ordering and page together, posted byte for byte.
    /// </summary>
    /// <remarks>
    /// The assertion that matters most in this file. The compiled path is a second implementation
    /// of the translator's output, and one that quietly disagrees asks the server for something
    /// other than what the chain said — which the server answers without complaint. Frozen from
    /// the runtime translation while both paths existed, as the others are.
    /// </remarks>
    [Test]
    public async Task The_compiled_request_is_what_composing_the_chain_would_have_sent()
    {
        var compiled = new StubHandler(Rows);

        await Over(compiled).Everything(30, 5).ToArrayAsync(CancellationToken.None);

        const string Agreed =
            "{\"query\":\"query($v0: Int, $v1: [PersonSortInput!], $v2: Int) "
        + "{ people(where: { age: { gt: $v0 } }, order: $v1, take: $v2) { name age } }\","
        + "\"variables\":{\"v0\":30,\"v1\":[{\"name\":\"ASC\"}],\"v2\":5}}";

        Assert.That(compiled.SentBody, Is.EqualTo(Agreed));
    }

    /// <inheritdoc cref="A_compiled_filter_shape_is_what_composing_it_would_have_sent"/>
    [Test]
    public async Task The_compiled_ordering_is_what_composing_it_would_have_sent()
    {
        var compiled = new StubHandler(Rows);

        await Over(compiled).OrderedDown().ToArrayAsync(CancellationToken.None);

        const string Agreed =
            "{\"query\":\"query($v0: [PersonSortInput!]) { people(order: $v0) { name age } }\",\"variables\":{\"v0\":[{\"age\":\"DESC\"},{\"name\":\"ASC\"}]}}";

        Assert.That(compiled.SentBody, Is.EqualTo(Agreed));
    }
}

/// <summary>What a projection narrows a person to.</summary>
public class NameOnly
{
    public required string Name { get; init; }
}

/// <summary>
/// A projection target whose members are named nothing like the fields they come from.
/// </summary>
/// <remarks>
/// Read into by name this would be two nulls. It is the shape the compiled path has to get right
/// rather than decline, because it is what projecting is for.
/// </remarks>
public class Renamed
{
    public string Title { get; set; } = "";

    public int Years { get; set; }
}

/// <summary>A target with no settable members at all, built by its constructor.</summary>
public sealed record Pair(string Name, int Age);

/// <summary>An element with a nested object, so a projection has something to reach through.</summary>
/// <remarks>
/// And a nested sequence, so one has something to reach <em>into</em>: a Select inside the
/// projection names a field two levels down, which is a field the compiler has to trace rather
/// than a chain it has to understand.
/// </remarks>
public class Team
{
    public required Person Lead { get; init; }

    public Person[] Members { get; init; } = [];
}

/// <summary>
/// The caller's own code, which a projection may end in.
/// </summary>
/// <remarks>
/// Deliberately opaque to the compiler: what these do with what they are given is not derivable
/// from anything it can see. What it can see is what they are given, and that is all it needs —
/// the fields are named at the call, and the call itself runs where the shaping runs.
/// </remarks>
internal static class Rosters
{
    /// <summary>Used both inside a projection and after a caller's own await.</summary>
    public static string Roster(this IEnumerable<string> names) => string.Join(", ", names);

    /// <summary>Reads a field the projection never names, which is why all of them are asked for.</summary>
    public static string Headcount(this IEnumerable<Person> members)
        => string.Join(", ", members.Select(member => $"{member.Name} {member.Age}"));
}

/// <summary>
/// A model of the server's filter input, whose shape is not the element's.
/// </summary>
/// <remarks>
/// <c>Person.Home</c> is an object with a city; the filter input takes the city directly. That
/// mismatch is what the filter-shape overloads exist for.
/// </remarks>
public class PersonFilter
{
    public string? City { get; set; }
}
