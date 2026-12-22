using System.Collections.Generic;
using System.Text;
using Feather.GraphQL.Linq.Compiler.Tree;

namespace Feather.GraphQL.Linq.Compiler.Emission;

/// <summary>One value the filter waits for, and how it is written.</summary>
/// <param name="Binding">The parameter the value is read from where the call is.</param>
/// <param name="Name">The parameter itself, which the value's variable is named after.</param>
/// <param name="Scalar">
/// What the value is called in the schema, for declaring a variable of its own; null when that
/// would be guessing.
/// </param>
/// <param name="Each">
/// Set when the value is a sequence written one element at a time, each wrapped in a filter of
/// its own; null for a value written whole.
/// </param>
internal sealed record FilterHole(string Binding, string Name, string? Scalar = null, FilterRepeat? Each = null);

/// <summary>A sequence whose elements are each written inside a wrapper, as a JSON array.</summary>
/// <param name="Prefix">The JSON before each element.</param>
/// <param name="Suffix">The JSON after each element.</param>
/// <param name="OfFilters">
/// Whether the elements are whole filters (an <c>and:</c> list, declared as the filter input type's
/// list) rather than scalars (an <c>in:</c> list, declared as a list of the scalar).
/// </param>
/// <param name="Enum">How each element is named on the wire, when the elements are an enum's.</param>
internal sealed record FilterRepeat(string Prefix, string Suffix, bool OfFilters = true, EnumNaming? Enum = null);

/// <summary>One run of a filter: constant text, or the hole a value fills.</summary>
/// <param name="Json">The constant, when this is one.</param>
/// <param name="Hole">Which value goes here, or -1 for a constant.</param>
internal readonly record struct FilterStep(string Json, int Hole);

/// <summary>
/// A filter printed both ways it can be sent, with its values left as holes.
/// </summary>
/// <param name="Steps">The filter as JSON, for a variable of the filter input type.</param>
/// <param name="Literal">
/// The same filter as a GraphQL value, for writing into the document. A hole here stands for a
/// reference to the variable that value was given; the numbering is <paramref name="Steps"/>'s.
/// </param>
/// <param name="Holes">The values to fill, in the order they are written.</param>
/// <param name="Writable">Whether every name in it can be written into a document unquoted.</param>
/// <param name="Raw">Whether the author wrote it as GraphQL, so that it has no form but the literal.</param>
internal sealed record PrintedFilter(
    IReadOnlyList<FilterStep> Steps,
    IReadOnlyList<FilterStep> Literal,
    IReadOnlyList<FilterHole> Holes,
    bool Writable,
    bool Raw = false)
{
    /// <summary>Whether this filter can be written into the document rather than passed whole.</summary>
    /// <remarks>
    /// Every value left to a variable has to be able to name its own type, because a variable says
    /// what it is. One that cannot leaves the whole filter as it was: a partly inlined filter would
    /// need both forms at once. A filter of constants alone has no variables, and is written whole.
    /// </remarks>
    public bool CanInline
    {
        get
        {
            if (Literal.Count == 0 || !Writable)
                return false;

            // A list of filters is declared as the filter input type's list, so it can always name
            // itself; everything else names its scalar.
            foreach (var hole in Holes)
            {
                if (hole.Scalar is null && hole.Each is not { OfFilters: true })
                    return false;
            }

            return true;
        }
    }
}

