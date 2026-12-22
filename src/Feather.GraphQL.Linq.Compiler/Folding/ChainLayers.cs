using System.Collections.Generic;
using System.Linq;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Folding;

/// <summary>
/// One method whose body is part of a chain: the method compiled, or one it builds on.
/// </summary>
/// <remarks>
/// A <c>[GraphQLQuery]</c> method may start from a call to another, and add to it —
/// <c>Recent(year) =&gt; ByAuthor(author).Where(b =&gt; b.Year &gt;= year)</c>. Its chain is then
/// written in more than one place, each with its own parameters and possibly in its own file, and
/// a lambda has to be read in the place it was written: against that file's semantic model, with
/// that method's parameters standing for whatever its caller handed them.
/// </remarks>
/// <param name="Method">The method the syntax is the body of.</param>
/// <param name="Declaration">Its declaration, which every part of the chain it wrote sits inside.</param>
/// <param name="Model">The semantic model of the file it is declared in.</param>
/// <param name="Arguments">
/// What each parameter was handed by the layer above, already folded; null for the method being
/// compiled, whose parameters are the query's variables.
/// </param>
/// <param name="Capture">
/// For the operators written where the method is called, rather than in a method: what a value
/// read there is, since it is neither a parameter nor anything the build knows. Null for a method.
/// </param>
internal sealed record ChainLayer(
    IMethodSymbol Method,
    SyntaxNode Declaration,
    SemanticModel Model,
    IReadOnlyDictionary<IParameterSymbol, Value>? Arguments,
    Func<ExpressionSyntax, Value?>? Capture = null)
{
    /// <summary>Whether a node was written in this method.</summary>
    public bool Holds(SyntaxNode node)
        => node.SyntaxTree == Declaration.SyntaxTree && Declaration.FullSpan.Contains(node.Span);
}

/// <summary>Every method a chain was written across, the one being compiled first.</summary>
internal sealed class ChainLayers
{
    private readonly List<ChainLayer> _layers;

    public ChainLayers(IEnumerable<ChainLayer> layers, ChainLayer? site = null)
    {
        _layers = [.. layers];
        Site = site;
    }

    /// <summary>The operators written where the method is called, when there are any.</summary>
    public ChainLayer? Site { get; }

    /// <summary>A chain written in one method, as every chain was before one could build on another.</summary>
    public static ChainLayers Single(IMethodSymbol method, SyntaxNode declaration, SemanticModel model)
        => new([new ChainLayer(method, declaration, model, null)]);

    /// <summary>The method being compiled, whose parameters are the query's variables.</summary>
    public ChainLayer Outermost => _layers[0];

    /// <summary>Each method, the compiled one first and the one the chain starts in last.</summary>
    public IReadOnlyList<ChainLayer> All => _layers;

    /// <summary>The method a node was written in; the compiled one when it is none of them.</summary>
    public ChainLayer Of(SyntaxNode node)
        => Site is { } site && site.Holds(node)
            ? site
            : _layers.FirstOrDefault(layer => layer.Holds(node)) ?? _layers[0];

    /// <summary>The semantic model to read a node with.</summary>
    public SemanticModel ModelFor(SyntaxNode node) => Of(node).Model;
}
