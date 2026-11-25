using System.Text;

namespace Serra.Core.Platform;

/// <summary>Builds Windows command lines that the Microsoft C runtime splits back into the original arguments.</summary>
public static class CommandLine
{
    public static string Build(string executable, IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var sb = new StringBuilder();
        AppendQuoted(sb, executable, force: true);
        foreach (var arg in arguments)
        {
            sb.Append(' ');
            AppendQuoted(sb, arg, force: false);
        }

        return sb.ToString();
    }

    public static string Quote(string argument)
    {
        var sb = new StringBuilder();
        AppendQuoted(sb, argument, force: false);
        return sb.ToString();
    }

    private static void AppendQuoted(StringBuilder sb, string arg, bool force)
    {
        ArgumentNullException.ThrowIfNull(arg);
        if (!force && arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            sb.Append(arg);
            return;
        }

        sb.Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                // Backslashes before a quote are doubled, and the quote itself is escaped.
                sb.Append('\\', (backslashes * 2) + 1);
            }
            else
            {
                sb.Append('\\', backslashes);
            }

            backslashes = 0;
            sb.Append(c);
        }

        // Trailing backslashes are doubled so they do not escape the closing quote.
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
    }
}