/// <summary>
/// Prints a filter from the tree, in both of the forms a request can carry it.
/// </summary>
/// <remarks>
/// Both renderings are built in one walk, because they have to describe the same filter and the
/// surest way to keep them agreeing is for the same loop to write both. They differ only in how a
/// name and a value are spelled: JSON quotes its field names, a GraphQL literal does not, and where
/// JSON leaves a hole for the value the literal leaves one for the variable that carries it.
/// Conditions sharing a path prefix are nested under it, as the dialect writes them, and conditions
/// on the very same field are written as the operations of its one object.
/// </remarks>
internal static class FilterPrinter
{
    /// <summary>One condition in the form the printer walks: a path to a leaf, and what goes there.</summary>
    /// <param name="Path">The field, as the schema names each step to it; empty for the element itself.</param>
    /// <param name="Operation">The dialect's name for what is done at the leaf.</param>
    /// <param name="Fixed">The value, when the compiler knows it.</param>
    /// <param name="Hole">Where the value comes from, when it does not.</param>
    /// <param name="Nested">
    /// For a quantifier, the condition on one element, written as the operation's object.
    /// </param>
    /// <param name="Filters">For an <c>and</c> or <c>or</c> list, the filters written in it.</param>
    private sealed record Clause(
        IReadOnlyList<string> Path, string Operation, Constant? Fixed, FilterHole? Hole, List<Clause>? Nested = null,
        List<List<Clause>>? Filters = null);

    public static PrintedFilter Print(FilterAnd filter)
    {
        if (filter.Terms.Count == 1 && filter.Terms[0] is FilterRaw raw)
            return Written(raw);

        var clauses = Clauses(filter);

        var steps = new StepBuilder();
        var literal = new StepBuilder();
        var holes = new List<FilterHole>();
        bool writable = true;

        steps.Const("{");
        literal.Const("{ ");

        Write(steps, literal, clauses, prefix: [], depth: 0, holes, ref writable);

        steps.Const("}");
        literal.Const(" }");

        return new PrintedFilter(steps.Steps, literal.Steps, holes, writable);
    }

    /// <summary>A filter the author wrote: their text, with a hole for each parameter it names.</summary>
    private static PrintedFilter Written(FilterRaw raw)
    {
        var literal = new StepBuilder();
        var holes = new List<FilterHole>();

        foreach (var part in raw.Parts)
        {
            if (part.Parameter is not { } parameter)
            {
                literal.Const(part.Text);
                continue;
            }

            literal.Hole(holes.Count);
            holes.Add(part.Each
                ? new FilterHole(parameter.Name, parameter.Name, parameter.Scalar,
                    new FilterRepeat("", "", OfFilters: false, part.Enum))
                : new FilterHole(
                    part.Enum is { } naming ? EnumSwitch(naming, parameter.Name) : parameter.Name,
                    parameter.Name, parameter.Scalar));
        }

        return new PrintedFilter([], literal.Steps, holes, Writable: true, Raw: true);
    }

    private static List<Clause> Clauses(FilterAnd filter)
    {
        var clauses = new List<Clause>();

        foreach (var term in filter.Terms)
        {
            switch (term)
            {
                case FilterCompare { Value: Constant constant } compare:
                    clauses.Add(new Clause(compare.Path, compare.Operation, constant, null));
                    break;

                case FilterCompare { Value: Parameter parameter } compare:
                    clauses.Add(new Clause(compare.Path, compare.Operation, null, new FilterHole(
                        compare.Enum is { } naming ? EnumSwitch(naming, parameter.Name) : parameter.Name, parameter.Name,
                        parameter.Scalar)));
                    break;

                case FilterIn @in:
                    clauses.Add(new Clause(@in.Path, "in", null,
                        new FilterHole(@in.Values.Name, @in.Values.Name, @in.Scalar, new FilterRepeat("", "", OfFilters: false, @in.Enum))));
                    break;

                // { "and": [{ "tags": { "some": { "eq": <value> } } }, …] }, one per value: the
                // dialect says "some element equals this" one value at a time.
                case FilterSuperset superset:
                {
                    var prefix = new StringBuilder();
                    foreach (string segment in superset.Path)
                    {
                        prefix.Append("{\"");
                        BodyPlan.Json(prefix, segment);
                        prefix.Append("\":");
                    }

                    prefix.Append("{\"some\":{\"eq\":");

                    clauses.Add(new Clause(["and"], "", null, new FilterHole(
                        superset.Values.Name, superset.Values.Name, null, new FilterRepeat(prefix.ToString(), new string('}', superset.Path.Count + 2)))));
                    break;
                }

                // { "reviews": { "some": { "rating": { "gte": 4 } } } }: the element's condition
                // is a filter of its own, written as the quantifier's object.
                case FilterQuantified quantified:
                    clauses.Add(new Clause(quantified.Path, quantified.Quantifier, null, null, Clauses(quantified.Element)));
                    break;

                // { "or": [{ "genre": { "eq": "sf" } }, { "pages": { "lt": 200 } }] }: each is a
                // filter of its own, on the same type as this one.
                case FilterList list:
                {
                    var filters = new List<List<Clause>>();
                    foreach (var each in list.Filters)
                        filters.Add(Clauses(each));

                    clauses.Add(new Clause([list.Combinator], "", null, null, Filters: filters));
                    break;
                }
            }
        }

        return clauses;
    }

