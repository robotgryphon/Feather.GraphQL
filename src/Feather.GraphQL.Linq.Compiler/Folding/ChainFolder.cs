using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Folding;

/// <summary>
/// A chain whose every value has been resolved: the first pass's output.
/// </summary>
/// <remarks>
/// The chain's structure is still the reader's — the predicates and the projection are still
/// lambdas — but nothing downstream has to decide what a value is any more. Each one was folded
/// here, once: a constant into the literal it is, a parameter into the variable it will be. A
/// value that is neither has no entry, and whatever wanted it declines.
/// </remarks>
internal sealed class FoldedChain(
    ChainFacts facts,
    ChainLayers layers,
    Page page,
    IReadOnlyDictionary<SyntaxNode, Value> values)
{
    /// <summary>The chain as the reader read it.</summary>
    public ChainFacts Facts { get; } = facts;

    /// <summary>The method the chain is the body of, whose parameters are its variables.</summary>
    public IMethodSymbol Method => Layers.Outermost.Method;

    /// <summary>The methods the chain was written across, when it builds on another query method.</summary>
    public ChainLayers Layers { get; } = layers;

    /// <summary>The semantic model a node of the chain is read with: the one of the file it was written in.</summary>
    public SemanticModel ModelFor(SyntaxNode node) => Layers.ModelFor(node);

    /// <summary>The page, its size and offset folded and its cursors read off the method.</summary>
    public Page Page { get; } = page;

    /// <summary>What an expression inside a predicate folded to, or null when it is not a value.</summary>
    public Value? ValueOf(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;

        return values.TryGetValue(expression, out var value) ? value : null;
    }
}

/// <summary>
/// The first pass: resolves and inlines every value a chain reads.
/// </summary>
/// <remarks>
/// <para>
/// The one place a value is classified. It used to be decided wherever one was needed — a
/// filter's callback, the page writer, the generator's own binding — which is three rules that
/// had to agree. Now it is one: a value the compiler knows is a <see cref="Constant"/>, spelled
/// once as a GraphQL literal and once as JSON; a parameter of the method is a
/// <see cref="Parameter"/>; and anything else is not a value.
/// </para>
/// <para>
/// The cursors are read here too, off the method's <c>[EndCursor]</c> and <c>[StartCursor]</c>
/// parameters, because a cursor is a value the caller passes like any other.
/// </para>
/// </remarks>
internal static class ChainFolder
{
    private const string EndCursor = "Feather.GraphQL.EndCursorAttribute";
    private const string StartCursor = "Feather.GraphQL.StartCursorAttribute";

    /// <summary>Folds the chain, or says why it cannot be.</summary>
    public static FoldedChain? Fold(
        ChainFacts facts,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token,
        out Decline? declined)
        => Fold(facts, ChainLayers.Single(method, model.SyntaxTree.GetRoot(token), model), token, out declined);

    /// <summary>Folds a chain written across one or more methods, or says why it cannot be.</summary>
    public static FoldedChain? Fold(
        ChainFacts facts,
        ChainLayers layers,
        CancellationToken token,
        out Decline? declined)
    {
        declined = null;
        var method = layers.Outermost.Method;

        if (Cursors(method, facts.Paging, out string? after, out string? before) is { } cursorProblem)
        {
            declined = new Decline(cursorProblem, null);
            return null;
        }

        Value? take = null, skip = null;

        if (Inherited(layers, after, before) is { } cursorLost)
        {
            declined = new Decline(cursorLost, null);
            return null;
        }

        if (facts.HasTake && (take = Fold(facts.TakeValue, layers, token)) is null)
        {
            declined = new Decline("its page size is not a parameter or a constant", null);
            return null;
        }

        if (facts.HasSkip && (skip = Fold(facts.SkipValue, layers, token)) is null)
        {
            declined = new Decline("its page size is not a parameter or a constant", null);
            return null;
        }

        // Every value a predicate could compare with, folded once. Which of them is a value is a
        // question for the next pass; this one only says what each would be.
        var values = new Dictionary<SyntaxNode, Value>();

        foreach (var predicate in facts.Predicates)
        {
            foreach (var expression in predicate.Body.DescendantNodesAndSelf().OfType<ExpressionSyntax>())
            {
                if (Fold(expression, layers, token) is { } value)
                    values[expression] = value;
            }
        }

        return new FoldedChain(facts, layers, new Page(take, skip, after, before), values);
    }

    /// <summary>
    /// What one expression is as a value, read in whichever method of the chain wrote it.
    /// </summary>
    /// <remarks>
    /// A parameter of a method the chain builds on is whatever its caller handed it, which was
    /// folded when that call was read — so a base's <c>author</c> is the compiled method's
    /// <c>$author</c>, or the constant it was called with.
    /// </remarks>
    public static Value? Fold(ExpressionSyntax? expression, ChainLayers layers, CancellationToken token)
    {
        if (expression is null)
            return null;

        var layer = layers.Of(expression);

        if (layer.Capture is { } capture)
            return Known(layer.Model.GetConstantValue(expression, token)) ?? capture(expression);

        if (layer.Arguments is not { } arguments)
            return Fold(expression, layer.Method, layer.Model, token);

        if (Known(layer.Model.GetConstantValue(expression, token)) is { } constant)
            return constant;

        return expression is IdentifierNameSyntax identifier
            && layer.Model.GetSymbolInfo(identifier, token).Symbol is IParameterSymbol parameter
            && arguments.TryGetValue(parameter, out var handed)
            ? handed
            : null;
    }

