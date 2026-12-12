using Feather.GraphQL.Linq.Compiler.Folding;
using Feather.GraphQL.Linq.Compiler.Tokenizing;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>
/// Runs the generator's first two passes by hand over one method, so a case can look at what each
/// pass produced rather than only at what the last one wrote.
/// </summary>
internal static class Phases
{
    /// <summary>What the first two passes made of one method.</summary>
    /// <param name="Folded">The first pass's output, or null when it declined.</param>
    /// <param name="Tree">The second pass's output, or null when either pass declined.</param>
    /// <param name="Declined">Why a pass declined, when one did.</param>
    /// <param name="Model">The semantic model the method was written in.</param>
    /// <param name="Method">The method itself.</param>
    /// <param name="Body">The method's body, which is the chain.</param>
    public sealed record Run(
        FoldedChain? Folded, QueryTree? Tree, Decline? Declined, SemanticModel Model, IMethodSymbol Method, ExpressionSyntax Body);

    /// <summary>
    /// Compiles members into a partial type sending through a <see cref="StringAcceptor"/>, in a
    /// file the passes can be pointed at.
    /// </summary>
    public static Compilation Compile(string members)
    {
        string source = $$"""
            using System;
            using System.Linq;
            using Feather.GraphQL;
            using Feather.GraphQL.Linq;
            using Feather.GraphQL.Linq.Filtering;
            using Feather.GraphQL.Linq.Query;
            using Feather.GraphQL.Linq.Compiler.Tests.Base;
            using Feather.GraphQL.Tests.Models.Countries;
            using Feather.GraphQL.Tests.Models.Bookstore;
            using Feather.GraphQL.Tests.Models.People;
            using Feather.GraphQL.Tests.Models.EdgeCases;
            using Feather.GraphQL.Tests.Models.Client;

            public static partial class Snippet
            {
                [GraphQLQueryAcceptor]
                private static StringAcceptor _acceptor = new();

                {{members}}
            }
            """;

        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "Phases",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, path: "Snippet.cs")],
            SnippetReferences.All(),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.That(errors, Is.Empty, "the snippet did not compile");

        return compilation;
    }

    /// <summary>Folds and tokenizes the method called <paramref name="name"/> in the snippet file.</summary>
    public static Run Of(Compilation compilation, string name, string path = "Snippet.cs")
    {
        var tree = compilation.SyntaxTrees.Single(t => t.FilePath == path);
        var model = compilation.GetSemanticModel(tree);

        var declaration = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == name);

        var method = (IMethodSymbol)model.GetDeclaredSymbol(declaration)!;
        var body = declaration.ExpressionBody!.Expression;

        var entry = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Single(call => model.GetSymbolInfo(call).Symbol is IMethodSymbol origin && EntryPoints.IsEntryPoint(origin));

        var facts = QueryChainReader.ReadSource(
            entry, (IMethodSymbol)model.GetSymbolInfo(entry).Symbol!, body, model, default, new Refusals());

        Assert.That(facts, Is.Not.Null, "the chain could not be read at all");

        var folded = ChainFolder.Fold(facts!, method, model, default, out var unfolded);

        if (folded is null)
            return new Run(null, null, unfolded, model, method, body);

        var queryTree = QueryTokenizer.Tokenize(folded, name, model, default, out var untokenized);

        return new Run(folded, queryTree, untokenized, model, method, body);
    }
}