    /// <summary>
    /// An enum value as its schema name: a <c>switch</c> over the members, so nothing is looked up
    /// at run time.
    /// </summary>
    /// <remarks>
    /// A value that is no member — a combination of flags, or a number cast to the enum — has no
    /// name in the schema, and throws rather than sends something the server would reject.
    /// </remarks>
    public static string EnumSwitch(EnumNaming naming, string expression)
    {
        var text = new StringBuilder("(").Append(expression).Append(" switch { ");

        if (naming.Nullable)
            text.Append("null => null, ");

        foreach (var member in naming.Members)
        {
            text.Append(naming.ClrType).Append('.').Append(member.Member).Append(" => ");
            Literal(text, member.Wire);
            text.Append(", ");
        }

        text.Append("var __unnamed => throw new global::System.ArgumentOutOfRangeException(");
        Literal(text, expression);
        text.Append(", __unnamed, ");
        Literal(text, "The value has no name in the schema's " + naming.ClrType.Replace("global::", "") + " enum.");
        text.Append(") })");

        return text.ToString();
    }

    /// <summary>A C# string literal.</summary>
    private static void Literal(StringBuilder text, string value)
    {
        text.Append('"');

        foreach (char c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                default:
                    if (c < ' ')
                        text.Append("\\u").Append(((int)c).ToString("x4"));
                    else
                        text.Append(c);
                    break;
            }
        }

