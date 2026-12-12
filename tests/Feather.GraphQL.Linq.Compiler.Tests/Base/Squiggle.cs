using Microsoft.CodeAnalysis;

namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>The source a diagnostic covers, which is what an editor draws a squiggle under.</summary>
/// <remarks>
/// A diagnostic the generator reports carries its location as a file and a span rather than as a
/// syntax tree, because what the generator passes between its passes is plain data. The text is
/// found the way an editor finds it: by the file, in the compilation's own trees.
/// </remarks>
internal static class Squiggle
{
    public static string? Under(Diagnostic diagnostic, IEnumerable<SyntaxTree> trees)
    {
        var location = diagnostic.Location;

        var tree = location.SourceTree
            ?? trees.FirstOrDefault(t => t.FilePath == location.GetLineSpan().Path);

        return tree is null || location == Location.None
            ? null
            : tree.GetText().ToString(location.SourceSpan);
    }
}
