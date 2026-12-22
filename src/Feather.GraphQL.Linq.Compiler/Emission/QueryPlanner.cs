using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Feather.GraphQL.Linq.Compiler.Tree;

namespace Feather.GraphQL.Linq.Compiler.Emission;

/// <summary>How a reply is read, which its root field's shape decides.</summary>
/// <remarks>
/// A plain field answers with the rows; a paged one wraps them in <c>items</c> or
/// <c>nodes</c>; a count asks the wrapper for <c>totalCount</c> and gets no rows at all.
/// </remarks>
internal enum Reader { Root, Page, Count, CursorPage }

/// <summary>The code that writes one variable's value into the payload.</summary>
internal readonly record struct PayloadPart(string Name, ImmutableArray<FilterStep> Steps);

/// <summary>A value the payload waits for: the C# it is read from, and how it is written.</summary>
internal readonly record struct Hole(string Binding, FilterRepeat? Each);

/// <summary>
/// A query with one terminal applied: the request it posts and how it reads the reply — or why it
/// cannot be written.
/// </summary>
/// <remarks>
/// <c>Read</c> is the reader the reply's shape calls for; <c>Result</c> turns what was read into
/// what the terminal promised. <c>Payload</c> holds one part per variable the document declared,
/// in its numbering, and <c>Holes</c> the values those parts wait for.
/// </remarks>
internal sealed record Variant(
    ResultKind Kind,
    Decline? Declined,
    string Result,
    Reader Read,
    ReplyShape Shape,
    string Document,
    ImmutableArray<PayloadPart> Payload,
    ImmutableArray<Hole> Holes,
    Projection? Projection,
    ResponseStructWriter.Model? Reply);

/// <summary>
/// The third pass's planner: applies a terminal to a query tree and decides everything the request
/// and the read are made of.
/// </summary>
/// <remarks>
/// <para>
/// Pure. It reads the tree and nothing else — no syntax, no symbols — so a variant is a function
/// of the query and the terminal, and is only ever computed for a terminal a caller applied.
/// </para>
/// <para>
/// The terminal decides three things at once: what the server is asked for, what the reply looks
/// like, and what the call returns. <c>FirstAsync</c> is a page of one and <c>SingleAsync</c> a
/// page of two; <c>CountAsync</c> asks the connection and selects no rows; <c>AnyAsync</c> asks
/// for one row's cheapest field. The reductions mirror LINQ's, exception messages included.
/// </para>
/// </remarks>
internal static class QueryPlanner
{
    private const string PageInfo = "pageInfo { startCursor endCursor hasNextPage hasPreviousPage }";

    /// <summary>The variable a document declared, and what it carries.</summary>
    private enum Bound { Filter, FilterValue, Order, Take, Skip, After, Before, TakeForward, TakeBackward }

    private readonly record struct Binding(Bound Kind, string Name, int Hole = -1);

