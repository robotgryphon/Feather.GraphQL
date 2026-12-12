using System.Collections.Generic;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Folding;

/// <summary>
/// The field path a member chain off a lambda's row names, as the schema names each step.
/// </summary>
/// <remarks>
/// One reading for everything that names a field — a filter's comparisons, an ordering's keys —
/// so the two cannot disagree about which member is which field. A step the schema does not have
/// (an ignored member, a method, anything but a property) is no path at all.
/// </remarks>
internal static class PathResolver
{
    /// <summary>The path, or null when the expression is not a member chain off <paramref name="row"/>.</summary>
    public static EquatableArray<string>? Resolve(
        ExpressionSyntax expression,
        IParameterSymbol row,
        SemanticModel model,
        CancellationToken token)
    {
        var path = new List<string>();
        var current = expression;

        while (true)
        {
            switch (current)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    current = parenthesized.Expression;
                    continue;

                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppress:
                    current = suppress.Operand;
                    continue;

                case MemberAccessExpressionSyntax member:
                {
                    if (model.GetSymbolInfo(member, token).Symbol is not IPropertySymbol property
                        || GraphQLTypeFacts.IsIgnored(property))
                        return null;

                    path.Insert(0, GraphQLTypeFacts.FieldName(property));
                    current = member.Expression;
                    continue;
                }

                case IdentifierNameSyntax identifier:
                    return SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier, token).Symbol, row)
                        && path.Count > 0
                        ? EquatableArray.From(path)
                        : null;

                default:
                    return null;
            }
        }
    }
}
