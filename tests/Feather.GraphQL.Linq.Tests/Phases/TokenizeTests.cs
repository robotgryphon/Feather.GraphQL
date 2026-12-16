using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Tests.Phases;

/// <summary>
/// The second pass: a folded chain in its standard form, the tree every later step is written from.
/// </summary>
/// <remarks>
/// Asserted through the tree's printed form, so a case reads as the tree. The point of a standard
/// form is that different spellings of one question become one tree — which is what most of these
/// cases pin.
/// </remarks>
[TestFixture]
public class TokenizeTests
{
    /// <summary>A whole query, as the tree says it.</summary>
    [Test]
    public void A_query_reads_as_its_tree()
    {
        string author = "Frank Herbert";
        int size = 20;

        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
                .Where(b => b.Author.Name == author && b.Pages > 300)
                .OrderByDescending(b => b.Published)
                .Select(b => new BookCard(b.Title, b.Author.Name, b.Price))
                .Take(size))
            .Variable(author)
            .Variable(size);

        Assert.That(query.Tree, Is.EqualTo("""
            books
              where author.name eq $author and pages gt 300
              order published desc
              take $size
              select title author { name } price
              shape b => new global::Feather.GraphQL.Tests.Models.Bookstore.BookCard(b.Title, b.Author.Name, b.Price)
            """.Replace("\r\n", "\n")));
    }

    /// <summary>A flag on its own is the comparison it stands for.</summary>
    [Test]
    public void A_flag_and_its_comparison_are_one_tree()
    {
        var bare = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.InPrint));
        var compared = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.InPrint == true));

        Assert.Multiple(() =>
        {
            Assert.That(bare.Tree, Is.EqualTo(compared.Tree));
            Assert.That(bare.Tree, Does.Contain("where inPrint eq true"));
        });
    }

    /// <summary>Several <c>Where</c>s are one conjunction, in the order they were written.</summary>
    [Test]
    public void Several_wheres_are_one_conjunction()
    {
        var split = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf")
            .Where(b => b.Pages > 300));

        var joined = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Genre == "sf" && b.Pages > 300));

        Assert.That(split.Tree, Is.EqualTo(joined.Tree));
    }

    /// <summary>A quantifier's condition is a conjunction of its own, its paths the element's.</summary>
    [Test]
    public void A_quantifier_reads_as_a_condition_on_one_element()
    {
        var query = new CompiledQuery(GraphQLQueryable.For<Book>("books")
            .Where(b => b.Reviews.Any(r => r.Rating >= 4 && r.Reviewer != "anonymous") && b.Tags.All(t => t != "draft")));

        Assert.That(query.Tree, Does.Contain(
            "where reviews some (rating gte 4 and reviewer neq \"anonymous\") and tags all (it neq \"draft\")"));
    }

    /// <summary>A named constant and its value are one tree.</summary>
    [Test]
    public void A_constant_and_its_value_are_one_tree()
    {
        var named = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Pages >= Long))
            .Declare("private const int Long = 500;");

        var written = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Pages >= 500));

        Assert.That(named.Tree, Is.EqualTo(written.Tree));
    }

    private const int Long = 500;

    /// <summary>
    /// The tree is the query without its terminal: a caller's <c>FirstAsync</c> and another's
    /// <c>CountAsync</c> are written from the same one.
    /// </summary>
    [Test]
    public void The_tree_does_not_depend_on_the_terminal()
    {
        var first = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Genre == "sf")).First();
        var count = new CompiledQuery(GraphQLQueryable.For<Book>("books").Where(b => b.Genre == "sf")).Count();

        Assert.That(first.Tree, Is.EqualTo(count.Tree));
    }

    /// <summary>
    /// Two readings of one method are equal trees, by value — which is what lets the generator tell
    /// a method did not change.
    /// </summary>
    [Test]
    public void Two_readings_of_one_method_are_equal_by_value()
    {
        const string members = """
            [GraphQLQuery]
            private static IQueryable<BookCard> Query(string title)
                => GraphQLQueryable.For<Book>("books")
                    .Where(b => b.Title == title && b.InPrint)
                    .OrderBy(b => b.Title)
                    .Select(b => new BookCard(b.Title, b.Author.Name, b.Price));
            """;

        var once = Base.Phases.Of(Base.Phases.Compile(members), "Query").Tree;
        var again = Base.Phases.Of(Base.Phases.Compile(members), "Query").Tree;

        Assert.Multiple(() =>
        {
            Assert.That(once, Is.Not.Null);
            Assert.That(again, Is.EqualTo(once));
            Assert.That(ReferenceEquals(once, again), Is.False);
        });
    }
}