    public static Variant Plan(QueryTree tree, ResultKind kind)
    {
        Variant Declined(string reason, LocationInfo? where = null)
            => new(kind, new Decline(reason, where), "", Reader.Root, ReplyShape.List, "", [], [], null, null);

        Variant Refused(Decline decline) => new(kind, decline, "", Reader.Root, ReplyShape.List, "", [], [], null, null);

        bool count = kind is ResultKind.Count or ResultKind.LongCount;
        var rows = tree.Rows;

        // A count answers from the connection and an existence check from the row count, so
        // neither runs the projection.
        bool shapes = rows.Projection is not null || rows.Unshaped is not null;
        bool runsProjection = shapes && !count && kind != ResultKind.Any;

        if (runsProjection && rows.Unshaped is { } unshaped)
            return Refused(unshaped);

        // `Take(n)` then `FirstAsync()` asks for a page twice, and which size wins is not this
        // pass's to guess.
        if (tree.Page.Take is not null && kind is not (ResultKind.Sequence or ResultKind.Page))
            return Declined("a Take in the chain and a " + kind + " terminal both ask for a page");

        if (kind == ResultKind.Page && tree.Options.Paging != Paging.Cursor)
            return Declined("ToPageAsync reads a cursor page — set o => o.Paging = PagingKind.Cursor");

        string shaped = runsProjection ? rows.ShapedType : tree.ElementType;
        string result = Reduction(tree, kind, shaped, out var reader, out var shape);

        ResponseStructWriter.Model? reply = null;

        if (!count)
        {
            if (rows.Declined is { } untraceable)
                return Refused(untraceable);

            if (kind == ResultKind.Any)
            {
                if (rows.UnreadableDirect is { } unreadable)
                    return Refused(unreadable);

                reply = rows.Direct;
            }
            else
            {
                if (rows.Unreadable is { } unreadable)
                    return Refused(unreadable);

                reply = rows.Reply;
            }
        }

        var printed = tree.Filter is { } filter ? FilterPrinter.Print(filter) : null;
        var bindings = new List<Binding>();

        if (Document(tree, kind, printed, bindings) is not { } document)
            return Declined("its document could not be printed at compile time");

        var payload = ImmutableArray.CreateBuilder<PayloadPart>();
        var holes = ImmutableArray.CreateBuilder<Hole>();

        // The filter's own holes come first, numbered as it printed them.
        if (printed is not null)
        {
            foreach (var hole in printed.Holes)
                holes.Add(new Hole(hole.Binding, hole.Each));
        }

        foreach (var binding in bindings)
        {
            switch (binding.Kind)
            {
                case Bound.Filter:
                    payload.Add(new PayloadPart(binding.Name, [.. printed!.Steps]));
                    continue;

                // The structure went into the document, so this variable is one comparison's value
                // and nothing around it.
                case Bound.FilterValue:
                    payload.Add(new PayloadPart(binding.Name, One(binding.Hole)));
                    continue;

                // An ordering binds no value: which member and which direction are both known, so
                // the whole argument is a constant.
                case Bound.Order:
                    payload.Add(new PayloadPart(binding.Name, [new FilterStep(Sort(tree.Order), -1)]));
                    continue;

                case Bound.After:
                    payload.Add(new PayloadPart(binding.Name, One(holes.Count)));
                    holes.Add(new Hole(tree.Page.After!, null));
                    continue;

                case Bound.Before:
                    payload.Add(new PayloadPart(binding.Name, One(holes.Count)));
                    holes.Add(new Hole(tree.Page.Before!, null));
                    continue;

                // Both are sent; the one for the other direction is null, which the server reads
                // as not given. Backward is "a [StartCursor] was passed".
                case Bound.TakeForward:
                case Bound.TakeBackward:
                {
                    if (tree.Page.Take is not { } take)
                        return Declined("its page size is not a parameter or a constant");

                    string backward = "(" + tree.Page.Before + " is not null)";
                    string sized = "(int?)(" + Csharp(take) + ")";

                    payload.Add(new PayloadPart(binding.Name, One(holes.Count)));
                    holes.Add(new Hole(binding.Kind == Bound.TakeForward
                        ? "(" + backward + " ? null : " + sized + ")"
                        : "(" + backward + " ? " + sized + " : null)", null));
                    continue;
                }

                // A page the document could not write out itself is a value the method was handed.
                case Bound.Take:
                case Bound.Skip:
                {
                    var value = binding.Kind == Bound.Take ? tree.Page.Take : tree.Page.Skip;

                    if (value is null)
                        return Declined("its page size is not a parameter or a constant");

                    payload.Add(new PayloadPart(binding.Name, One(holes.Count)));
                    holes.Add(new Hole(Csharp(value), null));
                    continue;
                }
            }
        }

        return new Variant(kind, null, result, reader, shape, document, payload.ToImmutable(), holes.ToImmutable(),
            runsProjection ? rows.Projection : null, reply);
    }

