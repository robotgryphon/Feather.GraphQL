using System.Linq;
using System.Text;

namespace Feather.GraphQL.Linq.Compiler.Tree;

/// <summary>
/// One query, as the second pass standardizes it: what it asks for, with nothing left to look up.
/// </summary>
/// <remarks>
/// <para>
/// The boundary between reading C# and writing a request. Everything here is plain data compared
/// by value — no syntax, no symbols, no semantic model — so the third pass writes the request from
/// this alone, and an incremental generator can tell that a query did not change and skip it.
/// </para>
/// <para>
/// It is the query without its terminal. One method can be run by several — <c>FirstAsync</c>
/// here, <c>CountAsync</c> there — and each asks the server something different, so the
/// terminal is applied where the request is written rather than baked in.
/// </para>
/// <para>
/// Every spelling of the same question becomes one tree. A flag on its own is the comparison
/// with <c>true</c>; several <c>Where</c>s are one conjunction; a <c>const</c> is the value it
/// names. The printer below is that standard form as text, which is what the tests read.
/// </para>
/// </remarks>
/// <param name="RootField">The field on the schema's <c>Query</c> type.</param>
/// <param name="Element">The queried type's own name, which the input type names default from.</param>
/// <param name="ElementType">The queried type as the generated code spells it.</param>
/// <param name="Options">How the field pages, what its inputs are called, and its argument names.</param>
/// <param name="Filter">The conjunction the chain filters by, or null when it does not filter.</param>
/// <param name="Order">The keys it orders by, in the order it applied them.</param>
/// <param name="Page">How much it asks for, and from where.</param>
/// <param name="Rows">What a terminal that reads rows asks for and reads, or why it cannot.</param>
/// <param name="CheapestScalar">The one field an existence check asks for, or null when there is none.</param>
internal sealed record QueryTree(
    string RootField,
    string Element,
    string ElementType,
    QueryOptions Options,
    FilterAnd? Filter,
    EquatableArray<OrderKey> Order,
    Page Page,
    Rows Rows,
    string? CheapestScalar)
{
    public override string ToString() => QueryTreePrinter.Print(this);
}

/// <summary>Everything the chain's options said that changes what is written.</summary>
internal sealed record QueryOptions(
    Paging Paging,
    string? FilterInput,
    string? SortInput,
    bool InlineFilter,
    ArgumentNames Arguments);

/// <summary>What the field's arguments are called, defaulted to HotChocolate's.</summary>
internal sealed record ArgumentNames(
    string Filter = "where",
    string Order = "order",
    string Take = "take",
    string First = "first",
    string Skip = "skip",
    string Last = "last",
    string After = "after",
    string Before = "before");

/// <summary>
/// A filter: the conditions it is a conjunction of, in the order they were written.
/// </summary>
/// <remarks>
/// Always a conjunction, because that is what one filter object is; alternatives are a condition
/// of it, <see cref="FilterList"/>. No two conditions are written as the same member — ones that
/// would be are in an <c>and</c> list at the end. The order is otherwise the source's, and it is
/// load-bearing: it is the order the variables are declared in.
/// </remarks>
internal sealed record FilterAnd(EquatableArray<FilterNode> Terms);

/// <summary>One condition of a filter.</summary>
internal abstract record FilterNode;

/// <summary><c>e.Path op value</c>: a field compared with a value.</summary>
/// <param name="Path">The field, as the schema names each step to it.</param>
/// <param name="Operation">The dialect's name for the comparison: <c>eq</c>, <c>lte</c> and the rest.</param>
/// <param name="Value">What it is compared with.</param>
/// <param name="Enum">How a parameter's enum value is named on the wire, when it is one.</param>
internal sealed record FilterCompare(EquatableArray<string> Path, string Operation, Value Value, EnumNaming? Enum = null) : FilterNode;

/// <summary><c>values.Contains(e.Path)</c>: the field is one of the values.</summary>
/// <param name="Path">The field, as the schema names each step to it.</param>
/// <param name="Values">The parameter holding the values.</param>
/// <param name="Scalar">What the schema calls one value, or null when that would be a guess.</param>
/// <param name="Enum">How each value is named on the wire, when the values are an enum's.</param>
internal sealed record FilterIn(EquatableArray<string> Path, Parameter Values, string? Scalar, EnumNaming? Enum = null) : FilterNode;

