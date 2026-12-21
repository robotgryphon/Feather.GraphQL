using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Feather.GraphQL.Linq.Compiler.Folding;
using Feather.GraphQL.Linq.Compiler.Tree;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Feather.GraphQL.Linq.Compiler.Tokenizing;

/// <summary>
/// Reads a filter the author wrote as GraphQL: its text as it is, and the parameters it names.
/// </summary>
/// <remarks>
/// It knows as much of the grammar as it takes to put the text in a document safely. A
/// <c>$name</c> is found only where it is a variable, not inside a string; and the text has to be
/// one closed object, since anything else would run into the document around it. What the fields
/// and operations are called is the author's business, which is what this overload is for.
/// </remarks>
internal static class RawFilterTokenizer
{
    /// <summary>The filter, or null with the reason it cannot be written into a document.</summary>
    public static FilterAnd? Tokenize(
        ExpressionSyntax expression,
        ChainLayer layer,
        CancellationToken token,
        out Decline? declined)
    {
        var method = layer.Method;

        if (layer.Model.GetConstantValue(expression, token).Value is not string written)
        {
            declined = No("a filter given as a string has to be a constant, since it is written into the "
                + "document at build time — put a value in it as $name, where name is a parameter of the method");
            return null;
        }

        string text = written.Trim();
        var parts = new List<RawPart>();
        var open = new Stack<char>();
        int from = 0;

        if (text.Length == 0 || text[0] != '{')
        {
            declined = No("a filter given as a string is a GraphQL input object, so it has to start with '{'");
            return null;
        }

        for (int i = 0; i < text.Length;)
        {
            char c = text[i];

            switch (c)
            {
                case '"':
                {
                    int end = StringEnd(text, i);

                    if (end < 0)
                    {
                        declined = No("the filter has a string that is not closed");
                        return null;
                    }

                    if (text.Substring(end).TrimStart().StartsWith(":", StringComparison.Ordinal))
                    {
                        declined = No("the filter quotes the field name " + text.Substring(i, end - i)
                            + ", as JSON does — GraphQL writes field names without quotes");
                        return null;
                    }

                    i = end;
                    continue;
                }

                case '#':
                    declined = No("the filter has a comment, which cannot be written into the document");
                    return null;

                case '{' or '[':
                    open.Push(c == '{' ? '}' : ']');
                    break;

                case '}' or ']':
                    if (open.Count == 0 || open.Pop() != c)
                    {
                        declined = No("the filter has a '" + c + "' that closes nothing");
                        return null;
                    }

                    if (open.Count == 0 && i < text.Length - 1)
                    {
                        declined = No("the filter goes on after its closing '}'");
                        return null;
                    }

                    break;

                // Nothing in an input object is written with these, and outside one they would be
                // read as part of the query around it.
                case '(' or ')':
                    declined = No("the filter has a '" + c + "' outside a string");
                    return null;

                case '$':
                {
                    int end = i + 1;

                    while (end < text.Length && GraphQLTypeFacts.IsGraphQLName(text.Substring(i + 1, end - i)))
                        end++;

                    string name = text.Substring(i + 1, end - i - 1);

                    if (method.Parameters.FirstOrDefault(p => p.Name == name) is not { } parameter)
                    {
                        declined = No("the filter reads '$" + name + "', and '" + method.Name
                            + "' has no parameter of that name");
                        return null;
                    }

                    if (Part(parameter, layer) is not { } part)
                    {
                        declined = No("the filter reads '$" + name + "', and what a schema calls a "
                            + parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                            + " would be a guess");
                        return null;
                    }

                    parts.Add(new RawPart(text.Substring(from, i - from)));
                    parts.Add(part);
                    i = from = end;
                    continue;
                }
            }

            i++;
        }

        if (open.Count > 0)
        {
            declined = No("the filter is missing a closing '" + open.Peek() + "'");
            return null;
        }

        parts.Add(new RawPart(text.Substring(from)));
        declined = null;

        return new FilterAnd(EquatableArray.From(new List<FilterNode> { new FilterRaw(EquatableArray.From(parts)) }));

        Decline No(string reason) => new(reason, LocationInfo.From(expression.GetLocation()));
    }

    /// <summary>Just past the end of the string starting at <paramref name="start"/>, or -1.</summary>
    private static int StringEnd(string text, int start)
    {
        const string block = "\"\"\"";

        if (string.CompareOrdinal(text, start, block, 0, 3) == 0)
        {
            for (int i = start + 3; (i = text.IndexOf(block, i, StringComparison.Ordinal)) >= 0; i += 3)
            {
                // \""" is the one escape a block string has.
                if (text[i - 1] != '\\')
                    return i + 3;
            }

            return -1;
        }

        for (int i = start + 1; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"': return i + 1;
                case '\\': i++; break;
                case '\n' or '\r': return -1;
            }
        }

        return -1;
    }

    /// <summary>A parameter as the filter reads it, or null when its type cannot be named.</summary>
    private static RawPart? Part(IParameterSymbol parameter, ChainLayer layer)
    {
        var element = GraphQLTypeFacts.ElementType(GraphQLTypeFacts.UnwrapNullable(parameter.Type));
        var type = element ?? parameter.Type;
        var naming = GraphQLTypeFacts.EnumNaming(type);

        if ((naming?.Schema ?? GraphQLTypeFacts.ScalarName(type)) is not { } scalar)
            return null;

        string name = parameter.Name;

        // In a method the chain builds on, a parameter is whatever its caller handed it.
        if (layer.Arguments is { } arguments)
        {
            if (!arguments.TryGetValue(parameter, out var handed))
                return null;

            if (handed is Constant constant)
                return naming is null || constant.Literal == "null" ? new RawPart(constant.Literal) : null;

            name = ((Parameter)handed).Name;
        }

        return new RawPart("", new Parameter(
            name,
            parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            element is null ? scalar : "[" + scalar + "]"), element is not null, naming);
    }
}
