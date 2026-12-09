using System.Text;

namespace Admin.Host.Tests.Config;

/// <summary>
/// A C# source with its comments, character literals and string text blanked, and the code inside an interpolated
/// string's holes kept, so a structural test reads code lines rather than the raw file. A lexer, not a parser: it knows
/// plain, verbatim and raw strings, any number of <c>$</c>, and holes holding strings and braces of their own.
/// </summary>
internal static class CSharpCode
{
    public static string Of(string text)
    {
        StringBuilder code = new(text.Length);
        int at = 0;
        Code(text, ref at, code, inHole: false);

        return code.ToString();
    }

    // Code up to the end, or in a hole up to the brace that closes it, which is left unread.
    private static void Code(string text, ref int at, StringBuilder code, bool inHole)
    {
        int depth = 0;

        while (at < text.Length)
        {
            char c = text[at];

            if (c == '/' && Next(text, at) == '/')
            {
                while (at < text.Length && text[at] != '\n')
                {
                    Blank(code, ref at);
                }
            }
            else if (c == '/' && Next(text, at) == '*')
            {
                int end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                Skip(code, ref at, (end < 0 ? text.Length : end + 2) - at);
            }
            else if (c == '\'')
            {
                int end = at + (Next(text, at) == '\\' ? 3 : 2);
                end = text.IndexOf('\'', Math.Min(end, text.Length - 1));
                Skip(code, ref at, (end < 0 ? text.Length : end + 1) - at);
            }
            else if (StringStart(text, at) is { } start)
            {
                Literal(text, ref at, code, start.Dollars, start.Verbatim, start.Quotes);
            }
            else if (inHole && c == '}' && depth == 0)
            {
                return;
            }
            else
            {
                depth += c == '{' ? 1 : c == '}' ? -1 : 0;
                code.Append(c);
                at++;
            }
        }
    }

    // A string's prefix at a position: its dollars, whether it is verbatim, and its opening quotes.
    private static (int Dollars, bool Verbatim, int Quotes)? StringStart(string text, int at)
    {
        int i = at;
        int dollars = 0;
        bool verbatim = false;

        while (i < text.Length && (text[i] == '$' || (text[i] == '@' && !verbatim)))
        {
            dollars += text[i] == '$' ? 1 : 0;
            verbatim |= text[i] == '@';
            i++;
        }

        int quotes = 0;

        while (i + quotes < text.Length && text[i + quotes] == '"')
        {
            quotes++;
        }

        // Two quotes alone are an empty string, and three or more open a raw one, which is never verbatim.
        return quotes == 0 ? null : (dollars, verbatim, verbatim || quotes == 2 ? 1 : quotes);
    }

    private static void Literal(string text, ref int at, StringBuilder code, int dollars, bool verbatim, int quotes)
    {
        while (text[at] != '"')
        {
            Blank(code, ref at);
        }

        Skip(code, ref at, quotes);
        string close = new('"', quotes);
        int braces = Math.Max(dollars, 1);

        while (at < text.Length)
        {
            if (quotes == 1 && !verbatim && text[at] == '\\')
            {
                Skip(code, ref at, 2);
            }
            else if (quotes == 1 && verbatim && text[at] == '"' && Next(text, at) == '"')
            {
                Skip(code, ref at, 2);
            }
            else if (string.CompareOrdinal(text, at, close, 0, quotes) == 0)
            {
                Skip(code, ref at, quotes);

                return;
            }
            else if (dollars > 0 && quotes == 1 && Run(text, at, '{') >= 2)
            {
                // An escaped brace pair, so a run's last odd brace is the one that opens a hole.
                Skip(code, ref at, 2);
            }
            else if (dollars > 0 && Run(text, at, '{') is var run && run >= braces)
            {
                // In a raw string the last run of $-count braces opens the hole; the rest are text.
                Skip(code, ref at, run);
                Code(text, ref at, code, inHole: true);
                Skip(code, ref at, Math.Min(Run(text, at, '}'), braces));
            }
            else
            {
                Blank(code, ref at);
            }
        }
    }

    private static char? Next(string text, int at) => at + 1 < text.Length ? text[at + 1] : null;

    private static int Run(string text, int at, char c)
    {
        int n = 0;

        while (at + n < text.Length && text[at + n] == c)
        {
            n++;
        }

        return n;
    }

    private static void Blank(StringBuilder code, ref int at) => Skip(code, ref at, 1);

    private static void Skip(StringBuilder code, ref int at, int count)
    {
        code.Append(' ', count);
        at += count;
    }
}
