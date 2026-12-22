using Feather.GraphQL.Linq.Compiler;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis;
using System.Collections.Immutable;
using System.Linq;

namespace Feather.GraphQL.Linq.Analyzers;

/// <summary>
/// Reports the queries that will not survive there being only one way to write one.
/// </summary>
/// <remarks>
/// <para>
/// A compiled chain is a <c>[GraphQLQuery]</c> method returning the queryable, and what the
/// compiler replaces is a call to it with an async terminal applied straight to the call. Two
/// things defeat that, and nothing else would say anything until the query threw: a chain written
/// somewhere that is not such a method, and a call to one that is not run by a terminal there.
/// </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CompilableQueryAnalyzer : DiagnosticAnalyzer
{
    private const string Attribute = "Feather.GraphQL.GraphQLQueryAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(ChainDiagnostics.NotIsolated, ChainDiagnostics.NotInvoked);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(Isolated, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(Invoked, SyntaxKind.IdentifierName, SyntaxKind.SimpleMemberAccessExpression);
    }

    /// <summary>
    /// Reports a chain that begins somewhere the compiler cannot replace.
    /// </summary>
    /// <remarks>
    /// Reported at the entry point rather than at the terminal, because the entry point is the one
    /// part of a chain that is always written where the chain is — a terminal can be reached from
    /// a variable several statements later, and blaming that line would point at the wrong code.
    /// </remarks>
    private static void Isolated(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol
            is not IMethodSymbol method || !EntryPoints.IsEntryPoint(method))
            return;

        if (Compiled(invocation, context))
            return;

        context.ReportDiagnostic(Diagnostic.Create(ChainDiagnostics.NotIsolated, invocation.GetLocation()));
    }

    /// <summary>Reports a compiled chain reached other than by a terminal applied to a call of it.</summary>
    private static void Invoked(SyntaxNodeAnalysisContext context)
    {
        var node = context.Node;

        // The name inside a member access is reported at the member access, once.
        if (node is IdentifierNameSyntax && node.Parent is MemberAccessExpressionSyntax parent && parent.Name == node)
            return;

        // A `cref` names a method in prose. It resolves to the same symbol and is not a use of
        // it at all, which is the one thing a symbol lookup cannot tell on its own.
        if (node.FirstAncestorOrSelf<DocumentationCommentTriviaSyntax>() is not null)
            return;

        if (context.SemanticModel.GetSymbolInfo(node, context.CancellationToken).Symbol
            is not IMethodSymbol method || !IsChain(method))
            return;

        // `nameof(ByCode)` names the method without reaching it.
        if (node.Ancestors().OfType<InvocationExpressionSyntax>().Any(IsNameOf))
            return;

        // Called in the body of another compiled chain, it is the base that chain builds on: read
        // as the start of that chain rather than run, and the generator says if it cannot be.
        if (Compiled(node, context))
            return;

        if (node.Parent is not InvocationExpressionSyntax call || call.Expression != node)
        {
            Report(context, node, method, "it is used here as a value rather than called");
            return;
        }

        if (call.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next } access
            || access.Expression != call)
        {
            Report(context, call, method,
                "its result is used here without a terminal applied to it — await one, such as "
                + "ToArrayAsync, on the call itself");
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(next, context.CancellationToken).Symbol is not IMethodSymbol applied)
            return;

        // Filtering, ordering, projecting and paging may be written at the call too: they are
        // compiled into this call's own query, as long as a terminal follows them there.
        while (CompiledQueryGenerator.IsSiteOperator(applied)
               && next.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax following } onward
               && onward.Expression == next
               && context.SemanticModel.GetSymbolInfo(following, context.CancellationToken).Symbol is IMethodSymbol then)
        {
            access = onward;
            next = following;
            applied = then;
        }

        if (CompiledQueryGenerator.IsSiteOperator(applied))
        {
            Report(context, access.Name, method,
                $"'{applied.Name}' is applied to the call but no terminal follows it there, so nothing "
                + "runs the query — await one, such as ToArrayAsync, on the end of the chain");
            return;
        }

        if (!CompiledQueryGenerator.IsTerminal(applied))
        {
            Report(context, access.Name, method,
                $"'{applied.Name}' is applied between the call and its terminal, and the query was "
                + "compiled without it — put it in the method's chain, or in a [GraphQLQuery] method "
                + "that builds on this one");
            return;
        }

        if (next.ArgumentList.Arguments.FirstOrDefault(a => a.Expression is LambdaExpressionSyntax) is { } predicate)
        {
            Report(context, predicate, method,
                "its terminal is given a predicate, which reads values the method does not take — "
                + "put the filter in the method's chain, over its parameters");
        }
    }

    private static void Report(SyntaxNodeAnalysisContext context, SyntaxNode at, IMethodSymbol method, string reason)
        => context.ReportDiagnostic(
            Diagnostic.Create(ChainDiagnostics.NotInvoked, at.GetLocation(), method.Name, reason));

    /// <summary>
    /// Whether a method is a compiled chain: marked, and returning the queryable.
    /// </summary>
    /// <remarks>
    /// One that returns anything but the queryable is
    /// <c>FGQL015</c> at its declaration, which already says what shape it should have — a second
    /// error at every call would say nothing more.
    /// </remarks>
    private static bool IsChain(IMethodSymbol method)
        => method.ReturnType is INamedTypeSymbol { IsGenericType: true } returned
            && returned.ConstructedFrom.ToDisplayString() == "System.Linq.IQueryable<T>"
            && method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Attribute);

    /// <summary>Whether this chain sits in the body of a method the compiler will write out.</summary>
    /// <remarks>
    /// The attribute is checked on the symbol rather than counted on the syntax: a method with
    /// some other attribute is not a compiled query, and a method with none is the common case.
    /// </remarks>
    private static bool Compiled(SyntaxNode node, SyntaxNodeAnalysisContext context)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case MethodDeclarationSyntax declaration:
                    return context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken)
                        is { } method && Marked(method);

                // A chain inside a lambda or a local function is not the method's body even when
                // the method is marked, because what is replaced is the call to the method.
                case LambdaExpressionSyntax:
                case LocalFunctionStatementSyntax:
                case AnonymousMethodExpressionSyntax:
                    return false;
            }
        }

        return false;
    }

    private static bool Marked(IMethodSymbol method)
        => method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Attribute);

    private static bool IsNameOf(InvocationExpressionSyntax invocation)
        => invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" };
}
