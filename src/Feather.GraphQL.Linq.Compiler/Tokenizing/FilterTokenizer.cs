using System.Collections.Generic;
using Feather.GraphQL.Linq.Compiler.Folding;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tokenizing;

/// <summary>
/// Turns a chain's predicates into the filter's standard form: one conjunction of conditions.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately narrow. It reads a conjunction of comparisons on member paths — the shape most
/// predicates actually are — plus the three other conditions the dialect can be certain of: a
/// boolean member alone or negated, which stands for its comparison with <c>true</c> or
/// <c>false</c>; <c>values.Contains(e.Field)</c>; and <c>e.Field.IsSupersetOf(values)</c>.
/// Everything else — disjunction, negation of anything but a flag, quantifiers, string operations —
/// is declined rather than guessed at.
/// </para>
/// <para>
/// Every <c>Where</c> the chain applied is part of one conjunction, flattened in the order they
/// were written, because that is the order the variables are numbered in.
/// </para>
/// </remarks>
internal static class FilterTokenizer
{
    /// <summary>The filter, or null when any predicate is outside what this reads.</summary>
    public static FilterAnd? Tokenize(FoldedChain chain, SemanticModel model, CancellationToken token)
    {
        var terms = new List<FilterNode>();

        foreach (var predicate in chain.Facts.Predicates)
        {
            if (predicate.Body is not ExpressionSyntax body
                || model.GetSymbolInfo(predicate, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } lambda)
                return null;

            if (!Collect(body, lambda.Parameters[0], chain, model, token, terms))
                return null;
        }

        if (terms.Count == 0 || Collides(terms))
            return null;

        return new FilterAnd(EquatableArray.From(terms));
    }

    private static bool Collect(
        ExpressionSyntax node,
        IParameterSymbol row,
        FoldedChain chain,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        switch (node)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return Collect(parenthesized.Expression, row, chain, model, token, terms);

            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } and:
                return Collect(and.Left, row, chain, model, token, terms)
                    && Collect(and.Right, row, chain, model, token, terms);

            case BinaryExpressionSyntax binary when Operation(binary.Kind()) is { } operation:
                return Comparison(binary, operation, row, chain, model, token, terms);

            case InvocationExpressionSyntax invocation:
                return Superset(invocation, row, chain, model, token, terms)
                    || In(invocation, row, chain, model, token, terms);

            // `!e.InPrint`: the flag is false.
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                return Flag(not.Operand, false, row, model, token, terms);

            // `e.InPrint`: the flag is true.
            case MemberAccessExpressionSyntax member:
                return Flag(member, true, row, model, token, terms);

