using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Scenarios;

/// <summary>
/// Finding books: the filters a catalogue search is made of.
/// </summary>
/// <remarks>
/// Each case is a search a store's site would run, asserted three ways — the document the server
/// reads, the variables it is handed, and what comes back once a reply is read. The values are the
/// caller's and travel as variables; everything else about the search was written when it compiled.
/// </remarks>
[TestFixture]
public class SearchingTests
{
    private const string Fields = "isbn title price pages inPrint published genre tags";

    /// <summary>A shopper looks for a title they can afford: two comparisons, two variables.</summary>
    [Test]
    public void A_search_by_title_under_a_price()
    {
        string title = "Dune";
        decimal budget = 20m;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Title == title && b.Price <= budget))
            .Variable(title)
            .Variable(budget)
            .Replies("""{"data":{"books":[{"isbn":"978-0441013593","title":"Dune","price":9.99,"pages":688,"inPrint":true,"published":"1965-08-01T00:00:00","genre":"sf","tags":["classic"]}]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($title: String, $budget: Decimal) { books(where: { title: { eq: $title }, price: { lte: $budget } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"title":"Dune","budget":20}"""));

            var book = ((Book[])query.Result!).Single();
            Assert.That(book.Price, Is.EqualTo(9.99m));
            Assert.That(book.Published, Is.EqualTo(new DateTime(1965, 8, 1)));
            Assert.That(book.Tags, Is.EqualTo(new[] { "classic" }));
        });
    }

    /// <summary>Browsing a shelf: books in any of the genres the shopper ticked.</summary>
    [Test]
    public void A_search_across_several_genres()
    {
        string[] genres = ["sf", "fantasy"];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => genres.Contains(b.Genre)))
            .Variable(genres);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($genres: [String]) { books(where: { genre: { in: $genres } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"genres":["sf","fantasy"]}"""));
        });
    }

    /// <summary>A path through an object member filters on the nested field.</summary>
    [Test]
    public void A_search_by_the_authors_country()
    {
        string country = "UK";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Author.Country == country && b.InPrint))
            .Variable(country);

        Assert.That(query.Document, Is.EqualTo(
            "query($country: String) "
            + "{ books(where: { author: { country: { eq: $country } }, inPrint: { eq: true } }) { " + Fields + " } }"));
    }

    /// <summary>
    /// What is out of print: a flag negated is the comparison with <c>false</c>.
    /// </summary>
    [Test]
    public void A_search_for_what_is_out_of_print()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => !b.InPrint))
            .Replies("""{"data":{"books":[]}}""");

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query { books(where: { inPrint: { eq: false } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.Null);
            Assert.That(query.Result, Is.Empty);
        });
    }

    /// <summary>
    /// A flag on its own and the same flag compared with <c>true</c> are one request: C# lets the
    /// comparison go unsaid, and the document says it anyway.
    /// </summary>
    [Test]
    public void A_bare_flag_sends_what_comparing_it_with_true_sends()
    {
        var bare = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.InPrint));
        var compared = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.InPrint == true));

        Assert.Multiple(() =>
        {
            Assert.That(bare.Body, Is.EqualTo(compared.Body));
            Assert.That(bare.Document, Is.EqualTo(
                "query { books(where: { inPrint: { eq: true } }) { " + Fields + " } }"));
        });
    }

    /// <summary>
    /// Only a flag may be negated. A negated comparison has no single operation to stand for in
    /// the filter dialect, so it is still refused rather than guessed at.
    /// </summary>
    [Test]
    public void A_negated_comparison_is_still_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => !(b.Price > 10m))),
            says: "its predicate is outside the shape the compiler prints");

    /// <summary>
    /// The store's own filter input, where the server's filter is not the book's shape.
    /// </summary>
    [Test]
    public void A_search_written_against_the_stores_own_filter()
    {
        string author = "Frank Herbert";

        // Built only by the compiler: a filter of another shape cannot be built at run time at all.
        var query = CompiledQuery.Unbuilt(() => GraphQLQueryable.For<Book>("books")
                .Where("search", (BookSearch s) => s.AuthorName == author))
            .Variable(author);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($author: String) { books(search: { authorName: { eq: $author } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Frank Herbert"}"""));
        });
    }

    /// <summary>
    /// Where the schema types a field in a way the compiler would guess wrong, the whole filter
    /// goes in one variable of the filter input's type instead.
    /// </summary>
    [Test]
    public void A_search_with_the_filter_kept_in_one_variable()
    {
        string isbn = "978-0441013593";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where(b => b.Isbn == isbn))
            .Variable(isbn);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($where: BookFilterInput) { books(where: $where) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"where":{"isbn":{"eq":"978-0441013593"}}}"""));
        });
    }

    /// <summary>The genre a poetry shelf always shows: a constant goes into the document as itself.</summary>
    /// <remarks>
    /// It is part of what the query asks rather than something a caller passes, so a server
    /// reading the document — to price it, or to log it — sees the whole question. There is
    /// nothing left for run time to write, and the body is one constant the compiler printed.
    /// </remarks>
    [Test]
    public void A_fixed_condition_is_written_into_the_document()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Genre == "poetry"));

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query { books(where: { genre: { eq: \"poetry\" } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.Null);
        });
    }

    /// <summary>
    /// Fixed conditions beside the caller's values: only the caller's are variables, numbered in
    /// the order they are written.
    /// </summary>
    [Test]
    public void Fixed_conditions_beside_the_callers_values()
    {
        string author = "Frank Herbert";
        decimal budget = 20m;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Genre == "sf" && b.Author.Name == author && b.Pages > 300 && b.Price <= budget))
            .Variable(author)
            .Variable(budget);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($author: String, $budget: Decimal) { books(where: { genre: { eq: \"sf\" }, "
                + "author: { name: { eq: $author } }, pages: { gt: 300 }, price: { lte: $budget } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"author":"Frank Herbert","budget":20}"""));
        });
    }

    /// <summary>A named constant is as known as a literal, and is written as its value.</summary>
    [Test]
    public void A_named_constant_is_written_as_its_value()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Price < Bargain && b.Pages >= Long))
            .Declare("private const decimal Bargain = 4.99m;")
            .Declare("private const int Long = 500;");

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { price: { lt: 4.99 }, pages: { gte: 500 } }) { " + Fields + " } }"));
    }

    private const decimal Bargain = 4.99m;
    private const int Long = 500;

    /// <summary>
    /// Every kind of constant a document can spell: text, with what it has to escape, a number of
    /// each sort, a flag, and null.
    /// </summary>
    [Test]
    public void Every_kind_of_constant_is_spelled_as_a_document_spells_it()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Title == "Say \"Hi\"\n" && b.Pages == 12 && b.Price == 1.5m && b.InPrint == false && b.Isbn == null));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { title: { eq: \"Say \\\"Hi\\\"\\n\" }, pages: { eq: 12 }, "
            + "price: { eq: 1.5 }, inPrint: { eq: false }, isbn: { eq: null } }) { " + Fields + " } }"));
    }

    /// <summary>
    /// With the filter kept in one variable, a constant goes into that variable's JSON instead —
    /// still written by the compiler, and still nothing left for run time.
    /// </summary>
    [Test]
    public void A_constant_in_a_filter_kept_in_one_variable_is_part_of_its_json()
    {
        string isbn = "978-0441013593";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where(b => b.Isbn == isbn && b.Genre == "sf"))
            .Variable(isbn);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($where: BookFilterInput) { books(where: $where) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"where":{"isbn":{"eq":"978-0441013593"},"genre":{"eq":"sf"}}}"""));
        });
    }

    /// <summary>
    /// Books someone rated highly: <c>Any</c> with a condition is the collection's <c>some</c>, and
    /// the condition is written as a filter on one review.
    /// </summary>
    [Test]
    public void A_search_for_books_with_a_review_at_or_above_a_rating()
    {
        int rating = 4;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.InPrint && b.Reviews.Any(r => r.Rating >= rating && r.Reviewer != "anonymous")))
            .Variable(rating);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($rating: Int) { books(where: { inPrint: { eq: true }, "
                + "reviews: { some: { rating: { gte: $rating }, reviewer: { neq: \"anonymous\" } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"rating":4}"""));
        });
    }

    /// <summary>Books every reviewer liked: <c>All</c> is the collection's <c>all</c>.</summary>
    [Test]
    public void A_search_for_books_every_reviewer_liked()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Reviews.All(r => r.Rating > 3)));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { reviews: { all: { rating: { gt: 3 } } } }) { " + Fields + " } }"));
    }

    /// <summary>
    /// Books no one panned: a negated <c>Any</c> is the collection's <c>none</c>.
    /// </summary>
    [Test]
    public void A_search_for_books_no_reviewer_panned()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => !b.Reviews.Any(r => r.Rating == 1)));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { reviews: { none: { rating: { eq: 1 } } } }) { " + Fields + " } }"));
    }

    /// <summary>
    /// Over a list of scalars the element is the field, so its comparison sits directly under the
    /// quantifier.
    /// </summary>
    [Test]
    public void A_search_on_a_list_of_tags()
    {
        string tag = "classic";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Tags.Any(t => t == tag) && b.Reviews.All(r => r.Rating >= 3)))
            .Variable(tag);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($tag: String) { books(where: { tags: { some: { eq: $tag } }, "
                + "reviews: { all: { rating: { gte: 3 } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"tag":"classic"}"""));
        });
    }

    /// <summary>A quantifier's condition travels in the filter's JSON like any other.</summary>
    [Test]
    public void A_quantifier_in_a_filter_kept_in_one_variable()
    {
        string reviewer = "Ursula";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where(b => b.Reviews.Any(r => r.Reviewer == reviewer)))
            .Variable(reviewer);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($where: BookFilterInput) { books(where: $where) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"where":{"reviews":{"some":{"reviewer":{"eq":"Ursula"}}}}}"""));
        });
    }

    /// <summary>
    /// Whether a collection has anything in it: <c>Any()</c> without a condition is its <c>any</c>
    /// flag, and negated that flag is false.
    /// </summary>
    [Test]
    public void A_search_for_books_with_and_without_reviews()
    {
        var reviewed = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Reviews.Any()));
        var unreviewed = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => !b.Reviews.Any()));

        Assert.Multiple(() =>
        {
            Assert.That(reviewed.Document, Is.EqualTo(
                "query { books(where: { reviews: { any: true } }) { " + Fields + " } }"));
            Assert.That(unreviewed.Document, Is.EqualTo(
                "query { books(where: { reviews: { any: false } }) { " + Fields + " } }"));
        });
    }

    /// <summary>
    /// Books reviewed by any of the critics a shopper follows: <c>Contains</c> on a property of the
    /// element is an <c>in</c> under the quantifier.
    /// </summary>
    [Test]
    public void A_search_for_books_reviewed_by_any_of_several_critics()
    {
        string[] critics = ["Ursula", "Gene"];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => critics.Contains(r.Reviewer))))
            .Variable(critics);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($critics: [String]) { books(where: { reviews: { some: { reviewer: { in: $critics } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"critics":["Ursula","Gene"]}"""));
        });
    }

    /// <summary>
    /// An enum's values are written by their schema names, in constant case, in a variable of their
    /// own declared as the enum type: the filter's structure stays in the document, where a
    /// server pricing the query can read it.
    /// </summary>
    [Test]
    public void A_search_on_an_enum_with_contains_inside_all()
    {
        ReviewSource[] trusted = [ReviewSource.VerifiedPurchase, ReviewSource.StaffPick];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.All(r => trusted.Contains(r.Source))))
            .Variable(trusted);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($trusted: [ReviewSource]) { books(where: { reviews: { all: { source: { in: $trusted } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"trusted":["VERIFIED_PURCHASE","STAFF_PICK"]}"""));
        });
    }

    /// <summary>Enum and string <c>Contains</c> side by side in one quantifier.</summary>
    [Test]
    public void A_search_on_an_enum_and_a_string_with_contains_inside_any()
    {
        List<ReviewSource> sources = [ReviewSource.Customer];
        List<string> critics = ["Gene"];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => sources.Contains(r.Source) && critics.Contains(r.Reviewer))))
            .Variable(sources)
            .Variable(critics);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($sources: [ReviewSource], $critics: [String]) "
                + "{ books(where: { reviews: { some: { source: { in: $sources }, reviewer: { in: $critics } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"sources":["CUSTOMER"],"critics":["Gene"]}"""));
        });
    }

    /// <summary>
    /// An enum member named in the source is a constant: its schema name, bare, in the document.
    /// </summary>
    [Test]
    public void A_fixed_enum_member_is_written_into_the_document()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Reviews.Any(r => r.Source == ReviewSource.StaffPick)));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { reviews: { some: { source: { eq: STAFF_PICK } } } }) { " + Fields + " } }"));
    }

    /// <summary>An enum the caller passes is written by its schema name too.</summary>
    [Test]
    public void An_enum_parameter_is_written_by_its_schema_name()
    {
        ReviewSource source = ReviewSource.VerifiedPurchase;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => r.Source != source)))
            .Variable(source);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($source: ReviewSource) { books(where: { reviews: { some: { source: { neq: $source } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"source":"VERIFIED_PURCHASE"}"""));
        });
    }

    /// <summary>
    /// Books someone loved that nobody panned: <c>Any</c> and <c>All</c> over the same collection
    /// are two operations of its one object.
    /// </summary>
    [Test]
    public void A_search_with_any_and_all_over_the_same_reviews()
    {
        int rating = 5;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => r.Rating >= rating) && b.Reviews.All(r => r.Rating > 1)))
            .Variable(rating);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($rating: Int) { books(where: { reviews: { some: { rating: { gte: $rating } }, "
                + "all: { rating: { gt: 1 } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"rating":5}"""));
        });
    }

    /// <summary>
    /// The same search split over two <c>Where</c> calls, with a condition between them: every
    /// <c>Where</c> is part of one conjunction, so it prints the same way.
    /// </summary>
    [Test]
    public void A_search_with_any_and_all_over_the_same_reviews_in_two_wheres()
    {
        string critic = "Ursula";
        ReviewSource source = ReviewSource.StaffPick;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any(r => r.Reviewer == critic) && b.InPrint)
                .Where(b => b.Reviews.All(r => r.Source != source)))
            .Variable(critic)
            .Variable(source);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($critic: String, $source: ReviewSource) { books(where: { reviews: { some: { reviewer: { eq: $critic } }, "
                + "all: { source: { neq: $source } } }, inPrint: { eq: true } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"critic":"Ursula","source":"STAFF_PICK"}"""));
        });
    }

    /// <summary>
    /// Every quantifier a collection has at once: reviewed at all, none panned, all from trusted
    /// sources.
    /// </summary>
    [Test]
    public void A_search_with_every_quantifier_over_the_same_reviews()
    {
        ReviewSource[] trusted = [ReviewSource.StaffPick];

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any() && !b.Reviews.Any(r => r.Rating == 1))
                .Where(b => b.Reviews.All(r => trusted.Contains(r.Source))))
            .Variable(trusted);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($trusted: [ReviewSource]) { books(where: { reviews: { any: true, none: { rating: { eq: 1 } }, "
                + "all: { source: { in: $trusted } } } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"trusted":["STAFF_PICK"]}"""));
        });
    }

    /// <summary>
    /// Reviewed at all, and every review a good one: <c>Any()</c> is the collection's <c>any</c>
    /// flag beside its <c>all</c>.
    /// </summary>
    [Test]
    public void A_search_with_any_and_a_conditional_all_over_the_same_reviews()
    {
        int rating = 3;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Reviews.Any() && b.Reviews.All(r => r.Rating >= rating)))
            .Variable(rating);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($rating: Int) { books(where: { reviews: { any: true, all: { rating: { gte: $rating } } } }) { "
                + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"rating":3}"""));
        });
    }

    /// <summary>Over a list of scalars, too: some tag is the one asked for, and every tag is short.</summary>
    [Test]
    public void A_search_with_any_and_all_over_the_same_tags()
    {
        string tag = "classic";
        string last = "m";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Tags.Any(t => t == tag))
                .Where(b => b.Tags.All(t => t != last)))
            .Variable(tag)
            .Variable(last);

        Assert.That(query.Document, Is.EqualTo(
            "query($tag: String, $last: String) { books(where: { tags: { some: { eq: $tag }, all: { neq: $last } } }) { "
            + Fields + " } }"));
    }

    /// <summary>The combined quantifiers travel in the filter's JSON the same way.</summary>
    [Test]
    public void Any_and_all_over_the_same_reviews_in_a_filter_kept_in_one_variable()
    {
        string critic = "Ursula";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books", o => o.InlineFilter = false)
                .Where(b => b.Reviews.Any(r => r.Reviewer == critic) && b.Reviews.All(r => r.Rating >= 3)))
            .Variable(critic);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($where: BookFilterInput) { books(where: $where) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo(
                """{"where":{"reviews":{"some":{"reviewer":{"eq":"Ursula"}},"all":{"rating":{"gte":3}}}}}"""));
        });
    }

    /// <summary>
    /// A price range, with another condition written between its ends: both ends share the field's
    /// object, and the variables are numbered in the order the filter is written.
    /// </summary>
    [Test]
    public void A_search_within_a_price_range()
    {
        decimal low = 5m;
        string title = "Dune";
        decimal high = 20m;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Price >= low && b.Title == title && b.Price <= high))
            .Variable(low)
            .Variable(title)
            .Variable(high);

        Assert.Multiple(() =>
        {
            Assert.That(query.Document, Is.EqualTo(
                "query($low: Decimal, $high: Decimal, $title: String) { books(where: { price: { gte: $low, lte: $high }, "
                + "title: { eq: $title } }) { " + Fields + " } }"));
            Assert.That(query.Variables, Is.EqualTo("""{"low":5,"high":20,"title":"Dune"}"""));
        });
    }

    /// <summary>
    /// Two <c>Any</c> over one collection are two separate elements, so the second goes in an
    /// <c>and:</c> list rather than being merged into the first.
    /// </summary>
    [Test]
    public void Two_anys_over_the_same_reviews_are_an_and_list()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Reviews.Any(r => r.Rating == 5))
            .Where(b => b.Reviews.Any(r => r.Reviewer == "Ursula")));

        Assert.That(query.Document, Is.EqualTo(
            "query { books(where: { reviews: { some: { rating: { eq: 5 } } }, "
            + "and: [{ reviews: { some: { reviewer: { eq: \"Ursula\" } } } }] }) { " + Fields + " } }"));
    }

    /// <summary>
    /// A negated <c>All</c> has no operation of its own in the dialect, so it is refused.
    /// </summary>
    [Test]
    public void A_negated_all_is_refused()
        => CompiledQueryAssert.Declines(
            new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => !b.Reviews.All(r => r.Rating > 3))),
            says: "its predicate is outside the shape the compiler prints");

    /// <summary>A server that answers with errors fails the call rather than returning nothing.</summary>
    [Test]
    public void A_search_the_server_rejects_fails()
    {
        string title = "Dune";

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Title == title))
            .Variable(title)
            .Replies("""{"errors":[{"message":"books is not a field"}],"data":null}""");

        Assert.That(query.Failure, Is.InstanceOf<InvalidOperationException>()
            .With.Message.EqualTo("The reply carried errors."));
    }
}