/// <summary>
/// How an enum's values are written: each member by the name the schema gives it.
/// </summary>
/// <remarks>
/// Written out by the compiler so the generated code maps a value with a <c>switch</c>, with no
/// reflection at run time. A member that shares its value with an earlier one is left out, since
/// the two cannot be told apart.
/// </remarks>
/// <param name="ClrType">The enum, as the generated code spells it.</param>
/// <param name="Schema">
/// What the schema calls the enum type, for declaring a variable of it: its own name, as
/// HotChocolate names it by default, and as the filter input's name is defaulted from the queried type's.
/// </param>
/// <param name="Nullable">Whether the value written can be null.</param>
/// <param name="Members">Each member and its name on the wire.</param>
internal sealed record EnumNaming(string ClrType, string Schema, bool Nullable, EquatableArray<EnumName> Members);

/// <summary>One enum member and what the schema calls it.</summary>
internal readonly record struct EnumName(string Member, string Wire);

/// <summary><c>e.Path.IsSupersetOf(values)</c>: the field's collection holds every one of the values.</summary>
internal sealed record FilterSuperset(EquatableArray<string> Path, Parameter Values) : FilterNode;

/// <summary>
/// <c>e.Path.Any(x => …)</c>, <c>e.Path.All(x => …)</c> or <c>!e.Path.Any(x => …)</c>: some, every
/// or no element of the field's collection meets a condition.
/// </summary>
/// <param name="Path">The collection field, as the schema names each step to it.</param>
/// <param name="Quantifier">The dialect's name for it: <c>some</c>, <c>all</c> or <c>none</c>.</param>
/// <param name="Element">
/// The condition on one element, its paths relative to the element. An empty path is the element
/// itself, which is how a list of scalars is filtered.
/// </param>
internal sealed record FilterQuantified(EquatableArray<string> Path, string Quantifier, FilterAnd Element) : FilterNode;

/// <summary>
/// <c>a || b</c>, or conditions that cannot share one object: a list of whole filters.
/// </summary>
/// <param name="Combinator">The dialect's name for how they combine: <c>or</c> or <c>and</c>.</param>
/// <param name="Filters">The filters, each on the same type this is a condition of.</param>
internal sealed record FilterList(string Combinator, EquatableArray<FilterAnd> Filters) : FilterNode;

/// <summary>
/// A whole filter the author wrote as GraphQL, for what no predicate can say. Always the only
/// condition of its filter.
/// </summary>
/// <param name="Parts">Its text and the parameters it names, in the order they are written.</param>
internal sealed record FilterRaw(EquatableArray<RawPart> Parts) : FilterNode;

/// <summary>One run of a filter written as GraphQL: text, or a parameter it reads.</summary>
/// <param name="Text">The text, when this is some.</param>
/// <param name="Parameter">The parameter, its scalar the type its variable is declared as.</param>
/// <param name="Each">Whether the parameter is a list, written one element at a time.</param>
/// <param name="Enum">How the parameter's enum values are named on the wire, when it has them.</param>
internal sealed record RawPart(string Text, Parameter? Parameter = null, bool Each = false, EnumNaming? Enum = null);

/// <summary>One ordering key.</summary>
internal sealed record OrderKey(EquatableArray<string> Path, bool Descending);

/// <summary>
/// How much of the field a chain asks for, and from where.
/// </summary>
/// <param name="Take">The page size <c>Take</c> was given, or null when the chain did not take one.</param>
/// <param name="Skip">The offset <c>Skip</c> was given, or null when it did not skip.</param>
/// <param name="After">The <c>[EndCursor]</c> parameter, when the method takes one.</param>
/// <param name="Before">The <c>[StartCursor]</c> parameter, when the method takes one.</param>
internal sealed record Page(Value? Take, Value? Skip, string? After, string? Before)
{
    /// <summary>Whether the method takes both cursors, so the caller decides the direction.</summary>
    public bool BothWays => After is not null && Before is not null;
}