    /// <summary>
    /// The document a terminal over this tree sends, numbering its variables into
    /// <paramref name="bindings"/> — or null when the terminal cannot be served.
    /// </summary>
    /// <remarks>
    /// The numbering is the payload's order too, and it is fixed: the filter's values, then the
    /// ordering, the page size, the offset, and the cursors.
    /// </remarks>
    private static string? Document(QueryTree tree, ResultKind kind, PrintedFilter? filter, List<Binding> bindings)
    {
        var options = tree.Options;
        var names = options.Arguments;
        var page = tree.Page;

        // What the terminal adds: a page of its own, or a last page, or a connection to ask.
        bool takes = page.Take is not null;
        bool last = false;
        int? resultPage = null;

        switch (kind)
        {
            case ResultKind.First:
            case ResultKind.FirstOrDefault:
            case ResultKind.Any:
                takes = true;
                resultPage = 1;
                break;

            // Two rows: enough to return the one, and enough to prove it was not two.
            case ResultKind.Single:
            case ResultKind.SingleOrDefault:
                takes = true;
                resultPage = 2;
                break;

            case ResultKind.Last:
            case ResultKind.LastOrDefault:
                if (options.Paging != Paging.Cursor)
                    return null;

                takes = false;
                last = true;
                resultPage = 1;
                break;

            case ResultKind.Count:
            case ResultKind.LongCount:
                if (options.Paging == Paging.None || page.Take is not null || page.Skip is not null)
                    return null;
                break;

            // A page is a connection's, with cursors to page on from — so only cursor paging has one.
            case ResultKind.Page:
                if (options.Paging != Paging.Cursor)
                    return null;
                break;
        }

        if (Selection(tree, kind) is not { } selection)
            return null;

        var variables = new List<(string Name, string Type)>();
        var arguments = new List<(string Name, string Value)>();
        var reused = new Dictionary<(string Binding, string Type), string>();

        // A variable is named after what it carries, so the document reads as the method does:
        // the parameter it is handed, or the argument it fills when no parameter stands for it.
        string Declare(string type, Bound bound, int hole = -1)
        {
            // One parameter compared twice is one value, and one variable says so.
            if (bound == Bound.FilterValue && filter!.Holes[hole].Each is null
                && reused.TryGetValue((filter.Holes[hole].Binding, type), out string? same))
                return same;

            string name = Unique(VariableName(Preferred(bound, hole)) ?? VariableName(Fallback(bound)) ?? "value");

            variables.Add((name, type));
            bindings.Add(new Binding(bound, name, hole));

            if (bound == Bound.FilterValue && filter!.Holes[hole].Each is null)
                reused[(filter.Holes[hole].Binding, type)] = name;

            return name;
        }

        string? Preferred(Bound bound, int hole) => bound switch
        {
            Bound.FilterValue => filter!.Holes[hole].Name,
            Bound.Take => (page.Take as Parameter)?.Name,
            Bound.Skip => (page.Skip as Parameter)?.Name,
            Bound.After => page.After,
            Bound.Before => page.Before,
            _ => null
        };

        string Fallback(Bound bound) => bound switch
        {
            Bound.Filter or Bound.FilterValue => names.Filter,
            Bound.Order => names.Order,
            Bound.Take => options.Paging == Paging.Cursor ? names.First : names.Take,
            Bound.Skip => names.Skip,
            Bound.After => names.After,
            Bound.Before => names.Before,
            Bound.TakeForward => names.First,
            _ => names.Last
        };

        // Two values from one name — a parameter read twice in different ways, or a parameter
        // sharing an argument's name — are told apart by a number, from the second on.
        string Unique(string name)
        {
            string candidate = name;

            for (int n = 2; variables.Exists(v => v.Name == candidate); n++)
                candidate = name + n.ToString(CultureInfo.InvariantCulture);

            return candidate;
        }

        void Bind(string argument, string type, Bound bound)
            => arguments.Add((argument, "$" + Declare(type, bound)));

        if (filter is not null)
        {
            // The structure written out, with a variable for each value the caller passes. What a
            // cost analyser sees is then the filter itself rather than an opaque input object.
            string filterInput = options.FilterInput ?? tree.Element + "FilterInput";

            if (filter.Raw || (options.InlineFilter && filter.CanInline))
                arguments.Add((names.Filter, Inline(filter, filterInput, Declare)));
            else
                Bind(names.Filter, filterInput, Bound.Filter);
        }

        if (tree.Order.Count > 0)
            Bind(names.Order, "[" + (options.SortInput ?? tree.Element + "SortInput") + "!]", Bound.Order);

        // A page size the compiler knows is written as the number it is; only one the method was
        // handed is a variable.
        if (takes && page.BothWays)
        {
            // A method taking both cursors decides the direction when it is called, so the size
            // is a variable under both names and the payload sends it under one.
            Bind(names.First, "Int", Bound.TakeForward);
            Bind(names.Last, "Int", Bound.TakeBackward);
        }
        else if (takes)
        {
            // Paging back from a [StartCursor] is `last: n, before: …`; everything else counts forward.
            string argument = options.Paging != Paging.Cursor ? names.Take
                : page.Before is not null ? names.Last
                : names.First;

            // A terminal's page is the compiler's own decision; a Take's is known when it was given
            // a constant.
            if (page.Take is null)
                arguments.Add((argument, (resultPage ?? 1).ToString(CultureInfo.InvariantCulture)));
            else if (page.Take is Constant size)
                arguments.Add((argument, size.Literal));
            else
                Bind(argument, "Int", Bound.Take);
        }

        if (page.Skip is Constant offset)
            arguments.Add((names.Skip, offset.Literal));
        else if (page.Skip is not null)
            Bind(names.Skip, "Int", Bound.Skip);

        // The cursors are the caller's own parameters, null for "from the start".
        if (page.After is not null)
            Bind(names.After, "String", Bound.After);

        if (page.Before is not null)
            Bind(names.Before, "String", Bound.Before);

        // Only a terminal asks for a last page, so it is always the compiler's own number.
        if (last)
            arguments.Add((names.Last, (resultPage ?? 1).ToString(CultureInfo.InvariantCulture)));

        var builder = new StringBuilder("query");

        if (variables.Count > 0)
        {
            builder.Append('(');
            for (int i = 0; i < variables.Count; i++)
            {
                if (i > 0)
                    builder.Append(", ");

                builder.Append('$').Append(variables[i].Name).Append(": ").Append(variables[i].Type);
            }

            builder.Append(')');
        }

        builder.Append(" { ").Append(tree.RootField);

        if (arguments.Count > 0)
        {
            builder.Append('(');
            for (int i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                    builder.Append(", ");

                builder.Append(arguments[i].Name).Append(": ").Append(arguments[i].Value);
            }

            builder.Append(')');
        }

        return builder.Append(" { ").Append(selection).Append(" } }").ToString();
    }

