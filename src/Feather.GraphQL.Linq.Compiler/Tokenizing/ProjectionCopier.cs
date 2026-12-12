using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tokenizing;

/// <summary>
/// Writes a projection out as C# that means the same thing wherever the generated code lands.
/// </summary>
/// <remarks>
/// Part of the second pass, and the one part of a query that stays C#: a projection runs over the
/// rows client-side, so it is not turned into anything — it is the author's own lambda body,
/// checked for what the copy would not survive and qualified so its names resolve anywhere.
/// </remarks>
internal static class ProjectionCopier
{
    /// <summary>What a projection produces, and the code that produces it.</summary>
    internal readonly record struct Shaping(ITypeSymbol Type, string Parameter, string Body);

    /// <summary>
    /// Re-emits a projection so the compiled call can shape rows exactly as the chain would.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rows are read as the <em>queried</em> type and the projection is then run over them —
    /// the same order <c>ResultMaterializer</c> does it in, and for the same reason. Reading
    /// straight into the projected type would mean matching JSON field names to members, so
    /// <c>new Row { Title = c.Name }</c> would read as null and <c>c.Continent.Name</c> would
    /// read as nothing at all: a wrong answer rather than a missing one, arrived at silently.
    /// </para>
    /// <para>
    /// What makes this possible without an expression tree is that the projection is already C#.
    /// It is not interpreted or rebuilt — it is the author's own lambda body, copied into the
    /// generated file with its type names written out in full, and compiled by their compiler as
    /// part of their assembly. So a rename shapes, a nested path shapes, and an expression
    /// shapes, because none of those are cases here: there is one case, and it is the source.
    /// </para>
    /// <para>
    /// What is declined is what the copy would not survive: a captured local, or a member the
    /// generated file cannot reach. Both are read from the symbols the body references rather
    /// than guessed at from its shape.
    /// </para>
    /// </remarks>
    public static Shaping? Shaper(
        LambdaExpressionSyntax projection,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token,
        out Refusal? refusal)
    {
        refusal = null;

        if (projection.Body is not ExpressionSyntax body
            || model.GetSymbolInfo(projection, token).Symbol is not IMethodSymbol { Parameters.Length: 1 } lambda
            || model.GetTypeInfo(body, token).Type is not { } produced
            || produced.TypeKind == TypeKind.Error)
            return null;

        // An anonymous type is a name only its own file has. The rows are built in a file of the
        // generator's, where there is nothing to call it — which is worth saying, because the
        // projection is otherwise perfectly ordinary.
        if (produced.IsAnonymousType)
        {
            refusal = new Refusal(
                "its Select projects into an anonymous type, which cannot be named in the file the "
                + "compiled call is written to — project into a record or a class instead",
                body.GetLocation());

            return null;
        }

        var refusals = new Refusals();

        if (!Copies(body, method, model, token, row: lambda.Parameters[0], refusals))
        {
            refusal = refusals.First;
            return null;
        }

        if (Written(body, model, token, refusals) is not { } written)
        {
            refusal = refusals.First;
            return null;
        }

        return new Shaping(produced, lambda.Parameters[0].Name, written);
    }