        text.Append('"');
    }

    /// <summary>Emits every clause under one prefix, grouping those that descend together.</summary>
    private static void Write(
        StepBuilder steps,
        StepBuilder literal,
        List<Clause> clauses,
        List<string> prefix,
        int depth,
        List<FilterHole> holes,
        ref bool writable)
    {
        var written = new HashSet<string>();
        int members = 0;

        foreach (var clause in clauses)
        {
            // A condition on the element itself, inside a quantifier over a list of scalars: its
            // operation is a member of this level, with nothing to descend through.
            if (clause.Path.Count == depth && depth == 0)
            {
                steps.Separated(members);
                literal.Separated(members, ", ");
                members++;

                if (!GraphQLTypeFacts.IsGraphQLName(clause.Operation))
                    writable = false;

                Operation(steps, literal, clause, holes, ref writable);
                continue;
            }

            if (!StartsWith(clause.Path, prefix) || written.Contains(clause.Path[depth]))
                continue;

            string segment = clause.Path[depth];

            // Bytes carry no commas of their own, so this level separates its members.
            steps.Separated(members);
            literal.Separated(members, ", ");
            members++;
            written.Add(segment);

            steps.Property(segment);
            literal.Name(segment);

            // A name that has to be quoted cannot go in the document, whatever is under it,
            // because the literal would not parse.
            if (!Writable(clause))
                writable = false;

            // A list of filters is the whole of its member: the array in the payload, or the one
            // variable that carries it in the document.
            if (clause.Hole is { Each.OfFilters: true } repeated)
            {
                steps.Hole(holes.Count);
                literal.Hole(holes.Count);
                holes.Add(repeated);

                continue;
            }

            if (clause.Filters is { } filters)
            {
                steps.Const("[");
                literal.Const("[");

                for (int i = 0; i < filters.Count; i++)
                {
                    steps.Separated(i);
                    literal.Separated(i, ", ");

                    steps.Const("{");
                    literal.Const("{ ");

                    Write(steps, literal, filters[i], prefix: [], depth: 0, holes, ref writable);

                    steps.Const("}");
                    literal.Const(" }");
                }

                steps.Const("]");
                literal.Const("]");

                continue;
            }

            if (clause.Path.Count > depth + 1)
            {
                var deeper = new List<string>(prefix) { segment };

                steps.Const("{");
                literal.Const("{ ");

                Write(steps, literal, clauses, deeper, depth + 1, holes, ref writable);

                steps.Const("}");
                literal.Const(" }");

                continue;
            }

            // Every operation on this one field shares its object: `reviews: { some: …, all: … }`.
            steps.Const("{");
            literal.Const("{ ");

            int operations = 0;

            foreach (var sibling in clauses)
            {
                if (!SamePath(sibling.Path, clause.Path))
                    continue;

                if (!Writable(sibling))
                    writable = false;

                steps.Separated(operations);
                literal.Separated(operations, ", ");
                operations++;

                Operation(steps, literal, sibling, holes, ref writable);
            }

            steps.Const("}");
            literal.Const(" }");
        }
    }

    private static bool SamePath(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
            return false;

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i] != right[i])
                return false;
        }

        return true;
    }

    /// <summary>A clause's operation and what it takes: a value, a hole, or a quantifier's filter.</summary>
    private static void Operation(
        StepBuilder steps,
        StepBuilder literal,
        Clause clause,
        List<FilterHole> holes,
        ref bool writable)
    {
        steps.Property(clause.Operation);
        literal.Name(clause.Operation);

        if (clause.Nested is { } nested)
        {
            steps.Const("{");
            literal.Const("{ ");

            Write(steps, literal, nested, prefix: [], depth: 0, holes, ref writable);

            steps.Const("}");
            literal.Const(" }");
        }
        // A value the compiler knows is written as itself; any other is a hole.
        else if (clause.Fixed is { } known)
        {
            steps.Const(known.Json);
            literal.Const(known.Literal);
        }
        else
        {
            steps.Hole(holes.Count);
            literal.Hole(holes.Count);
            holes.Add(clause.Hole!);
        }
    }

    /// <summary>Whether every name this clause writes is one a document can carry unquoted.</summary>
    /// <remarks>
    /// A repeated clause writes only <c>and</c> into the document; the names inside each element
    /// travel in the payload, as JSON, where anything goes. A list's filters are each checked as
    /// they are written.
    /// </remarks>
    private static bool Writable(Clause clause)
    {
        if (clause.Hole is { Each.OfFilters: true } || clause.Filters is not null)
            return true;

        foreach (string segment in clause.Path)
        {
            if (!GraphQLTypeFacts.IsGraphQLName(segment))
                return false;
        }

        return GraphQLTypeFacts.IsGraphQLName(clause.Operation);
    }

    private static bool StartsWith(IReadOnlyList<string> path, List<string> prefix)
    {
        if (path.Count <= prefix.Count)
            return false;

        for (int i = 0; i < prefix.Count; i++)
        {
            if (path[i] != prefix[i])
                return false;
        }

        return true;
    }

    /// <summary>Collects a filter's runs, merging constants as they arrive.</summary>
    private sealed class StepBuilder
    {
        private readonly StringBuilder _constant = new();
        private readonly List<FilterStep> _steps = [];

        public IReadOnlyList<FilterStep> Steps
        {
            get
            {
                Flush();

                return _steps;
            }
        }

        public void Const(string json) => _constant.Append(json);

        public void Separated(int written, string separator = ",")
        {
            if (written > 0)
                _constant.Append(separator);
        }

        public void Property(string name)
        {
            _constant.Append('"');
            BodyPlan.Json(_constant, name);
            _constant.Append("\":");
        }

        /// <summary>A GraphQL field name, which carries no quotes and so escapes nothing.</summary>
        public void Name(string name) => _constant.Append(name).Append(": ");

        public void Hole(int index)
        {
            Flush();
            _steps.Add(new FilterStep("", index));
        }

        private void Flush()
        {
            if (_constant.Length == 0)
                return;

            _steps.Add(new FilterStep(_constant.ToString(), -1));
            _constant.Clear();
        }
    }
}