    /// <summary>
    /// A C# name as a GraphQL variable may spell it, or null when nothing of it survives.
    /// </summary>
    /// <remarks>
    /// GraphQL names are ASCII letters, digits and underscores, and do not start with a digit; C#
    /// allows more, and a verbatim <c>@</c> besides. Names starting <c>__</c> are reserved.
    /// </remarks>
    private static string? VariableName(string? name)
    {
        if (name is null)
            return null;

        var builder = new StringBuilder();

        foreach (char c in name)
        {
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_')
                builder.Append(c);
        }

        string spelled = builder.ToString().TrimStart('_');

        if (spelled.Length == 0)
            return null;

        return char.IsDigit(spelled[0]) ? "_" + spelled : spelled;
    }

    /// <summary>What to ask for, wrapped in whatever the server pages with.</summary>
    private static string? Selection(QueryTree tree, ResultKind kind)
    {
        // A count asks the wrapper itself, so it is never wrapped.
        if (kind is ResultKind.Count or ResultKind.LongCount)
            return "totalCount";

        string? inner = kind == ResultKind.Any ? tree.CheapestScalar : tree.Rows.Selection;

        if (string.IsNullOrEmpty(inner))
            return null;

        // A page asks for where it is as well as what is on it.
        if (kind == ResultKind.Page)
            return "nodes { " + inner + " } " + PageInfo;

        return tree.Options.Paging switch
        {
            Paging.Cursor => "nodes { " + inner + " }",
            Paging.Offset => "items { " + inner + " }",
            _ => inner
        };
    }