    /// <summary>
    /// Why a cursor a base method reads would be lost, or null when none would be.
    /// </summary>
    /// <remarks>
    /// The page is turned by the compiled method's own <c>[EndCursor]</c> and <c>[StartCursor]</c>
    /// parameters. A base that takes one has to be handed that parameter, or the cursor it was
    /// written to continue from is not the one the request carries.
    /// </remarks>
    private static string? Inherited(ChainLayers layers, string? after, string? before)
    {
        foreach (var layer in layers.All.Skip(1))
        {
            foreach (var parameter in layer.Method.Parameters)
            {
                bool end = HasAttribute(parameter, EndCursor);

                if (!end && !HasAttribute(parameter, StartCursor))
                    continue;

                string? own = end ? after : before;

                if (own is null
                    || layer.Arguments?.TryGetValue(parameter, out var handed) != true
                    || handed is not Parameter forwarded
                    || forwarded.Name != own)
                {
                    return "'" + layer.Method.Name + "' takes its " + (end ? "[EndCursor]" : "[StartCursor]")
                        + " as '" + parameter.Name + "', so a method building on it has to take one too and "
                        + "pass it on";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// What one expression is as a value: a constant, a parameter of the method, or nothing.
    /// </summary>
    public static Value? Fold(ExpressionSyntax? expression, IMethodSymbol method, SemanticModel model, CancellationToken token)
    {
        if (expression is null)
            return null;

        if (Known(model.GetConstantValue(expression, token)) is { } constant)
            return constant;

        if (expression is IdentifierNameSyntax identifier
            && model.GetSymbolInfo(identifier, token).Symbol is IParameterSymbol parameter
            && method.Parameters.Any(p => SymbolEqualityComparer.Default.Equals(p, parameter)))
        {
            return new Parameter(
                parameter.Name,
                parameter.Type.ToDisplayString(_signature),
                GraphQLTypeFacts.ScalarName(parameter.Type));
        }

        return null;
    }

    /// <summary>
    /// A constant as the query writes it, or null when it has to stay a variable.
    /// </summary>
    /// <remarks>
    /// Strings, booleans, numbers and null: the values whose spelling in a document is not in
    /// doubt. A <c>char</c> is not one, since whether a schema calls it a one-letter string or a
    /// number is its choice to make, and neither is a floating-point value no literal can spell —
    /// infinity, or not a number.
    /// </remarks>
    public static Constant? Known(Optional<object?> constant)
    {
        if (!constant.HasValue)
            return null;

        string? text = constant.Value switch
        {
            null => "null",
            string value => Quoted(value),
            bool value => value ? "true" : "false",
            int or long or short or sbyte or byte or ushort or uint or ulong
                => Convert.ToString(constant.Value, CultureInfo.InvariantCulture),
            double value when !double.IsNaN(value) && !double.IsInfinity(value)
                => value.ToString("R", CultureInfo.InvariantCulture),
            float value when !float.IsNaN(value) && !float.IsInfinity(value)
                => value.ToString("R", CultureInfo.InvariantCulture),
            decimal value => value.ToString(CultureInfo.InvariantCulture),
            _ => null
        };

        // The same text serves both: a GraphQL string escapes as JSON does, and the other values
        // are spelled alike in each.
        return text is null
            ? null
            : new Constant(text, text, constant.Value is int number ? number : null);
    }

    /// <summary>A flag's value, as the comparison it stands for compares with.</summary>
    public static Constant Flag(bool value) => Known(new Optional<object?>(value))!;

    private static string Quoted(string value)
    {
        var builder = new StringBuilder("\"");
        BodyPlan.Json(builder, value);

        return builder.Append('"').ToString();
    }

    /// <summary>
    /// The method's <c>[EndCursor]</c> and <c>[StartCursor]</c> parameters, returning why they
    /// cannot be used, or null when they can (or there are none).
    /// </summary>
    /// <remarks>
    /// A cursor is the caller's to pass, so it can only be a parameter — and only a string one, on
    /// a cursor-paged query, at most one of each.
    /// </remarks>
    private static string? Cursors(IMethodSymbol method, Paging paging, out string? after, out string? before)
    {
        after = null;
        before = null;

        foreach (var parameter in method.Parameters)
        {
            bool end = HasAttribute(parameter, EndCursor);
            bool start = HasAttribute(parameter, StartCursor);

            if (!end && !start)
                continue;

            if (end && start)
                return "'" + parameter.Name + "' is marked as both the [StartCursor] and the [EndCursor]";

            if (parameter.Type.SpecialType != SpecialType.System_String)
                return "its cursor parameter '" + parameter.Name + "' is not a string";

            if (paging != Paging.Cursor)
                return "[StartCursor] and [EndCursor] need cursor paging — set o => o.Paging = PagingKind.Cursor";

            if (end)
            {
                if (after is not null)
                    return "more than one parameter is marked [EndCursor]";

                after = parameter.Name;
            }
            else
            {
                if (before is not null)
                    return "more than one parameter is marked [StartCursor]";

                before = parameter.Name;
            }
        }

        return null;
    }

    private static bool HasAttribute(IParameterSymbol parameter, string name)
        => parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);

    private static readonly SymbolDisplayFormat _signature =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
