using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Feather.GraphQL.Linq.Compiler.Tree;

/// <summary>
/// Where in a source file something was written, held as data.
/// </summary>
/// <remarks>
/// A <see cref="Location"/> holds its syntax tree, which pins the tree in memory and never
/// compares equal to the one the next keystroke produces. This is what a diagnostic needs and
/// nothing more, and it becomes a <see cref="Location"/> again only when one is reported.
/// </remarks>
internal sealed record LocationInfo(string Path, TextSpan Span, LinePositionSpan Lines)
{
    public static LocationInfo? From(Location? location)
        => location is { IsInSource: true }
            ? new LocationInfo(location.SourceTree!.FilePath, location.SourceSpan, location.GetLineSpan().Span)
            : null;

    public Location ToLocation() => Location.Create(Path, Span, Lines);
}

/// <summary>
/// Why part of a query cannot be compiled, and where — a <see cref="Refusal"/> carried as data.
/// </summary>
/// <param name="Reason">A fragment completing "'X' cannot be compiled: ".</param>
/// <param name="Where">What the reason is about, when something was written to point at.</param>
internal sealed record Decline(string Reason, LocationInfo? Where)
{
    public static Decline From(Refusal? refusal, string otherwise)
        => new(refusal?.Reason ?? otherwise, LocationInfo.From(refusal?.Where));
}
