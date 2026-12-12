using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Analyzers.Tests;

/// <summary>
/// What the compiler makes of a chain isolated to a <c>[GraphQLQuery]</c> method.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CompiledDocumentTests"/> proves the compiled call sends the right bytes; these prove
/// which chains become one, and how the reply is read back and shaped. The distinction matters
/// because a chain that is not compiled is not run at all — nothing translates one at run time any
/// more — so the only way to tell a chain that was compiled from one that was quietly left alone
/// is to look at what came out.
/// </para>
/// <para>
/// Every declining case therefore asserts two things: that nothing was emitted, and that
/// <c>FGQL015</c> said why. An attribute that silently does nothing is the failure mode this
/// whole surface has to avoid.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledQueryTests
{
    // ---- how a reply is read ------------------------------------------------------------------

    /// <summary>A count asks the connection, so it reads no rows.</summary>
    [Test]
    public void A_count_reads_the_connections_own_field()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Offset))
            .Count()
            .Replies("""{"data":{"countries":{"totalCount":3}}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { totalCount } }"));
            Assert.That(query.Result, Is.EqualTo(3));

            // A count has no rows to model, so the generated reply is the envelope alone — and
            // the envelope already reads the count on its way past.
            Assert.That(query.Source, Does.Contain("ParseCount"));
            Assert.That(query.Source, Does.Contain("\"totalCount\"u8"));
            Assert.That(query.Source, Does.Not.Contain("_Row"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A paged field's rows sit inside a wrapper, which the paged reader unwraps.</summary>
    [Test]
    public void A_paged_field_is_read_through_the_wrapper()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor))
            .Replies("""{"data":{"countries":{"nodes":[{"name":"Canada","code":"CA"}]}}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { nodes { name code } } }"));
            Assert.That(((Country[])query.Result!).Select(c => c.Code), Is.EqualTo(new[] { "CA" }));

            // The wrapper is stepped through by the generated reader rather than by a reader of
            // this library's, so what proves it is the emitted code naming the members.
            Assert.That(query.Source, Does.Contain("\"nodes\"u8"));

            // The document asked for nodes, so the reader reads nodes. The other wrapper is not a
            // fallback this reply could need — the same compilation printed both — and a reader
            // that looked for it would compare every property of the connection against a name
            // this server was never asked to send.
            Assert.That(query.Source, Does.Not.Contain("\"items\"u8"));
            Assert.That(query.Source, Does.Not.Contain("\"totalCount\"u8"));
        });
    }

    /// <summary>The other paging kind unwraps the other member, and only that one.</summary>
    [Test]
    public void An_offset_paged_field_is_read_through_its_own_wrapper()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Offset));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { items { name code } } }"));
            Assert.That(query.Source, Does.Contain("\"items\"u8"));
            Assert.That(query.Source, Does.Not.Contain("\"nodes\"u8"));
            Assert.That(query.Source, Does.Not.Contain("\"totalCount\"u8"));
        });
    }

    /// <summary>
    /// An un-paged field has no wrapper at all, and its reader steps into none.
    /// </summary>
    /// <remarks>
    /// The rows are the field's own value. A reader that checked for a connection first would pay
    /// for the possibility on every reply of a query whose document can never produce one.
    /// </remarks>
    [Test]
    public void An_unpaged_field_is_read_without_a_wrapper()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries"));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { name code } }"));
            Assert.That(query.Source, Does.Not.Contain("\"nodes\"u8"));
            Assert.That(query.Source, Does.Not.Contain("\"items\"u8"));

            // Nothing selected a count, so the reply has no field to carry one.
            Assert.That(query.Source, Does.Not.Contain("\"totalCount\"u8"));
            Assert.That(query.Source, Does.Not.Contain("TotalCount"));
        });
    }

    /// <summary>
    /// A page is read as the rows and the connection's pageInfo, out of one reply.
    /// </summary>
    [Test]
    public void A_page_reads_its_rows_and_its_page_info()
    {
        string? after = "abc";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries", o => o.Paging = PagingKind.Cursor).Take(25))
            .EndCursor(after)
            .ToPage()
            .Replies("""
                {"data":{"countries":{"nodes":[{"name":"Canada","code":"CA"}],
                "pageInfo":{"startCursor":"s","endCursor":"e","hasNextPage":true,"hasPreviousPage":false}}}}
                """);

        Assert.Multiple(() =>
        {
            Assert.That(query.Source, Does.Contain("ReadPageInfo(ref reader"));
            Assert.That(query.Source, Does.Contain(
                "new global::Feather.GraphQL.GraphQLPage<global::Feather.GraphQL.Linq.Analyzers.Tests.Country>"
                + "(rows, reply.StartCursor, reply.EndCursor, reply.HasNextPage, reply.HasPreviousPage)"));

            var page = (GraphQLPage<Country>)query.Result!;

            Assert.That(page.Items.Select(c => c.Code), Is.EqualTo(new[] { "CA" }));
            Assert.That(page.EndCursor, Is.EqualTo("e"));
            Assert.That(page.HasNextPage, Is.True);
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>Properties nothing can set are not fields: not asked for, and not assigned.</summary>
    [Test]
    public void Properties_without_a_setter_are_not_fields()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Shelf>("shelves").Take(5));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { shelves(take: 5) { title } }"));
            Assert.That(query.Source, Does.Not.Contain("Shouted ="));
            Assert.That(query.Source, Does.Not.Contain("Notes ="));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- a projection -------------------------------------------------------------------------

    /// <summary>
    /// A projection is re-emitted, not matched by name, so a rename shapes rather than declines.
    /// </summary>
    /// <remarks>
    /// The rows are read as the queried type and the projection runs over them, which is what
    /// makes this the author's own code rather than a mapping this generator has to get right.
    /// </remarks>
    [Test]
    public void A_projection_is_re_emitted_over_the_rows_it_read()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => new Renamed { Title = c.Name }))
            .Replies("""{"data":{"countries":[{"name":"Canada"}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { name } }"));

            // The payload is mirrored, and the projection runs over the mirror — which its own
            // members are named for, so the author's lambda needs no rewriting to compile.
            Assert.That(query.Source, Does.Contain("file readonly struct Query_Sequence_Row"));
            Assert.That(query.Source, Does.Contain("Title = c.Name"));
            Assert.That(((Renamed[])query.Result!).Select(r => r.Title), Is.EqualTo(new[] { "Canada" }));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A member reached through another, which no name could have matched.</summary>
    [Test]
    public void A_projection_reaching_through_a_member_shapes_it()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => new Renamed { Title = c.Continent.Name }));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { name } } }"));
            Assert.That(query.Source, Does.Contain("Title = c.Continent.Name"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>An object member declared nullable, which is read into the type without its <c>?</c>.</summary>
    [Test]
    public void A_nullable_object_member_is_read_into_its_type()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Province>("provinces")
            .Select(r => new Province { Name = r.Name, Parent = r.Parent }));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { provinces { name parent { code name } } }"));
            Assert.That(query.Source, Does.Not.Contain("Continent?\n"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A projection whose own Select reaches into a nested sequence.
    /// </summary>
    /// <remarks>
    /// Nothing about the inner chain is the compiler's business: it runs client-side, over rows
    /// that have already arrived, and what it decides is the shape of the answer. What the
    /// compiler has to get right is the field it names, two levels down — and that the lambda
    /// comes out the other side as the one that was written.
    /// </remarks>
    [Test]
    public void A_nested_Select_is_compiled()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => c.Continent.Countries.Select(n => n.Name).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { name } } } }"));
            Assert.That(query.Source, Does.Contain("c.Continent.Countries.Select(n => n.Name).ToArray()"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A method of the caller's own, which is where the tracing stops rather than where it gives
    /// up.
    /// </summary>
    /// <remarks>
    /// What the method does is not knowable here and does not have to be: it runs client-side
    /// over the values the projection hands it, and those are named at the call. So the fields
    /// are traced through it and the call itself is copied into the shaping, where it runs over
    /// the rows exactly as it would have.
    /// </remarks>
    [Test]
    public void A_method_of_the_callers_own_is_where_the_tracing_stops()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => c.Continent.Countries.Select(n => n.Name).Joined()));

        Assert.Multiple(() =>
        {
            // The inner Select said which field, so that is the only one asked for.
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { name } } } }"));
            Assert.That(query.Source, Does.Contain("c.Continent.Countries.Select(n => n.Name).Joined()"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A method handed the objects themselves, which may read any of them.
    /// </summary>
    /// <remarks>
    /// Which of the fields it reads is not visible, so all of them are asked for — the same
    /// answer naming a member without projecting gives. The alternative is a row whose other
    /// fields are silently empty, which the method has no way to tell from data.
    /// </remarks>
    [Test]
    public void A_method_handed_a_member_gets_that_members_own_fields()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => c.Continent.Countries.Weigh()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { name code } } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// An inner chain that names no field of its own still leaves the member it ran over needing
    /// a selection set.
    /// </summary>
    /// <remarks>
    /// Which is asked of that member rather than of what the chain turned it into. The two are
    /// the same type whenever the chain only filters or orders, and different the moment it
    /// projects — at which point the fields of the projected type are fields no country has, and
    /// a document naming them is one the server rejects.
    /// </remarks>
    [Test]
    public void A_nested_chain_naming_no_field_expands_the_member_it_read()
    {
        string title = "x";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => c.Continent.Countries.Select(n => new Renamed { Title = title }).ToArray()))
            .Variable(title);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { name code } } } }"));

            // An array of arrays, whose size goes in the brackets the type's spelling starts with.
            Assert.That(query.Source, Does.Contain("new global::Feather.GraphQL.Linq.Analyzers.Tests.Renamed[source.Length][]"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A predicate inside the projection names fields too, and they are traced.</summary>
    [Test]
    public void A_predicate_inside_the_projection_is_traced()
    {
        string code = "CA";

        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => c.Continent.Countries
                    .Where(n => n.Code == code)
                    .Select(n => n.Name)
                    .ToArray()))
            .Variable(code);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { code name } } } }"));

            // The value the predicate compares against is the method's own parameter, which the
            // replacement has in scope: the filter runs client-side, so nothing is bound for it.
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Source, Does.Contain("n.Code == code"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// The row a projection runs over is the payload's, not the queried type.
    /// </summary>
    /// <remarks>
    /// Its fields are the element's and are read through as such, but it is not that type, so
    /// handing it to something that wants the element cannot work. Declined here rather than left
    /// to the generated file, where it would be the compiler's error about generated code.
    /// </remarks>
    [Test]
    public void A_projection_passing_the_row_itself_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries").Select(c => c.Describe())),
            says: "'c' is used here as a 'Country' rather than read through",
            at: "c");

    /// <summary>
    /// A type the projection names is written out in full, since the generated file does not
    /// share the scope the projection was written in.
    /// </summary>
    [Test]
    public void A_type_a_projection_names_is_written_out_in_full()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => new Renamed { Title = c.Name }));

        Assert.That(query.Source, Does.Contain("new global::Feather.GraphQL.Linq.Analyzers.Tests.Renamed"));
    }

    /// <summary>
    /// A value the projection reads from the declaring type is not available where the call is.
    /// </summary>
    /// <remarks>
    /// The same boundary the attribute draws for everything else: what the replacement can see is
    /// what the caller handed it. A local cannot appear here at all — the body is one expression,
    /// so there is nowhere to declare one — which leaves the declaring type's own state as the
    /// way to reach outside it.
    /// </remarks>
    [Test]
    public void A_projection_reading_the_declaring_types_state_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries").Select(c => new Renamed { Title = _suffix }))
                .Declare("private static readonly string _suffix = \"!\";"),
            says: "'_suffix' is private to 'Snippet'",
            at: "_suffix");

    private static readonly string _suffix = "!";

    /// <summary>
    /// A helper the generated file can see is written with the type that declares it.
    /// </summary>
    /// <remarks>
    /// The same reason every type name is written out: the replacement lives in a file of its
    /// own, where a name that resolved because the declaring type was around it resolves as
    /// nothing at all.
    /// </remarks>
    [Test]
    public void A_helper_named_on_its_own_is_written_with_its_type()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => new Renamed { Title = Shout(c.Name) }))
            .Declare("internal static string Shout(string value) => value.ToUpperInvariant();")
            .Replies("""{"data":{"countries":[{"name":"Canada"}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Source, Does.Contain("Title = global::Snippet.Shout(c.Name)"));
            Assert.That(((Renamed[])query.Result!).Select(r => r.Title), Is.EqualTo(new[] { "CANADA" }));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A private helper is not reachable from the file the replacement lives in.</summary>
    [Test]
    public void A_projection_calling_a_private_helper_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries").Select(c => new Renamed { Title = Shout(c.Name) }))
                .Declare("private static string Shout(string value) => value;"),
            says: "'Shout' is private to 'Snippet'",
            at: "Shout(c.Name)");

    /// <summary>The helper the two cases above name, declared again in the snippet as each needs it.</summary>
    private static string Shout(string value) => value.ToUpperInvariant();

    /// <summary>
    /// A body that does something around the chain declines.
    /// </summary>
    /// <remarks>
    /// What the chain stands for ends at the queryable the method returns, and a wrapper around
    /// that is code the replacement would drop: the call is replaced by one that runs nothing.
    /// What the caller does with the answer is theirs, and runs; what the method does to the query
    /// is the method's, and cannot.
    /// </remarks>
    [Test]
    public void A_body_that_wraps_the_chain_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(CallersOwn.Wrap(GraphQLQueryable.For<Country>("countries")
                .Select(c => new Country { Name = c.Name }))));

    // ---- flattening and grouping ------------------------------------------------------------

    /// <summary>
    /// A chain's own <c>SelectMany</c> is not a query, and the refusal names it.
    /// </summary>
    /// <remarks>
    /// A document asks the server for rows of one field. Flattening them is a thing to do to rows
    /// — the server has no say in it and no syntax for it — so the operator has no translation
    /// rather than a missing one. What used to be said about it was that the chain "could not be
    /// read as one query ending in this method", which is true of a dozen other faults too.
    /// </remarks>
    [Test]
    public void A_chains_own_SelectMany_is_refused_by_name()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .SelectMany(c => c.Continent.Countries)
                .Select(n => n.Name)),
            says: "'SelectMany' is not one of the operators a query can be compiled from",
            at: "SelectMany");

    /// <summary>The same of <c>GroupBy</c>, and of everything else <c>Queryable</c> offers.</summary>
    [Test]
    public void A_chains_own_GroupBy_is_refused_by_name()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .GroupBy(c => c.Code)
                .Select(g => g.Key)),
            says: "'GroupBy' is not one of the operators a query can be compiled from",
            at: "GroupBy");

    /// <summary>
    /// The names of the countries in a continent, which is one path down and no more.
    /// </summary>
    /// <remarks>
    /// Pinned because it is the shape everything else here is measured against. A document that
    /// walks back up to a field it already had — <c>countries { continent { countries { name }
    /// } }</c> — is a second trip through the resolvers for rows the first trip fetched, and the
    /// only thing that should ever produce one is a projection that asked for it in so many words.
    /// </remarks>
    [Test]
    public void The_names_of_the_countries_in_a_continent_are_one_path_down()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Continent>("continents")
            .Select(c => c.Countries.Select(n => n.Name).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { continents { countries { name } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A flatten one level down, which is the same path with one more step in it.
    /// </summary>
    /// <remarks>
    /// What <c>SelectMany</c> is for: the rows are two collections deep and the projection wants
    /// them as one. The document is still one path down — nothing asked for twice, and nothing
    /// asked for above the flattened rows, since nothing named a field there.
    /// </remarks>
    [Test]
    public void A_SelectMany_flattens_one_level_down()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Hemisphere>("hemispheres")
            .Select(h => h.Continents.SelectMany(c => c.Countries).Select(n => n.Name).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { hemispheres { continents { countries { name } } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// Inside the projection it is ordinary client-side code, and the fields it names are asked
    /// for where they land.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The related listings of the related listings: <c>SelectMany</c> runs over rows that have
    /// already arrived, so what the compiler has to get right is which fields it reads and where
    /// they sit — <c>name</c> belongs to the listings the selector reached, two deep, and not to
    /// the ones it ran over.
    /// </para>
    /// <para>
    /// Written over a member holding its own type on purpose, because that is the case that used
    /// to go wrong quietly: where the two levels are different types the mistake is a refusal,
    /// and where they are the same it was a document asking for a field at the wrong depth and
    /// every scalar of the right one besides.
    /// </para>
    /// </remarks>
    [Test]
    public void A_SelectMany_inside_the_projection_asks_where_it_lands()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Listing>("listings")
            .Select(l => l.Related.SelectMany(r => r.Related).Select(x => x.Name).ToArray()));

        Assert.Multiple(() =>
        {
            // One `name`, on the listings the selector reached rather than the ones it ran over.
            Assert.That(query.Document, Is.EqualTo("query { listings { related { related { name } } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>A flattened member that is a list of scalars needs no selection set at all.</summary>
    [Test]
    public void A_SelectMany_over_scalars_asks_for_the_member_alone()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Listing>("listings")
            .Select(l => l.Related.SelectMany(r => r.Tags).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { listings { related { tags } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A grouping's <c>Key</c> is not a field, and asking for one is not a document any server
    /// answers.
    /// </summary>
    /// <remarks>
    /// <c>Key</c> is a property, which is all this used to ask — so <c>g.Key</c> was written into
    /// the document beside the fields the key selector had already asked for, and the reply then
    /// could not be modelled because <c>Country</c> has no such member. The value is the key
    /// selector's, computed where the rows are, and the fields it reads are what the document
    /// needs.
    /// </remarks>
    [Test]
    public void A_groupings_key_is_read_where_the_rows_are()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Continent>("continents")
            .Select(c => c.Countries.GroupBy(n => n.Code).Select(g => g.Key).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { continents { countries { code } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>What a grouping holds is still rows, and fields read off those are asked for.</summary>
    [Test]
    public void A_field_read_through_a_grouping_is_asked_for()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Continent>("continents")
            .Select(c => c.Countries.GroupBy(n => n.Code).Select(g => g.First().Name).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { continents { countries { code name } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A lambda that takes more than one row binds all of them, by type.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The regression this is here for was silent, which is the only kind worth writing a test
    /// this specific for. A two-parameter lambda had no parameter this could name, so both of its
    /// parameters were names in no scope — and a name in no scope had just been taught to mean "a
    /// value of the caller's own, which asks the server for nothing". <c>a.Name</c> asked for
    /// nothing, the document went out without <c>name</c>, the generated code compiled because
    /// the row was the caller's own type, and <c>Name</c> came back null.
    /// </para>
    /// <para>
    /// Deciding each parameter by its type rather than by its position is what makes one rule
    /// serve <c>Zip</c>, <c>SelectMany</c>'s result selector and the indexed overloads alike.
    /// </para>
    /// </remarks>
    [Test]
    public void A_lambda_taking_two_rows_binds_both()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Continent>("continents")
            .Select(c => c.Countries.Where(n => n.Code != "")
                .Zip(c.Countries, (a, b) => a.Name + b.Code)
                .ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { continents { countries { code name } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- a value the model takes whole ------------------------------------------------------

    /// <summary>
    /// A type whose model declared a converter is one field, not a selection set over its
    /// properties.
    /// </summary>
    /// <remarks>
    /// The half that reads the reply already knew this: a member the model converts is read
    /// through the converter whatever the query asked for beneath it. The half that writes the
    /// document did not, so it descended into the properties and asked for
    /// <c>issued { issuer serial }</c> — a selection set over a field the server sends as one
    /// value, which is the query being refused rather than anything subtle going wrong later.
    /// A converter is the model saying this value is not shaped by its properties, and that is as
    /// true of the document as it is of the reader.
    /// </remarks>
    [Test]
    public void A_type_its_model_converts_is_asked_for_as_one_field()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Invoice>("invoices"));

        Assert.Multiple(() =>
        {
            // `origin` is the same type with nothing said about it, and so is not a leaf and not
            // selected — which is what the automatic selection does with any object.
            Assert.That(query.Document, Is.EqualTo("query { invoices { number total issued where } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A projection reading a property of such a value asks for the value, and reads the property
    /// where the rows are.
    /// </summary>
    /// <remarks>
    /// The same rule a scalar has already: <c>c.Name.Length</c> asks for <c>name</c> and takes the
    /// length client-side, because tracing on would ask for <c>name { length }</c>. A converted
    /// type is a value in exactly that sense — the converter hands back a whole <c>Stamp</c>, and
    /// <c>Serial</c> is read off it.
    /// </remarks>
    [Test]
    public void A_property_of_a_converted_value_is_read_where_the_rows_are()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Invoice>("invoices").Select(x => x.Issued.Serial))
            .Replies("""{"data":{"invoices":[{"issued":"acme:42"}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { invoices { issued } }"));

            // And the two halves agree about it: the field the document asked for as one value is
            // the one the reader reads through the converter.
            Assert.That(query.Source, Does.Contain("_issuedConverter.Read(ref reader"));
            Assert.That((string[])query.Result!, Is.EqualTo(new[] { "42" }));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A converter on the member rather than on the type settles that member alone.
    /// </summary>
    /// <remarks>
    /// <c>Where</c> and <c>Origin</c> are the same type, and only one of them carries a converter.
    /// The reader has always read them differently; the document now does too, which is the whole
    /// of what agreeing means here.
    /// </remarks>
    [Test]
    public void A_converter_on_the_member_settles_that_member_alone()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Invoice>("invoices")
            .Select(x => new Invoice { Where = x.Where, Origin = x.Origin }));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { invoices { where origin { city country } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A converter neither half could use leaves the type an object to both of them.
    /// </summary>
    /// <remarks>
    /// <c>System.Text.Json</c> wants a public constructor taking nothing and refuses the attribute
    /// without one, so a model that declares this is already broken — but the two halves of a
    /// query still have to be broken the same way. They read one rule, in
    /// <see cref="GraphQLTypeFacts"/>, so that "which converters count" cannot be answered twice.
    /// </remarks>
    [Test]
    public void A_converter_nothing_can_build_is_not_a_converter_to_either_half()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Sealed>("sealeds"));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { sealeds { label } }"));
            Assert.That(query.Source, Does.Not.Contain("Converter.Read(ref reader"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    // ---- what a refusal says, and what it points at -----------------------------------------

    /// <summary>
    /// A member is held as the caller declared it, whatever way they spelled "many of these".
    /// </summary>
    /// <remarks>
    /// <para>
    /// The shape that used to send people looking: a projection that is perfectly ordinary C# and
    /// a document that is perfectly ordinary GraphQL, refused because of how one member of the
    /// queried type happened to be declared. Only <c>T[]</c> was accepted, which is a strange
    /// thing to be told about a model the serializer this replaced read without complaining.
    /// </para>
    /// <para>
    /// A reader accumulates a list as it reads, because that is the only shape that can be filled
    /// without knowing the count first — so a member declared as a <c>List</c> is that list, with
    /// no copy between them.
    /// </para>
    /// </remarks>
    [Test]
    public void A_collection_is_held_as_the_member_declares_it()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Listing>("listings")
                .Select(l => l.Members.Select(m => m.Name).Joined()))
            .Replies("""{"data":{"listings":[{"members":[{"name":"a"},{"name":"b"}]}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { listings { members { name } } }"));

            // Declared as the member is, because the projection is the caller's own code and was
            // written against that type — and filled with the list the reader accumulated.
            Assert.That(query.Source, Does.Contain("public readonly global::System.Collections.Generic.List<"));
            Assert.That(query.Source, Does.Contain("_members = _membersItems;"));
            Assert.That((string[])query.Result!, Is.EqualTo(new[] { "a, b" }));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A member declared read-only is held read-only, and costs nothing to hold.
    /// </summary>
    /// <remarks>
    /// A row is a payload rather than a model: nothing may add to it, and a member typed as
    /// something that can be added to says otherwise. Where the caller declared a read-only
    /// collection this can say so — and where they did not, it cannot, because the projection
    /// they wrote against a <c>List</c> is copied verbatim and has to go on compiling.
    /// </remarks>
    [Test]
    public void A_member_declared_read_only_is_held_read_only()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Catalogue>("catalogues")
            .Select(c => c.Entries.Select(e => e.Name).Joined()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Source, Does.Contain("public readonly global::System.Collections.Generic.IReadOnlyList<"));
            Assert.That(query.Source, Does.Contain("_entries = _entriesItems;"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A member nothing knows how to build is refused, and told what would work.
    /// </summary>
    /// <remarks>
    /// The set of conversions is the set that can be recognised with certainty — a constructor
    /// taking a collection, or a collection expression the type says how to build. A conversion
    /// guessed at here would be a reply read into the wrong shape rather than a build that fails,
    /// so anything else is a refusal that names the member and the two ways out of it.
    /// </remarks>
    [Test]
    public void A_collection_the_reader_cannot_build_recommends_a_read_only_one()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Hoard>("hoards").Select(h => h.Tags.Count())),
            says: "Declare it 'IReadOnlyCollection<string>', which the rows satisfy as they are",
            at: "Tags");

    /// <summary>
    /// A member whose type the generated reader has no read for is named, and pointed at.
    /// </summary>
    /// <remarks>
    /// The other half of the same message: the read is declined because of the member's type
    /// rather than because of how many of it there are, and the two are not fixed the same way.
    /// </remarks>
    [Test]
    public void A_member_with_no_certain_read_names_the_member()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Listing>("listings")
                .Select(l => new Renamed { Title = l.Span.ToString() })),
            says: "'Span' is a 'TimeSpan', which the generated reader has no read for that is certainly right",
            at: "Span");

    // ---- a projection that mixes the row with everything else -------------------------------

    /// <summary>
    /// A projection may name values that are not the row's.
    /// </summary>
    /// <remarks>
    /// A constant, a static of somebody else's, anything the call site can see: it reads no row,
    /// so it asks the server for nothing, and it is copied into the shaping where it goes on
    /// meaning what it meant. Naming a member is what puts a field in the document — but only
    /// when the member is a row's, which is a question about where the read starts rather than
    /// about the read.
    /// </remarks>
    [Test]
    public void A_projection_may_mix_in_a_value_that_is_not_the_rows()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => new Renamed { Title = Labels.Default + c.Name }));

        Assert.Multiple(() =>
        {
            // The constant asked for nothing, and the field beside it still asked for itself.
            Assert.That(query.Document, Is.EqualTo("query { countries { name } }"));
            Assert.That(query.Source, Does.Contain("Title = global::Feather.GraphQL.Linq.Analyzers.Tests.Labels.Default + c.Name"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A nested lambda may read the row it is nested inside, and that field is asked for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The case this walk was rebuilt for. A projection nests, so more than one row is in scope
    /// inside an inner lambda, and a read belongs to whichever one it starts at. Tracking only
    /// the innermost made <c>c.Code</c> here name nothing the innermost row had, which meant it
    /// was skipped — the document went out without <c>code</c>, and the shaping that came back
    /// read <c>c.Code</c> off a row that had no such member.
    /// </para>
    /// <para>
    /// Which is the worst shape a bug in this file can take: not a refusal, but a wrong document
    /// and generated code that does not compile, from a projection that is ordinary C#. The
    /// harness compiles what the generator emitted for exactly this reason.
    /// </para>
    /// </remarks>
    [Test]
    public void A_nested_lambda_may_read_the_row_it_is_nested_in()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => c.Continent.Countries.Select(n => n.Name + c.Code).ToArray()));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { name } } code } }"));
            Assert.That(query.Source, Does.Contain("c.Continent.Countries.Select(n => n.Name + c.Code).ToArray()"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A sequence of the caller's own, filtered by a field of the row.
    /// </summary>
    /// <remarks>
    /// Both halves at once: the sequence is not the graph's and asks for nothing, while the
    /// lambda over it reads a row from further out and asks for that. The operators run
    /// client-side either way, so the whole of it is copied into the shaping.
    /// </remarks>
    [Test]
    public void A_sequence_of_the_callers_own_may_be_filtered_by_a_row_field()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => Labels.All.Where(l => l == c.Code).Joined()));

        Assert.Multiple(() =>
        {
            // Only the field the predicate compared against: the list it filtered is not the
            // server's to send.
            Assert.That(query.Document, Is.EqualTo("query { countries { code } }"));
            Assert.That(query.Source, Does.Contain("global::Feather.GraphQL.Linq.Analyzers.Tests.Labels.All.Where(l => l == c.Code)"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A lambda over what an operator in front of it produced is refused, not guessed at.
    /// </summary>
    /// <remarks>
    /// The other side of knowing which row a read belongs to. <c>r</c> here ranges over
    /// <c>Renamed</c>, which the nested <c>Select</c> made up client-side — so <c>r.Title</c> is
    /// not a field of anything the server has, and placing it under <c>countries</c> would ask
    /// for a field no country has. It was placed there until this walk learned what each node
    /// stands for.
    /// </remarks>
    [Test]
    public void A_lambda_over_what_a_projection_produced_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => c.Continent.Countries
                    .Select(n => new Renamed { Title = n.Name })
                    .Where(r => r.Title != "")
                    .ToArray())),
            says: "ranges over what an operator in front of it produced rather than over rows of the graph",
            at: "r");

    /// <summary>
    /// What is written after a scalar field reads the value the server sent.
    /// </summary>
    /// <remarks>
    /// <c>Length</c> is a property, and for a while that was all this asked: the path was traced
    /// through it and the document went out asking for <c>name { length }</c>, which is not a
    /// thing a schema has. A field that needs no selection set is where a path ends — what
    /// follows it happens where the rows are, like everything else client-side.
    /// </remarks>
    [Test]
    public void A_member_of_a_scalar_field_is_read_where_the_rows_are()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
                .Select(c => c.Name.Trim().Length))
            .Replies("""{"data":{"countries":[{"name":" Peru "}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { name } }"));
            Assert.That(query.Source, Does.Contain("c.Name.Trim().Length"));
            Assert.That((int[])query.Result!, Is.EqualTo(new[] { 4 }));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A path may run through a client-side call that lands back on a row.
    /// </summary>
    /// <remarks>
    /// <c>First()</c> hands back one of the rows the member holds, so the field named after it is
    /// that member's field and the path goes on from where the chain landed. What makes this safe
    /// to follow rather than a guess is the node knowing which type its fields belong to: a chain
    /// that projected hands back something else, and is refused instead.
    /// </remarks>
    [Test]
    public void A_path_may_run_through_a_call_that_lands_back_on_a_row()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => c.Continent.Countries.First().Continent.Name));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo("query { countries { continent { countries { continent { name } } } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A path may run through an index, which changes which row is read and not which fields it
    /// has — including an index that is itself a field.
    /// </summary>
    [Test]
    public void A_path_may_run_through_an_index()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Country>("countries")
            .Select(c => Labels.Map[c.Code] + c.Continent.Countries[0].Name));

        Assert.Multiple(() =>
        {
            // The lookup is the caller's own and asks for nothing; the field it is indexed by,
            // and the field read off the row the index picked, are both asked for.
            Assert.That(query.Document, Is.EqualTo("query { countries { code continent { countries { name } } } }"));
            Assert.That(query.Diagnostics, Is.Empty);
        });
    }

    /// <summary>
    /// A projection of nothing but values that are not the row's still declines.
    /// </summary>
    /// <remarks>
    /// Not because the values are a problem — they are not — but because a GraphQL selection set
    /// cannot be empty, and a projection that reads no row names no field. The reason says that
    /// rather than blaming the value it found.
    /// </remarks>
    [Test]
    public void A_projection_that_reads_no_row_at_all_declines()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Country>("countries").Select(c => Labels.Default)),
            says: "its Select names no field of 'Country'",
            at: "c => Labels.Default");
}

/// <summary>What a projection makes up client-side: a type that is not the graph's.</summary>
public class Renamed
{
    public string Title { get; set; } = "";
}

/// <summary>
/// Code of the caller's own, which a projection may call and the compiled shaping copies.
/// </summary>
/// <remarks>
/// Public because a chain is written in a test and compiled again in a snippet, and both have to
/// be able to see what it names.
/// </remarks>
public static class CallersOwn
{
    public static string Joined(this IEnumerable<string> values) => string.Join(", ", values);

    public static int Weigh(this IEnumerable<Country> countries) => countries.Count();

    public static string Describe(this Country country) => country.Name;

    /// <summary>Hands the query back untouched, which is still something the body does to it.</summary>
    public static IQueryable<T> Wrap<T>(IQueryable<T> query) => query;
}

/// <summary>
/// A queried type declared the two ways a generated reader cannot fill.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus model for the same reason <c>Region</c> is: the
/// document tests compare the corpus byte for byte, and a member added there would change what
/// they pin.
/// </remarks>
public class Listing
{
    public string Name { get; set; } = "";

    /// <summary>Many of something, held as anything but the array a reader fills.</summary>
    public System.Collections.Generic.List<Country> Members { get; set; } = [];

    /// <summary>A type with no getter of the reader's and no converter of the model's.</summary>
    public TimeSpan Span { get; set; }

    /// <summary>Many of itself, so a projection has something to flatten.</summary>
    public Listing[] Related { get; set; } = [];

    /// <summary>A list of scalars, which needs no selection set of its own.</summary>
    public string[] Tags { get; set; } = [];
}

/// <summary>
/// A queried type two collections deep, so a projection has something real to flatten.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus for the same reason the rest of these are: the
/// document tests compare the corpus byte for byte.
/// </remarks>
public class Hemisphere
{
    public string Name { get; set; } = "";

    public Continent[] Continents { get; set; } = [];
}

/// <summary>A queried type whose collections are read-only, which is the shape this prefers.</summary>
public class Catalogue
{
    public string Name { get; set; } = "";

    public System.Collections.Generic.IReadOnlyCollection<Country> Entries { get; set; } = [];
}

/// <summary>A queried type holding many of something nothing knows how to build.</summary>
public class Hoard
{
    public string Name { get; set; } = "";

    public Sack Tags { get; set; } = new("");
}

/// <summary>
/// Enumerable, and buildable no way this recognises: no constructor taking a collection, no
/// parameterless one to add to, and nothing saying how a collection expression would make one.
/// </summary>
public sealed class Sack(string only) : System.Collections.Generic.IEnumerable<string>
{
    private readonly string _only = only;

    public System.Collections.Generic.IEnumerator<string> GetEnumerator()
    {
        yield return _only;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Somewhere a projection might read a value that is not the row's.</summary>
public static class Labels
{
    public static string Default { get; } = "none";

    /// <summary>A sequence of the caller's own, which a projection may filter against a row.</summary>
    public static string[] All { get; } = [];

    /// <summary>A lookup of the caller's own, which a projection may index with a row's field.</summary>
    public static System.Collections.Generic.Dictionary<string, string> Map { get; } = [];
}

/// <summary>
/// A queried type holding values their models take whole.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus model for the same reason <c>Listing</c> is: the
/// document tests compare the corpus byte for byte, and a member added there would change what
/// they pin.
/// </remarks>
public class Invoice
{
    public string Number { get; set; } = "";

    /// <summary>A value type whose model converts it — two fields in C#, one on the wire.</summary>
    public Money Total { get; set; }

    /// <summary>The same again as a reference type, which is the shape this was reported as.</summary>
    public Stamp Issued { get; set; } = new();

    /// <summary>A member whose converter its own type does not carry.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(PlaceConverter))]
    public Place Where { get; set; } = new();

    /// <summary>The same type with nothing said about it, which is an object like any other.</summary>
    public Place Origin { get; set; } = new();
}

/// <summary>A type that arrives as one value however many properties it has.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StampConverter))]
public class Stamp
{
    public string Issuer { get; set; } = "";

    public string Serial { get; set; } = "";
}

/// <summary>The same shape with no converter on it, so it stays an object.</summary>
public class Place
{
    public string City { get; set; } = "";

    public string Country { get; set; } = "";
}

/// <summary>A queried type naming a converter nothing can build.</summary>
public class Sealed
{
    public string Label { get; set; } = "";

    public Locked Lock { get; set; } = new();
}

/// <inheritdoc cref="Sealed"/>
[System.Text.Json.Serialization.JsonConverter(typeof(LockedConverter))]
public class Locked
{
    public string Key { get; set; } = "";
}

/// <summary>Reads the whole stamp out of the one string the server sends.</summary>
public sealed class StampConverter : System.Text.Json.Serialization.JsonConverter<Stamp>
{
    public override Stamp Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
    {
        string[] parts = (reader.GetString() ?? "").Split(':');

        return new Stamp { Issuer = parts[0], Serial = parts.Length > 1 ? parts[1] : "" };
    }

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Stamp value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Issuer + ":" + value.Serial);
}

/// <inheritdoc cref="StampConverter"/>
public sealed class PlaceConverter : System.Text.Json.Serialization.JsonConverter<Place>
{
    public override Place Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new() { City = reader.GetString() ?? "" };

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Place value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.City);
}

/// <summary>A converter with no constructor taking nothing, which nothing can ask for.</summary>
public sealed class LockedConverter(string salt) : System.Text.Json.Serialization.JsonConverter<Locked>
{
    private readonly string _salt = salt;

    public override Locked Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new() { Key = _salt + reader.GetString() };

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Locked value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Key);
}
