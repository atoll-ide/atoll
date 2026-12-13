namespace Atoll.Core.Debugging;

/// <summary>
/// What to evaluate when the mouse rests on code during a pause: the name under the pointer with the
/// member chain before it (<c>self.items</c>, <c>$post->ID</c>), never anything after it and never a call,
/// so a hover cannot run code with side effects.
/// </summary>
public static class DebugHover
{
    /// <summary>The expression at <paramref name="column"/> (0-based) of <paramref name="line"/>, with its start and end; null on no name.</summary>
    public static (int Start, int End, string Expression)? ExpressionAt(string line, int column)
    {
        if (column < 0 || column >= line.Length || !IsNamePart(line[column]))
        {
            return null;
        }

        var end = column;
        while (end < line.Length && IsNamePart(line[end]))
        {
            end++;
        }

        var start = column;
        while (true)
        {
            while (start > 0 && IsNamePart(line[start - 1]))
            {
                start--;
            }

            // A member access before the name: "a.b", "a->b" (PHP, C++), "a::b"; then the name before it.
            if (start >= 2 && (line[start - 1] == '.' && IsNamePart(line[start - 2])))
            {
                start--;
            }
            else if (start >= 3 && ((line[start - 2] == '-' && line[start - 1] == '>') || (line[start - 2] == ':' && line[start - 1] == ':')) && IsNamePart(line[start - 3]))
            {
                start -= 2;
            }
            else
            {
                break;
            }
        }

        // $ of a PHP / shell variable belongs to the name.
        if (start > 0 && line[start - 1] == '$')
        {
            start--;
        }

        var expression = line[start..end];
        return char.IsDigit(expression[0]) || IsKeyword(expression) ? null : (start, end, expression);
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Words that are never a value (common to the languages with debuggers).</summary>
    private static bool IsKeyword(string word) => word is "def" or "class" or "return" or "if" or "else" or "elif" or "for" or "while"
        or "in" or "not" or "and" or "or" or "import" or "from" or "as" or "with" or "try" or "except" or "finally" or "raise"
        or "pass" or "break" or "continue" or "lambda" or "yield" or "async" or "await" or "function" or "var" or "let"
        or "const" or "new" or "public" or "private" or "protected" or "static" or "void" or "int" or "string" or "bool"
        or "using" or "namespace" or "echo" or "foreach" or "switch" or "case";
}
