using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using JetBrains.Annotations;

namespace Feather.GraphQL.Linq.Query;

/// <summary>
/// Reads the values a lambda written at a call site captured, for compiled code to send.
/// </summary>
/// <remarks>
/// <para>
/// An operator applied where a query method is called —
/// <c>ByAuthor(author).Where(b =&gt; b.Price &lt;= budget).ToArrayAsync()</c> — is compiled like the
/// rest of the chain, and its document printed at build time. What the build cannot know is the
/// value of <c>budget</c>, and the replacement for <c>Where</c> is handed only what <c>Where</c>
/// is: an expression tree, which the C# compiler builds at every call because that is
/// <c>Queryable.Where</c>'s signature. So the value is read back out of it here.
/// </para>
/// <para>
/// Nothing is interpreted or compiled. The generated code names the value by the path it was
/// written as — a local, a parameter, a field or property of one, or a static — and this finds the
/// member chain that path became, and reads each step of it.
/// </para>
/// </remarks>
[PublicAPI]
[EditorBrowsable(EditorBrowsableState.Never)]
public static class CapturedValues
{
    /// <summary>The value of the captured path, as it is when the lambda was built.</summary>
    /// <param name="lambda">The lambda the call site wrote.</param>
    /// <param name="path">
    /// The value as written: a local or parameter's name, then each member read through it. For a
    /// static, the declaring type's name comes first.
    /// </param>
    /// <exception cref="InvalidOperationException">The lambda holds no such value.</exception>
    public static object? Read(LambdaExpression lambda, params string[] path)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        ArgumentNullException.ThrowIfNull(path);

        var finder = new Finder(path);
        finder.Visit(lambda.Body);

        if (finder.Found is not { } found)
        {
            throw new InvalidOperationException(
                "The compiled call expected the lambda to read '" + string.Join(".", path) + "', and it does not.");
        }

        return Evaluate(found);
    }

    private static object? Evaluate(Expression? expression)
        => expression switch
        {
            null => null,
            ConstantExpression constant => constant.Value,
            MemberExpression { Member: FieldInfo field } member => field.GetValue(Evaluate(member.Expression)),
            MemberExpression { Member: PropertyInfo property } member => property.GetValue(Evaluate(member.Expression)),
            _ => throw new InvalidOperationException("A captured value is a chain of fields and properties.")
        };

    /// <summary>The names a member chain reads, with the compiler's own closure fields left out.</summary>
    private static List<string>? Path(MemberExpression member)
    {
        var names = new List<string>();
        Expression? current = member;

        while (current is MemberExpression step)
        {
            // A closure's field for 'this' or a nested closure: the compiler's, and not written.
            if (!step.Member.Name.Contains('<', StringComparison.Ordinal))
                names.Insert(0, step.Member.Name);

            if (step.Expression is null)
            {
                // A static is written through its type.
                names.Insert(0, step.Member.DeclaringType?.Name ?? "");
                return names;
            }

            current = step.Expression;
        }

        return current is ConstantExpression ? names : null;
    }

    private sealed class Finder(string[] path) : ExpressionVisitor
    {
        public Expression? Found { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (Found is null && Path(node) is { } names && names.SequenceEqual(path))
            {
                Found = node;
                return node;
            }

            return base.VisitMember(node);
        }
    }
}