/// <summary>
/// What a terminal that reads rows asks for and reads them with — or why it cannot.
/// </summary>
/// <remarks>
/// Two failures are told apart because they reach different terminals. A selection or a reply
/// that cannot be modelled stops every terminal that reads rows, an existence check included; a
/// projection that cannot be copied stops only the ones that run it, so <c>AnyAsync</c> over the
/// same chain still compiles.
/// </remarks>
/// <param name="Selection">The selection set the rows are asked for with.</param>
/// <param name="Reply">How a reply of rows is read, as the projection wants them.</param>
/// <param name="Direct">How it is read when no projection runs, which is what an existence check reads.</param>
/// <param name="Projection">The projection that runs over the rows, when the chain has one.</param>
/// <param name="ShapedType">What a row is once shaped: the projection's type, or the queried type.</param>
/// <param name="Declined">Why no terminal that reads rows can be compiled.</param>
/// <param name="Unshaped">Why no terminal that runs the projection can be compiled.</param>
/// <param name="Unreadable">Why <paramref name="Reply"/> could not be modelled, when it could not.</param>
/// <param name="UnreadableDirect">Why <paramref name="Direct"/> could not be modelled, when it could not.</param>
internal sealed record Rows(
    string Selection,
    ResponseStructWriter.Model? Reply,
    ResponseStructWriter.Model? Direct,
    Projection? Projection,
    string ShapedType,
    Decline? Declined,
    Decline? Unshaped,
    Decline? Unreadable,
    Decline? UnreadableDirect);

/// <summary>
/// A projection: the caller's own lambda body, written out so it means the same anywhere.
/// </summary>
/// <param name="Parameter">The lambda's parameter, which the body reads the row through.</param>
/// <param name="Body">The body, with every name qualified.</param>
/// <param name="Allocation">How an array of the shaped rows is allocated, sized by <c>source.Length</c>.</param>
internal sealed record Projection(string Parameter, string Body, string Allocation);

/// <summary>The tree as text, in one standard form, so a test reads a case as the tree.</summary>
internal static class QueryTreePrinter
{
    public static string Print(QueryTree tree)
    {
        var text = new StringBuilder(tree.RootField);

        if (tree.Options.Paging != Paging.None)
            text.Append(" (").Append(tree.Options.Paging.ToString().ToLowerInvariant()).Append(')');

        if (tree.Filter is { } filter)
        {
            text.Append("\n  where ");

            for (int i = 0; i < filter.Terms.Count; i++)
            {
                if (i > 0)
                    text.Append(" and ");

                text.Append(Term(filter.Terms[i]));
            }
        }

        if (tree.Order.Count > 0)
        {
            text.Append("\n  order ");

            for (int i = 0; i < tree.Order.Count; i++)
            {
                if (i > 0)
                    text.Append(", ");

                text.Append(string.Join(".", tree.Order[i].Path)).Append(tree.Order[i].Descending ? " desc" : " asc");
            }
        }

        if (tree.Page.Take is { } take)
            text.Append("\n  take ").Append(Of(take));

        if (tree.Page.Skip is { } skip)
            text.Append("\n  skip ").Append(Of(skip));

        if (tree.Page.After is { } after)
            text.Append("\n  after $").Append(after);

        if (tree.Page.Before is { } before)
            text.Append("\n  before $").Append(before);

        text.Append("\n  select ").Append(tree.Rows.Selection);

        if (tree.Rows.Projection is { } projection)
            text.Append("\n  shape ").Append(projection.Parameter).Append(" => ").Append(projection.Body);

        return text.ToString();
    }

    private static string Term(FilterNode node)
        => node switch
        {
            FilterCompare compare => Named(compare.Path) + " " + compare.Operation + " " + Of(compare.Value),
            FilterIn @in => Named(@in.Path) + " in " + Of(@in.Values),
            FilterSuperset superset => string.Join(".", superset.Path) + " has all " + Of(superset.Values),
            FilterQuantified quantified => string.Join(".", quantified.Path) + " " + quantified.Quantifier + " ("
                + string.Join(" and ", quantified.Element.Terms.Select(Term)) + ")",
            FilterList list => "(" + string.Join(" " + list.Combinator + " ", list.Filters.Select(Alternative)) + ")",
            FilterRaw raw => string.Concat(raw.Parts.Select(p => p.Parameter is { } read ? "$" + read.Name : p.Text)),
            _ => node.ToString()
        };

    /// <summary>One filter of a list, in parentheses when it is more than one condition.</summary>
    private static string Alternative(FilterAnd filter)
        => filter.Terms.Count == 1
            ? Term(filter.Terms[0])
            : "(" + string.Join(" and ", filter.Terms.Select(Term)) + ")";

    /// <summary>A path as the tree prints it; the element itself, inside a quantifier, is <c>it</c>.</summary>
    private static string Named(EquatableArray<string> path)
        => path.Count == 0 ? "it" : string.Join(".", path);

    private static string Of(Value value)
        => value switch
        {
            Constant constant => constant.Literal,
            Parameter parameter => "$" + parameter.Name,
            _ => value.ToString()
        };
}
