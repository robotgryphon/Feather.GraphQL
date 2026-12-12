using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Analyzers;

/// <summary>
/// Where a type's queries are sent: the member it marked <c>[GraphQLQueryAcceptor]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here knows what the member is. A query is written out as a request body and a reader,
/// and both are handed to <c>acceptor.SendGraphQLAsync(body, parse, token)</c> — an extension
/// method a provider supplies for the acceptor's type, which ordinary binding finds. So the
/// generators name no transport, and a transport is never more than a package that declares that
/// one method.
/// </para>
/// <para>
/// The extension is looked for here as well as bound there, so that a type with no provider is
/// told so at its acceptor rather than by an error in a file it did not write.
/// </para>
/// </remarks>
internal static class Acceptors
{
    public const string Attribute = "Feather.GraphQL.GraphQLQueryAcceptorAttribute";

    /// <summary>What a provider's transport is called, on whatever type it accepts.</summary>
    public const string Send = "SendGraphQLAsync";

    /// <summary>The namespace a provider declares <see cref="Send"/> in, which generated code imports.</summary>
    public const string Namespace = "Feather.GraphQL";

    /// <summary>The member a type's queries are sent through.</summary>
    /// <param name="Name">The member, as the type's own code names it.</param>
    /// <param name="IsStatic">Whether it is reached without an instance.</param>
    internal sealed record Acceptor(string Name, bool IsStatic);

    /// <summary>
    /// The acceptor a query declared by <paramref name="method"/> is sent through, or null with the
    /// reason there is none and where to point at it.
    /// </summary>
    public static Acceptor? Find(
        IMethodSymbol method,
        Compilation compilation,
        CancellationToken token,
        out string? problem,
        out Location? at)
    {
        problem = null;
        at = null;

        // The generated part reopens every type the method is nested in, and a type that is not
        // partial cannot be reopened.
        for (var container = method.ContainingType; container is not null; container = container.ContainingType)
        {
            if (!IsPartial(container, token))
            {
                problem = $"'{container.Name}' is not partial, and the compiler adds the method that sends its queries to it";
                at = container.Locations.FirstOrDefault();

                return null;
            }
        }

        var marked = method.ContainingType.GetMembers()
            .Where(member => member is IFieldSymbol or IPropertySymbol
                && member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == Attribute))
            .ToList();

        if (marked.Count == 0)
        {
            problem = $"'{method.ContainingType.Name}' has no [GraphQLQueryAcceptor] — mark the field or "
                + "property its queries are sent through";

            return null;
        }

        if (marked.Count > 1)
        {
            problem = $"'{method.ContainingType.Name}' marks more than one [GraphQLQueryAcceptor] ("
                + string.Join(", ", marked.Select(m => m.Name)) + "), and a type's queries go to one";
            at = marked[1].Locations.FirstOrDefault();

            return null;
        }

        var acceptor = marked[0];
        at = acceptor.Locations.FirstOrDefault();

        if (method.IsStatic && !acceptor.IsStatic)
        {
            problem = $"'{method.Name}' is static and its acceptor '{acceptor.Name}' is not, so there is "
                + "no instance to send it through";

            return null;
        }

        var type = acceptor switch
        {
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            _ => null
        };

        if (type is null || !Connected(type, compilation))
        {
            problem = $"nothing connects '{type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' "
                + $"to a transport — reference a provider that declares {Send} for it in the "
                + $"{Namespace} namespace";

            return null;
        }

        at = null;

        return new Acceptor(acceptor.Name, acceptor.IsStatic);
    }

    /// <summary>Whether a provider declares the transport for <paramref name="type"/>.</summary>
    /// <remarks>
    /// Looked for where generated code binds it: an extension method of that name, in that
    /// namespace, in this compilation or anything it references, that applies to the type.
    /// </remarks>
    private static bool Connected(ITypeSymbol type, Compilation compilation)
    {
        INamespaceSymbol? scope = compilation.GlobalNamespace;

        foreach (string part in Namespace.Split('.'))
        {
            scope = scope?.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
        }

        if (scope is null)
            return false;

        foreach (var holder in scope.GetTypeMembers())
        {
            if (!holder.IsStatic || !holder.MightContainExtensionMethods)
                continue;

            foreach (var member in holder.GetMembers(Send))
            {
                if (member is IMethodSymbol { IsExtensionMethod: true } extension
                    && compilation.IsSymbolAccessibleWithin(extension, compilation.Assembly)
                    && extension.ReduceExtensionMethod(type) is not null)
                    return true;
            }
        }

        return false;
    }

    private static bool IsPartial(INamedTypeSymbol type, CancellationToken token)
        => type.DeclaringSyntaxReferences.Any(reference
            => reference.GetSyntax(token) is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    /// <summary>
    /// The declarations that reopen every type a member is nested in, outermost first.
    /// </summary>
    public static IReadOnlyList<string> Containers(INamedTypeSymbol innermost)
    {
        var containers = new List<string>();

        for (var type = innermost; type is not null; type = type.ContainingType)
            containers.Insert(0, Container(type));

        return containers;
    }

    /// <summary>A containing type's declaration, so the generated part reopens the same type.</summary>
    private static string Container(INamedTypeSymbol type)
    {
        string keyword = type.TypeKind switch
        {
            TypeKind.Struct => type.IsRecord ? "record struct" : "struct",
            TypeKind.Interface => "interface",
            _ => type.IsRecord ? "record" : "class"
        };

        string name = type.Name;

        if (type.TypeParameters.Length > 0)
            name += "<" + string.Join(", ", type.TypeParameters.Select(p => p.Name)) + ">";

        // Declared exactly as the author declared it, accessibility included. Leaving it off is
        // legal — a part without one takes the accessibility of the parts that have one — but it
        // makes the generated part read as a different declaration than the one it completes, and
        // anything comparing the two has to know the rule to agree they match.
        string accessibility = type.DeclaredAccessibility switch
        {
            Accessibility.Public => "public ",
            Accessibility.Internal => "internal ",
            Accessibility.Protected => "protected ",
            Accessibility.ProtectedOrInternal => "protected internal ",
            Accessibility.ProtectedAndInternal => "private protected ",
            Accessibility.Private => "private ",
            _ => ""
        };

        return accessibility + (type.IsStatic ? "static partial " : "partial ") + keyword + " " + name;
    }
}