    /// <summary>The filter as a value in the document, with a variable declared for each of its holes.</summary>
    private static string Inline(PrintedFilter filter, string filterInput, Func<string, Bound, int, string> declare)
    {
        var text = new StringBuilder();

        foreach (var step in filter.Literal)
        {
            if (step.Hole < 0)
            {
                text.Append(step.Json);
                continue;
            }

            // A repeated value is a list of whole filters (the elements of an `and:`), so it is
            // declared as the filter input type's list rather than as a scalar.
            var hole = filter.Holes[step.Hole];
            string type = hole.Each is { OfFilters: true } ? "[" + filterInput + "!]" : hole.Scalar!;

            text.Append('$').Append(declare(type, Bound.FilterValue, step.Hole));
        }

        return text.ToString();
    }

    /// <summary>The sort argument written out whole: one object per key, nested along its path.</summary>
    private static string Sort(EquatableArray<OrderKey> order)
    {
        var json = new StringBuilder("[");

        for (int i = 0; i < order.Count; i++)
        {
            if (i > 0)
                json.Append(',');

            foreach (string segment in order[i].Path)
            {
                json.Append("{\"");
                BodyPlan.Json(json, segment);
                json.Append("\":");
            }

            json.Append(order[i].Descending ? "\"DESC\"" : "\"ASC\"");
            json.Append('}', order[i].Path.Count);
        }

        return json.Append(']').ToString();
    }

    /// <summary>
    /// What reading a reply leaves behind for a terminal, and the expression that turns it into
    /// what the terminal promised.
    /// </summary>
    private static string Reduction(QueryTree tree, ResultKind kind, string shaped, out Reader reader, out ReplyShape shape)
    {
        bool count = kind is ResultKind.Count or ResultKind.LongCount;
        var paging = tree.Options.Paging;

        // A count asks the connection rather than the rows, so none are read.
        reader = count ? Reader.Count
            : kind == ResultKind.Page ? Reader.CursorPage
            : paging == Paging.None ? Reader.Root
            : Reader.Page;

        // The same decision, in the terms the reply's reader is written in.
        shape = count
            ? ReplyShape.Count
            : kind == ResultKind.Page
            ? ReplyShape.CursorPage
            : paging switch
            {
                Paging.Cursor => ReplyShape.Cursor,
                Paging.Offset => ReplyShape.Offset,
                _ => ReplyShape.List
            };

        const string none = "\"The query returned no elements.\"";
        const string several = "\"The query returned more than one element.\"";

        return kind switch
        {
            ResultKind.Count => "(int)total",
            ResultKind.LongCount => "total",
            ResultKind.Any => "rows.Length > 0",
            ResultKind.Sequence => "rows",

            // A page carries the rows as they were shaped, and where they sit in the connection.
            ResultKind.Page => "new global::Feather.GraphQL.GraphQLPage<" + shaped
                + ">(rows, reply.StartCursor, reply.EndCursor, reply.HasNextPage, reply.HasPreviousPage)",

            ResultKind.First => "rows.Length > 0 ? rows[0] "
                + ": throw new global::System.InvalidOperationException(" + none + ")",
            ResultKind.FirstOrDefault => "rows.Length > 0 ? rows[0] : default!",
            ResultKind.Last => "rows.Length > 0 ? rows[rows.Length - 1] "
                + ": throw new global::System.InvalidOperationException(" + none + ")",
            ResultKind.LastOrDefault => "rows.Length > 0 ? rows[rows.Length - 1] : default!",
            ResultKind.Single => "rows.Length == 1 ? rows[0] "
                + ": throw new global::System.InvalidOperationException("
                + "rows.Length == 0 ? " + none + " : " + several + ")",
            _ => "rows.Length == 0 ? default! : rows.Length == 1 ? rows[0] "
                + ": throw new global::System.InvalidOperationException(" + several + ")"
        };
    }

    /// <summary>A value as the generated code reads it: the parameter, or the constant's own spelling.</summary>
    private static string Csharp(Value value)
        => value switch
        {
            Parameter parameter => parameter.Name,
            Constant constant => constant.Json,
            _ => throw new InvalidOperationException("A value is a constant or a parameter.")
        };

    private static ImmutableArray<FilterStep> One(int hole) => [new FilterStep("", hole)];
}