            default:
                return false;
        }
    }

    private static bool Comparison(
        BinaryExpressionSyntax binary,
        string operation,
        IParameterSymbol row,
        FoldedChain chain,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        // Only the member-on-the-left orientation; the right side has to be a value, not another
        // member of the element.
        if (PathResolver.Resolve(binary.Left, row, model, token) is not { } path
            || PathResolver.Resolve(binary.Right, row, model, token) is not null)
            return false;

        // A `null` has no type of its own; it takes the one the comparison converts it to.
        var info = model.GetTypeInfo(binary.Right, token);

        if ((info.Type ?? info.ConvertedType) is not { } valueType
            || valueType.TypeKind == TypeKind.Error)
            return false;

        // An enum reaches the wire as its schema name, which is a rule nothing here owns.
        if (GraphQLTypeFacts.UnwrapNullable(valueType).TypeKind == TypeKind.Enum)
            return false;

        if (chain.ValueOf(binary.Right) is not { } value)
            return false;

        // A parameter compared as another type takes the comparison's scalar name.
        if (value is Parameter parameter)
            value = parameter with { Scalar = GraphQLTypeFacts.ScalarName(valueType) };

        terms.Add(new FilterCompare(path, operation, value));

        return true;
    }

    /// <summary>
    /// A boolean member standing on its own as a condition, which says it equals
    /// <paramref name="value"/>.
    /// </summary>
    /// <remarks>
    /// <c>e.InPrint</c> is <c>e.InPrint == true</c> said the way C# says it, and becomes exactly
    /// that comparison. Only a <c>bool</c> qualifies: a <c>bool?</c> is not a condition C# accepts
    /// on its own, and anything wider than a member path is not a flag.
    /// </remarks>
    private static bool Flag(
        ExpressionSyntax operand,
        bool value,
        IParameterSymbol row,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        while (operand is ParenthesizedExpressionSyntax parenthesized)
            operand = parenthesized.Expression;

        if (PathResolver.Resolve(operand, row, model, token) is not { } path
            || model.GetTypeInfo(operand, token).Type is not { SpecialType: SpecialType.System_Boolean })
            return false;

        terms.Add(new FilterCompare(path, "eq", ChainFolder.Flag(value)));

        return true;
    }

    /// <summary>
    /// <c>e.Tags.IsSupersetOf(values)</c>: the element's collection holds every one of the values.
    /// </summary>
    private static bool Superset(
        InvocationExpressionSyntax invocation,
        IParameterSymbol row,
        FoldedChain chain,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsSupersetOf" } member
            || invocation.ArgumentList.Arguments.Count != 1
            || model.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol { Name: "IsSupersetOf", Parameters.Length: 1 })
            return false;

        var argument = invocation.ArgumentList.Arguments[0].Expression;

        if (PathResolver.Resolve(member.Expression, row, model, token) is not { } path)
            return false;

        // The values have to come from outside the element, like any comparison's.
        if (PathResolver.Resolve(argument, row, model, token) is not null
            || model.GetTypeInfo(member.Expression, token).Type is not { } collection
            || model.GetTypeInfo(argument, token).Type is not { } values
            || GraphQLTypeFacts.ElementType(collection) is not { } element
            || GraphQLTypeFacts.ElementType(values) is not { } value)
            return false;

        // Each element is written by type, so it has to be one the payload writes. Enums are
        // not this pass's to name.
        if (GraphQLTypeFacts.ScalarName(value) is null
            || GraphQLTypeFacts.UnwrapNullable(value).TypeKind == TypeKind.Enum
            || !SymbolEqualityComparer.Default.Equals(
                GraphQLTypeFacts.UnwrapNullable(element), GraphQLTypeFacts.UnwrapNullable(value)))
            return false;

        if (chain.ValueOf(argument) is not Parameter parameter)
            return false;

        terms.Add(new FilterSuperset(path, parameter));

        return true;
    }

    /// <summary>
    /// <c>values.Contains(e.Name)</c>: the element's field is one of the values.
    /// </summary>
    /// <remarks>
    /// Both spellings are read: <c>List&lt;T&gt;.Contains</c> and the like on the values, and
    /// <c>Enumerable.Contains</c> as an extension call on them.
    /// </remarks>
    private static bool In(
        InvocationExpressionSyntax invocation,
        IParameterSymbol row,
        FoldedChain chain,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Contains" } member
            || invocation.ArgumentList.Arguments.Count != 1
            || model.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol { Name: "Contains" } method
            || (method.ReducedFrom is null && method.IsStatic))
            return false;

        var argument = invocation.ArgumentList.Arguments[0].Expression;

        // The field is the argument; the values are the receiver, and come from outside the element.
        if (PathResolver.Resolve(argument, row, model, token) is not { } path
            || PathResolver.Resolve(member.Expression, row, model, token) is not null
            || model.GetTypeInfo(member.Expression, token).Type is not { } values
            || GraphQLTypeFacts.ElementType(values) is not { } element
            || model.GetTypeInfo(argument, token).Type is not { } field)
            return false;

        if (GraphQLTypeFacts.ScalarName(element) is not { } scalar
            || GraphQLTypeFacts.UnwrapNullable(element).TypeKind == TypeKind.Enum
            || !SymbolEqualityComparer.Default.Equals(
                GraphQLTypeFacts.UnwrapNullable(element), GraphQLTypeFacts.UnwrapNullable(field)))
            return false;

        if (chain.ValueOf(member.Expression) is not Parameter parameter)
            return false;

        terms.Add(new FilterIn(path, parameter, "[" + scalar + "]"));

        return true;
    }

    /// <summary>
    /// Whether two conditions name the same field, or one names a field inside the other's.
    /// </summary>
    /// <remarks>
    /// The dialect writes a filter as one object, so two conditions on one field would be two
    /// members of the same name — which is where the only way out is an explicit <c>and:</c>
    /// array, and this declines rather than reproduces that.
    /// </remarks>
    private static bool Collides(List<FilterNode> terms)
    {
        var paths = new List<EquatableArray<string>>();

        foreach (var term in terms)
        {
            // A superset is written under the filter's own `and`, which nothing else names.
            paths.Add(term switch
            {
                FilterCompare compare => compare.Path,
                FilterIn @in => @in.Path,
                _ => EquatableArray.From(["and"])
            });
        }

        for (int i = 0; i < paths.Count; i++)
        {
            for (int j = i + 1; j < paths.Count; j++)
            {
                int shared = 0;
                while (shared < paths[i].Count && shared < paths[j].Count && paths[i][shared] == paths[j][shared])
                    shared++;

                if (shared == paths[i].Count || shared == paths[j].Count)
                    return true;
            }
        }

        return false;
    }

    /// <summary>HotChocolate's operation for a comparison, or null for anything else.</summary>
    private static string? Operation(SyntaxKind kind)
        => kind switch
        {
            SyntaxKind.EqualsExpression => "eq",
            SyntaxKind.NotEqualsExpression => "neq",
            SyntaxKind.GreaterThanExpression => "gt",
            SyntaxKind.GreaterThanOrEqualExpression => "gte",
            SyntaxKind.LessThanExpression => "lt",
            SyntaxKind.LessThanOrEqualExpression => "lte",
            _ => null
        };
}
