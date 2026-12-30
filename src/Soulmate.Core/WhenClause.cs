using System.Text.RegularExpressions;

namespace Soulmate.Core;

/// <summary>Evaluates the "when" of key bindings and menus of VS Code. Unknown names are false.</summary>
public static partial class WhenClause
{
    public static bool Evaluate(string? clause, Func<string, object?> context)
    {
        if (string.IsNullOrWhiteSpace(clause))
            return true;
        List<string> tokens = [.. Tokens().Matches(clause).Select(match => match.Value)];
        int index = 0;
        bool result = Or();
        return result && index == tokens.Count;

        string? Peek() => index < tokens.Count ? tokens[index] : null;

        bool Or()
        {
            bool value = And();
            while (Peek() == "||")
            {
                index++;
                value |= And();
            }
            return value;
        }

        bool And()
        {
            bool value = Unary();
            while (Peek() == "&&")
            {
                index++;
                value &= Unary();
            }
            return value;
        }

        bool Unary()
        {
            if (Peek() == "!")
            {
                index++;
                return !Unary();
            }
            if (Peek() == "(")
            {
                index++;
                bool inner = Or();
                if (Peek() == ")")
                    index++;
                return inner;
            }
            if (Peek() is not { } name)
                return false;
            index++;
            object? left = name switch { "true" => true, "false" => false, _ => context(name) };
            switch (Peek())
            {
                case "==" or "===":
                    index++;
                    return Same(left, Next());
                case "!=" or "!==":
                    index++;
                    return !Same(left, Next());
                case "=~":
                    index++;
                    Match regex = RegexLiteral().Match(Next());
                    try
                    {
                        return regex.Success && left is not null && Regex.IsMatch(left.ToString()!, regex.Groups[1].Value,
                            regex.Groups[2].Value.Contains('i') ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromMilliseconds(100));
                    }
                    catch (Exception exception) when (exception is ArgumentException or RegexMatchTimeoutException)
                    {
                        return false;
                    }
                default:
                    return left switch { null => false, bool value => value, string text => text.Length > 0, int number => number != 0, _ => true };
            }
        }

        string Next() => index < tokens.Count ? tokens[index++] : "";
        static bool Same(object? left, string right)
        {
            right = right.Trim('\'', '"');
            return left switch { null => right is "false" or "", bool value => (value ? "true" : "false") == right, _ => left.ToString() == right };
        }
    }

    [GeneratedRegex(@"/(?:[^/\\]|\\.)+/[a-z]*|'[^']*'|""[^""]*""|&&|\|\||===?|!==?|=~|!|\(|\)|[^\s()!=&|]+")]
    private static partial Regex Tokens();

    [GeneratedRegex("^/(.*)/([a-z]*)$")]
    private static partial Regex RegexLiteral();
}
