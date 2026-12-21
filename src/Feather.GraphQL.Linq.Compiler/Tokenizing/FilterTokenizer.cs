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
/// <c>false</c>; <c>values.Contains(e.Field)</c>; <c>e.Field.IsSupersetOf(values)</c>; and the
/// quantifiers over a collection field — <c>Any</c> with or without a condition, <c>All</c>, and
/// a negated <c>Any</c> — whose condition is itself read by these same rules, one element at a
/// time. Several conditions may name one field — <c>Any</c> and <c>All</c> over the same
/// collection, or both ends of a range — as long as each is a different operation. Everything
/// else — disjunction, negation of anything else, string operations — is declined rather than
/// guessed at.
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
            // Each predicate is read in the file it was written in, which may be a base method's.
            model = chain.ModelFor(predicate);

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
                return Quantified(invocation, negated: false, row, chain, model, token, terms)
                    || Superset(invocation, row, chain, model, token, terms)
                    || In(invocation, row, chain, model, token, terms);

            // `!e.Reviews.Any(…)`: no element meets the condition.
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression, Operand: var operand }
                when Unwrap(operand) is InvocationExpressionSyntax invocation:
                return Quantified(invocation, negated: true, row, chain, model, token, terms);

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
        if (Path(binary.Left, row, model, token) is not { } path
            || Path(binary.Right, row, model, token) is not null)
            return false;

        // A `null` has no type of its own; it takes the one the comparison converts it to.
        var info = model.GetTypeInfo(binary.Right, token);

        if ((info.Type ?? info.ConvertedType) is not { } valueType
            || valueType.TypeKind == TypeKind.Error)
            return false;

        // An enum reaches the wire as its schema name, and the dialect only says whether it is
        // or is not one.
        if (GraphQLTypeFacts.EnumNaming(valueType) is { } naming)
        {
            if (operation is not ("eq" or "neq"))
                return false;

            // A member named in the source is written by its schema name, bare in the document.
            if (model.GetSymbolInfo(Unwrap(binary.Right), token).Symbol is IFieldSymbol { IsConst: true } member
                && member.ContainingType.TypeKind == TypeKind.Enum)
            {
                string wire = GraphQLTypeFacts.EnumValueName(member);
                terms.Add(new FilterCompare(path, operation, new Constant(wire, "\"" + wire + "\"")));

                return true;
            }

            switch (chain.ValueOf(binary.Right))
            {
                case Constant { Literal: "null" } nothing:
                    terms.Add(new FilterCompare(path, operation, nothing));

                    return true;

                // A variable of its own, declared as the enum type, so the filter's structure stays
                // in the document where a server can read it.
                case Parameter passed:
                    terms.Add(new FilterCompare(path, operation, passed with { Scalar = naming.Schema }, naming));

                    return true;

                default:
                    return false;
            }
        }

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

        if (Path(operand, row, model, token) is not { } path
            || model.GetTypeInfo(operand, token).Type is not { SpecialType: SpecialType.System_Boolean })
            return false;

        terms.Add(new FilterCompare(path, "eq", ChainFolder.Flag(value)));

        return true;
    }

    /// <summary>
    /// <c>e.Reviews.Any(r => …)</c>, <c>e.Reviews.All(r => …)</c>, <c>e.Tags.Any()</c>, and
    /// <c>Any</c> negated: a condition on the elements of a collection field.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The condition is read by the same rules as the predicate it is part of, with the inner
    /// lambda's parameter as the row, so its paths are the element's own. HotChocolate writes it
    /// under the collection's <c>some</c>, <c>all</c> or <c>none</c>. Where the element is a
    /// scalar the element itself is the field, and its comparison is written directly under the
    /// quantifier: <c>tags: { some: { eq: "sf" } }</c>.
    /// </para>
    /// <para>
    /// <c>Any()</c> without a condition is the collection's <c>any</c> flag, and negated it is
    /// that flag false. A negated <c>All</c> has no operation of its own, so it is declined.
    /// </para>
    /// </remarks>
    private static bool Quantified(
        InvocationExpressionSyntax invocation,
        bool negated,
        IParameterSymbol row,
        FoldedChain chain,
        SemanticModel model,
        CancellationToken token,
        List<FilterNode> terms)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Any" or "All" } member
            || model.GetSymbolInfo(invocation, token).Symbol is not IMethodSymbol method
            || (method.ReducedFrom ?? method) is not { ContainingType: var container }
            || container.ToDisplayString() != "System.Linq.Enumerable")
            return false;

        if (PathResolver.Resolve(member.Expression, row, model, token) is not { } path
            || model.GetTypeInfo(member.Expression, token).Type is not { } collection
            || GraphQLTypeFacts.ElementType(GraphQLTypeFacts.UnwrapNullable(collection)) is null)
            return false;

        var arguments = invocation.ArgumentList.Arguments;

        // `e.Tags.Any()`: the collection has at least one element.
        if (arguments.Count == 0)
        {
            if (method.Name != "Any")
                return false;

            terms.Add(new FilterCompare(path, "any", ChainFolder.Flag(!negated)));

            return true;
        }

        if (arguments.Count != 1
            || (negated && method.Name != "Any")
            || arguments[0].Expression is not LambdaExpressionSyntax { Body: ExpressionSyntax body } lambda
            || model.GetSymbolInfo(lambda, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } inner)
            return false;

        var condition = new List<FilterNode>();

        if (!Collect(body, inner.Parameters[0], chain, model, token, condition)
            || condition.Count == 0
            || Collides(condition))
            return false;

        // A superset is written as a list of the queried type's filters, which inside a
        // quantifier would be the wrong input type.
        foreach (var term in condition)
        {
            if (term is FilterSuperset)
                return false;
        }

        string quantifier = negated ? "none" : method.Name == "All" ? "all" : "some";

        terms.Add(new FilterQuantified(path, quantifier, new FilterAnd(EquatableArray.From(condition))));

        return true;
    }

    /// <summary>
    /// The field path an expression names off <paramref name="row"/>; empty for the row itself
    /// when the row is a scalar, as the element of a list of scalars is.
    /// </summary>
    private static EquatableArray<string>? Path(
        ExpressionSyntax expression,
        IParameterSymbol row,
        SemanticModel model,
        CancellationToken token)
    {
        if (PathResolver.Resolve(expression, row, model, token) is { } path)
            return path;

        if (Unwrap(expression) is IdentifierNameSyntax identifier
            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, token).Symbol, row)
            && (GraphQLTypeFacts.ScalarName(row.Type) is not null
                || GraphQLTypeFacts.UnwrapNullable(row.Type).TypeKind == TypeKind.Enum))
            return EquatableArray.From(new List<string>());

        return null;
    }

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;

        return expression;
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
        if (Path(argument, row, model, token) is not { } path
            || Path(member.Expression, row, model, token) is not null
            || model.GetTypeInfo(member.Expression, token).Type is not { } values
            || GraphQLTypeFacts.ElementType(values) is not { } element
            || model.GetTypeInfo(argument, token).Type is not { } field)
            return false;

        if (!SymbolEqualityComparer.Default.Equals(
                GraphQLTypeFacts.UnwrapNullable(element), GraphQLTypeFacts.UnwrapNullable(field)))
            return false;

        if (chain.ValueOf(member.Expression) is not Parameter parameter)
            return false;

        // An enum's values are each written by their schema name, in a list variable declared as
        // the enum type.
        if (GraphQLTypeFacts.EnumNaming(element) is { } naming)
        {
            terms.Add(new FilterIn(path, parameter, "[" + naming.Schema + "]", naming));

            return true;
        }

        if (GraphQLTypeFacts.ScalarName(element) is not { } scalar)
            return false;

        terms.Add(new FilterIn(path, parameter, "[" + scalar + "]"));

        return true;
    }

    /// <summary>
    /// Whether two conditions would be written as two members of the same name: the same operation
    /// on the same field, or one condition on a field inside another's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The dialect writes a filter as one object, so two conditions on one field are one member
    /// holding both operations — <c>reviews: { some: { … }, all: { … } }</c>, or
    /// <c>price: { gte: $low, lte: $high }</c> — and that is only possible while the operations
    /// differ. Two of the same operation would be two members of the same name, which is where the
    /// only way out is an explicit <c>and:</c> array, and this declines rather than reproduces that.
    /// </para>
    /// <para>
    /// Every operation on one field is a condition the element has to meet, so writing them side
    /// by side says what the conjunction said.
    /// </para>
    /// </remarks>
    private static bool Collides(List<FilterNode> terms)
    {
        var paths = new List<EquatableArray<string>>();
        var operations = new List<string>();

        foreach (var term in terms)
        {
            // A superset is written under the filter's own `and`, which nothing else names.
            (EquatableArray<string> path, string operation) = term switch
            {
                FilterCompare compare => (compare.Path, compare.Operation),
                FilterIn @in => (@in.Path, "in"),
                FilterQuantified quantified => (quantified.Path, quantified.Quantifier),
                _ => (EquatableArray.From(["and"]), "")
            };

            paths.Add(path);
            operations.Add(operation);
        }

        for (int i = 0; i < paths.Count; i++)
        {
            for (int j = i + 1; j < paths.Count; j++)
            {
                int shared = 0;
                while (shared < paths[i].Count && shared < paths[j].Count && paths[i][shared] == paths[j][shared])
                    shared++;

                if (shared != paths[i].Count && shared != paths[j].Count)
                    continue;

                // One field, two different operations: both are written in its one object.
                if (paths[i].Count == paths[j].Count && operations[i] != operations[j])
                    continue;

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