    /// <summary>
    /// Whether an expression can be copied into the replacement and mean there what it means here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What is declined is what the copy would not survive: a captured local, or a member the
    /// generated file cannot reach. Both are read from the symbols the expression references
    /// rather than guessed at from its shape.
    /// </para>
    /// <para>
    /// <paramref name="row"/> is the projection's parameter, when there is one. What a projection
    /// runs over is the payload's own row rather than the queried type: a struct carrying the
    /// fields the document asked for, under the names the element gives them. So a path through
    /// the parameter reads the same thing there as here — and the parameter itself does not,
    /// because it is not that type.
    /// </para>
    /// </remarks>
    private static bool Copies(
        ExpressionSyntax body,
        IMethodSymbol method,
        SemanticModel model,
        CancellationToken token,
        IParameterSymbol? row,
        Refusals refusals)
    {
        // Everything the body may name: the projection's own parameter, any a nested lambda
        // introduces, and the parameters of the method being compiled — which the replacement has
        // in scope because they are its own.
        var available = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        if (row is not null)
            available.Add(row);

        foreach (var parameter in method.Parameters)
            available.Add(parameter);

        foreach (var node in body.DescendantNodes())
        {
            if (node is ParameterSyntax declared && model.GetDeclaredSymbol(declared, token) is { } nested)
                available.Add(nested);
        }

        foreach (var node in body.DescendantNodesAndSelf())
        {
            if (model.GetSymbolInfo(node, token).Symbol is not { } symbol)
                continue;

            if (row is not null
                && node is IdentifierNameSyntax mention
                && SymbolEqualityComparer.Default.Equals(symbol, row)
                && !ReadsAField(mention, model, token))
            {
                return refusals.No(mention,
                    $"'{row.Name}' is used here as a '{row.Type.Name}' rather than read through — the rows "
                    + "the projection runs over carry the fields the query asked for and are not that "
                    + "type, so only a field of it can be named here");
            }

            switch (symbol)
            {
                // A lambda written inside the expression is part of it and is copied with it. Its
                // symbol is a method of nobody's, which no accessibility question has an answer
                // for, so it is settled here rather than by the check below saying no to it.
                case IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }:
                    continue;

                // A value from the enclosing scope, which the call site does not have.
                case ILocalSymbol:
                case IRangeVariableSymbol:
                    return refusals.No(node,
                        $"'{symbol.Name}' is a local of this method, and the compiled call is written "
                        + "somewhere that cannot see it — take its value as a parameter instead");

                case IParameterSymbol parameter when !available.Contains(parameter):
                    return refusals.No(node,
                        $"'{parameter.Name}' comes from outside the method, and the compiled call has only "
                        + "the method's own parameters in scope");

                // A private helper is not reachable from the file the replacement lives in.
                case IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol
                    when !model.Compilation.IsSymbolAccessibleWithin(symbol, model.Compilation.Assembly):
                    return refusals.No(node,
                        $"'{symbol.Name}' is {Reach(symbol.DeclaredAccessibility)} to "
                        + $"'{symbol.ContainingType?.Name}', and the compiled call is written in a file of "
                        + "its own — it can name only what is reachable from anywhere in this assembly");
            }
        }

