using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tests.Phases;

/// <summary>
/// The first pass: every value a chain reads, resolved once into a constant or a parameter.
/// </summary>
/// <remarks>
/// What is asserted is the pass's own output — what each value folded to — rather than the
/// document it ends up in. A value that is neither a constant nor a parameter folds to nothing,
/// and the passes after this one decline whatever wanted it.
/// </remarks>
[TestFixture]
public class FoldTests
{
    private const string Query = """
        private const int Long = 500;
        private static string _field = "";

        [GraphQLQuery]
        private static IQueryable<Book> Query(string title, int size)
            => GraphQLQueryable.For<Book>("books")
                .Where(b => b.Genre == "sf" && b.Title == title && b.Pages >= Long && b.Price > 2 * 5
                    && b.Isbn == null && b.Isbn == _field)
                .Take(size);
        """;

    private static Value? Folded(string expression)
    {
        var run = Base.Phases.Of(Base.Phases.Compile(Query), "Query");

        var node = run.Body.DescendantNodes().OfType<ExpressionSyntax>().First(e => e.ToString() == expression);

        return run.Folded!.ValueOf(node);
    }

    [Test]
    public void A_literal_folds_to_itself_spelled_both_ways()
        => Assert.That(Folded("\"sf\""), Is.EqualTo(new Constant("\"sf\"", "\"sf\"")));

    [Test]
    public void A_named_constant_folds_to_its_value()
        => Assert.That(Folded("Long"), Is.EqualTo(new Constant("500", "500", 500)));

    /// <summary>Whatever C# itself folds at compile time, this folds too.</summary>
    [Test]
    public void A_constant_expression_folds_to_its_result()
        => Assert.That(Folded("2 * 5"), Is.EqualTo(new Constant("10", "10", 10)));

    [Test]
    public void Null_folds_to_null()
        => Assert.That(Folded("null"), Is.EqualTo(new Constant("null", "null")));

    [Test]
    public void A_parameter_folds_to_the_variable_it_will_be()
        => Assert.That(Folded("title"), Is.EqualTo(new Parameter("title", "string", "String")));

    /// <summary>A field of the type is neither known nor handed over, so it is no value at all.</summary>
    [Test]
    public void A_field_of_the_type_folds_to_nothing()
        => Assert.That(Folded("_field"), Is.Null);

    [Test]
    public void A_page_size_folds_with_the_rest()
    {
        var run = Base.Phases.Of(Base.Phases.Compile(Query), "Query");

        Assert.That(run.Folded!.Page.Take, Is.EqualTo(new Parameter("size", "int", "Int")));
    }

    /// <summary>A cursor is read off the method's parameters, by the attribute that marks it.</summary>
    [Test]
    public void The_cursors_are_read_off_the_method()
    {
        var run = Base.Phases.Of(Base.Phases.Compile("""
            [GraphQLQuery]
            private static IQueryable<Book> Query([EndCursor] string? after, [StartCursor] string? before)
                => GraphQLQueryable.For<Book>("books", o => o.Paging = PagingKind.Cursor).Take(10);
            """), "Query");

        Assert.That(run.Folded!.Page, Is.EqualTo(new Page(new Constant("10", "10", 10), null, "after", "before")));
    }

    [Test]
    public void A_cursor_without_cursor_paging_is_declined_here()
    {
        var run = Base.Phases.Of(Base.Phases.Compile("""
            [GraphQLQuery]
            private static IQueryable<Book> Query([EndCursor] string? after)
                => GraphQLQueryable.For<Book>("books").Take(10);
            """), "Query");

        Assert.Multiple(() =>
        {
            Assert.That(run.Folded, Is.Null);
            Assert.That(run.Declined!.Reason, Does.Contain("need cursor paging"));
        });
    }

    /// <summary>A chain's facts copy deeply, so two readings of one chain cannot share conditions.</summary>
    [Test]
    public void A_copied_chain_does_not_share_its_conditions()
    {
        var original = new ChainFacts();
        var copy = original.Copy();

        copy.Predicates.Add(null!);
        copy.Ordering.Add((null!, false));

        Assert.Multiple(() =>
        {
            Assert.That(original.Predicates, Is.Empty);
            Assert.That(original.Ordering, Is.Empty);
        });
    }
}
