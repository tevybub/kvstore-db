using System.Text;

namespace KvStore.Cli;

/// <summary>Splits a command line into arguments.</summary>
internal static class Tokenizer
{
    /// <summary>
    /// Splits <paramref name="line"/> on whitespace. Double quotes group text that
    /// contains spaces, and <c>""</c> is an empty argument. Inside quotes,
    /// <c>\"</c> and <c>\\</c> escape a quote and a backslash.
    /// </summary>
    /// <exception cref="CommandException">The line has an unterminated quote.</exception>
    public static List<string> Split(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inToken = false;
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < line.Length && (line[i + 1] == '"' || line[i + 1] == '\\'))
                {
                    current.Append(line[++i]);
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
                inToken = true;
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }

        if (inQuotes)
        {
            throw new CommandException("ERR unbalanced quotes in request");
        }

        if (inToken)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