        return true;
    }

    /// <summary>How far a member reaches, as a message says it.</summary>
    private static string Reach(Accessibility accessibility)
        => accessibility switch
        {
            Accessibility.ProtectedAndInternal => "private protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.NotApplicable => "not visible",
            _ => accessibility.ToString().ToLowerInvariant()
        };

    /// <summary>The expression as the generated file spells it, or null when it cannot be.</summary>
    private static string? Written(
        ExpressionSyntax body,
        SemanticModel model,
        CancellationToken token,
        Refusals refusals)
    {
        var qualifier = new Qualifier(refusals, model, token);
        var written = qualifier.Visit(body);

        if (!qualifier.Declined && written is not null)
            return written.ToFullString().Trim();

        refusals.Note(body, "it holds a name that cannot be written out where the compiled call lands");

        return null;
    }

    /// <summary>
    /// How an array of the shaped type is allocated.
    /// </summary>
    /// <remarks>
    /// C# spells an array's outer rank first, so an array of <c>string[]</c> is written
    /// <c>new string[n][]</c>: the size goes in the brackets the type's own spelling starts with
    /// rather than after them. Written from the symbol because the spelling cannot be reached by
    /// appending to a display string — a projection that ends in <c>ToArray()</c> is exactly the
    /// case where it would not compile.
    /// </remarks>
    public static string Allocation(ITypeSymbol shaped, string size)
    {
        var ranks = new StringBuilder();
        var element = shaped;

        while (element is IArrayTypeSymbol array)
        {
            ranks.Append('[').Append(',', array.Rank - 1).Append(']');
            element = array.ElementType;
        }

        return element.ToDisplayString(_signature) + "[" + size + "]" + ranks;
    }

    /// <summary>
    /// Whether one mention of the projection's parameter only reads a field off it.
    /// </summary>
    /// <remarks>
    /// A property is a member the row mirrors and so means the same thing on either type.
    /// Anything else — a method called on it, the parameter passed as an argument, the parameter
    /// returned as it is — wants the element itself, which the row is not.
    /// </remarks>
    private static bool ReadsAField(ExpressionSyntax mention, SemanticModel model, CancellationToken token)
    {
        var current = mention;

        while (current.Parent is ParenthesizedExpressionSyntax
               or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
            current = (ExpressionSyntax)current.Parent;

        return current.Parent is MemberAccessExpressionSyntax access
            && access.Expression == current
            && model.GetSymbolInfo(access, token).Symbol is IPropertySymbol;
    }

    /// <summary>
    /// Rewrites a copied expression's names into ones that mean the same thing anywhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generated file is not the file the projection was written in. Its usings are carried
    /// over, but a type nested in the declaring class cannot be imported by any of them — so
    /// every name that binds to a type is written out in full, which needs no import to resolve
    /// and cannot be captured by one either.
    /// </para>
    /// <para>
    /// A member named on its own is the same problem wearing a different hat. <c>Sum(rows)</c>
    /// resolves where it was written because the declaring type is around it, and resolves
    /// nowhere in a file that is somewhere else — so it is written with the type that declares
    /// it. One that is not static cannot be written at all: the replacement is a static method
    /// with no instance to read it off, which is a decline rather than a guess.
    /// </para>
    /// </remarks>
    private sealed class Qualifier(
        Refusals refusals,
        SemanticModel model,
        CancellationToken token) : CSharpSyntaxRewriter
    {
        /// <summary>
        /// Set when a name binds to something that cannot be written out.
        /// </summary>
        /// <remarks>
        /// Set beside a note of what the name was and why it could not be written, so that the
        /// decline this ends in can point at it rather than at the method.
        /// </remarks>
        public bool Declined { get; private set; }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
            => Qualify(node) ?? base.VisitIdentifierName(node);

        public override SyntaxNode? VisitGenericName(GenericNameSyntax node)
            => Qualify(node) ?? base.VisitGenericName(node);

        private SyntaxNode? Qualify(SimpleNameSyntax node)
        {
            // The right-hand side of a member access is reached through its left, which is
            // qualified instead.
            if (node.Parent is MemberAccessExpressionSyntax access && access.Name == node)
                return null;

            // A member named in an initializer is named on the object being built, which is
            // already written out; it is not a reference to anything the generated file resolves.
            if (node.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment
                && assignment.Left == node)
                return null;

            var symbol = model.GetSymbolInfo(node, token).Symbol;

            if (symbol is ITypeSymbol type)
            {
                if (type.TypeKind == TypeKind.Error || type.IsAnonymousType)
                {
                    refusals.Note(node,
                        $"'{node}' is a type with no name the compiled call could write out — an "
                        + "anonymous type, or one that does not compile");

                    Declined = true;
                    return node;
                }

                return SyntaxFactory.ParseTypeName(type.ToDisplayString(_signature)).WithTriviaFrom(node);
            }

            if (symbol is not (IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol)
                || symbol.ContainingType is not { } owner)
                return null;

            // An instance member reached through an implicit `this`, which the replacement is not
            // inside of.
            if (!symbol.IsStatic)
            {
                refusals.Note(node,
                    $"'{symbol.Name}' is an instance member of '{owner.Name}', reached here through the "
                    + "`this` this method has — the compiled call is a static method somewhere else, with "
                    + "no instance to read it off");

                Declined = true;
                return node;
            }

            // Visited first, so a generic method's type arguments are written out too.
            var written = node is GenericNameSyntax generic
                ? base.VisitGenericName(generic) as SimpleNameSyntax
                : node;

            if (written is null)
            {
                refusals.Note(node, $"'{node}' could not be written out with the type that declares it");
                Declined = true;
                return node;
            }

            return SyntaxFactory
                .ParseExpression(owner.ToDisplayString(_signature) + "." + written.ToString())
                .WithTriviaFrom(node);
        }
    }


    private static readonly SymbolDisplayFormat _signature =
        SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
            SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
