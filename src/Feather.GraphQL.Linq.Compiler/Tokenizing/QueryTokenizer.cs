using System.Collections.Generic;
using System.Linq;
using System.Text;
using Feather.GraphQL.Linq.Compiler.Folding;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tokenizing;

/// <summary>
/// The second pass: turns a folded chain into its standard tree.
/// </summary>
/// <remarks>
/// <para>
/// The last code that reads C#. What comes out is <see cref="QueryTree"/> — plain data, compared
/// by value — and everything the third pass needs is in it: the filter as conditions on field
/// paths, the ordering as keys, the page, and what reading rows takes, from the selection set to
/// the reply's reader model and the projection's own C#.
/// </para>
/// <para>
/// The projection is walked once here, where it used to be walked twice for every terminal the
/// generator wrote a variant for. A terminal-independent tree is what makes that possible.
/// </para>
/// </remarks>
internal static class QueryTokenizer
{
    /// <summary>The tree, or null with the reason the chain cannot be written as one.</summary>
    /// <param name="chain">The first pass's output.</param>
    /// <param name="name">The method's name, which the reply's generated types are named after.</param>
    /// <param name="model">The semantic model the chain was written in.</param>
    /// <param name="token">Cancels the analysis.</param>
    /// <param name="declined">Why the chain cannot be written as a tree, when it cannot.</param>
    public static QueryTree? Tokenize(
        FoldedChain chain,
        string name,
        SemanticModel model,
        CancellationToken token,
        out Decline? declined)
    {
        declined = null;
        var facts = chain.Facts;

        FilterAnd? filter = null;

        if (facts.HasFilter)
        {
            if (facts.HasOpaquePredicate)
            {
                declined = new Decline("its filter is not a predicate written at the call", null);
                return null;
            }

            if (facts.RawFilter is { } raw)
            {
                // Terminals that take a predicate add to the filter without being a Where.
                if (facts.Predicates.Count > 0)
                {
                    declined = new Decline("its filter is written as a string, and a predicate cannot add to it", null);
                    return null;
                }

                filter = RawFilterTokenizer.Tokenize(raw, chain.Layers.Of(raw), token, out declined);

                if (filter is null)
                    return null;
            }
            else
            {
                filter = FilterTokenizer.Tokenize(chain, model, token);
            }

            if (filter is null)
            {
                declined = new Decline("its predicate is outside the shape the compiler prints", null);
                return null;
            }
        }

        var order = new List<OrderKey>();

        foreach (var (key, descending) in facts.Ordering)
        {
            // A key may have been written in a method this one builds on, in a file of its own.
            model = chain.ModelFor(key);

            if (model.GetSymbolInfo(key, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } lambda
                || key.Body is not ExpressionSyntax body
                || PathResolver.Resolve(body, lambda.Parameters[0], model, token) is not { } path)
            {
                declined = new Decline("its ordering keys are not members of the element", null);
                return null;
            }

            order.Add(new OrderKey(path, descending));
        }

        // The writer would decline this too, but its reason is the one an author needs: a
        // cursor-paged field takes first/after, and there is no offset to put a Skip into.
        if (facts.HasSkip && facts.Paging == Paging.Cursor)
        {
            declined = new Decline(
                "Skip is not available under cursor paging, which has no offset — use PagingKind.Offset", null);
            return null;
        }

        return new QueryTree(
            facts.RootField,
            facts.ElementType.Name,
            facts.ElementType.ToDisplayString(_signature),
            new QueryOptions(
                facts.Paging,
                facts.FilterInput,
                facts.SortInput,
                facts.InlineFilter,
                new ArgumentNames(
                    facts.FilterArgument, facts.OrderArgument, facts.TakeArgument, facts.FirstArgument,
                    facts.SkipArgument, facts.LastArgument, facts.AfterArgument, facts.BeforeArgument)),
            filter,
            EquatableArray.From(order),
            chain.Page,
            Rows(chain, name, model, token),
            CheapestScalar(facts.ElementType));
    }

    /// <summary>
    /// What reading rows takes: the selection, the reply's readers, the projection.
    /// </summary>
    /// <remarks>
    /// Rows are always read as the queried type, and a projection runs over them afterwards — never
    /// by reading the reply into the projected type, which would make a renamed or nested member
    /// read as null instead of failing. A chain that projects needs the payload mirrored, because
    /// the projection is written against those fields; one that does not is asking for the queried
    /// type, so its rows are built as they are read.
    /// </remarks>
    private static Rows Rows(FoldedChain chain, string name, SemanticModel model, CancellationToken token)
    {
        var facts = chain.Facts;
        var element = facts.ElementType;

        Projection? projection = null;
        Decline? unshaped = null;
        string shapedType = element.ToDisplayString(_signature);

        // The projection is read where it was written, which may be a method this one builds on.
        if (facts.Projection is { } written)
            model = chain.ModelFor(written);

        if (facts.Projection is { } lambda)
        {
            var layer = chain.Layers.Of(lambda);
            var shaping = ProjectionCopier.Shaper(lambda, layer.Method, model, token, out var refused);
            var lost = shaping is null ? null : Unforwarded(lambda, layer, model, token);

            if (shaping is { } shaped && lost is null)
            {
                projection = new Projection(
                    shaped.Parameter, shaped.Body, ProjectionCopier.Allocation(shaped.Type, "source.Length"));
                shapedType = shaped.Type.ToDisplayString(_signature);
            }
            else if (lost is not null)
            {
                unshaped = lost;
            }
            else
            {
                unshaped = Decline.From(refused,
                    "its Select reads something the replacement cannot — a member private to the "
                    + "declaring type, or the row itself where the queried type is wanted");
            }
        }

        // Two failures, and not the same fault: a selection set that could not be derived is about
        // the projection, and a reply that could not be modelled is about the types the fields it
        // named are declared as.
        var selection = SelectionSetWriter.Build(element, facts.Projection, model, token, out var untraceable);

        if (selection is null)
        {
            return new Rows("", null, null, projection, shapedType,
                Decline.From(untraceable, "its Select could not be traced to the fields it asks for"),
                unshaped, null, null);
        }

        var printed = new StringBuilder();
        SelectionSetWriter.Print(printed, selection);

        const string unreadable = "its reply could not be modelled — a field the element does not have, or a "
            + "type with no certain read";

        var direct = ResponseStructWriter.Describe(name, element, selection, direct: true, out var directRefusal);

        Refusal? replyRefusal = directRefusal;

        var reply = facts.Projection is null
            ? direct
            : ResponseStructWriter.Describe(name, element, selection, direct: false, out replyRefusal);

        return new Rows(
            printed.ToString(),
            reply,
            direct,
            projection,
            shapedType,
            null,
            unshaped,
            reply is null ? Decline.From(replyRefusal, unreadable) : null,
            direct is null ? Decline.From(directRefusal, unreadable) : null);
    }

    /// <summary>
    /// Why a projection written in a method this one builds on cannot be copied, or null when it can.
    /// </summary>
    /// <remarks>
    /// The projection is copied as it was written, naming the parameters of the method it was
    /// written in, and the replacement declares the compiled method's. So each one it reads has to
    /// be handed on as the compiled method's parameter of the same name — anything else would be a
    /// name with nothing behind it in the copy.
    /// </remarks>
    private static Decline? Unforwarded(
        LambdaExpressionSyntax projection, ChainLayer layer, SemanticModel model, CancellationToken token)
    {
        if (layer.Arguments is not { } arguments)
            return null;

        foreach (var identifier in projection.Body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (model.GetSymbolInfo(identifier, token).Symbol is not IParameterSymbol parameter
                || !arguments.TryGetValue(parameter, out var handed))
                continue;

            if (handed is Parameter forwarded && forwarded.Name == parameter.Name)
                continue;

            return new Decline(
                "the Select in '" + layer.Method.Name + "' reads its parameter '" + parameter.Name
                + "', and the projection is copied as written — pass it on as a parameter of the same name",
                LocationInfo.From(identifier.GetLocation()));
        }

        return null;
    }

    /// <summary>
    /// A selection set cannot be empty, so an existence check still names one field — the first
    /// scalar, since <c>Any()</c> throws the value away.
    /// </summary>
    private static string? CheapestScalar(ITypeSymbol element)
    {
        foreach (var property in GraphQLTypeFacts.Fields(element))
        {
            if (GraphQLTypeFacts.IsScalar(property.Type))
                return GraphQLTypeFacts.FieldName(property);
        }

        return null;
    }

    private static readonly SymbolDisplayFormat _signature =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
