using System.Text;

namespace KAROS.Core.Commands;

public sealed record ParsedCommand(
    string RawInput,
    string Verb,
    IReadOnlyList<string> Args,
    string Remainder);

/// <summary>
/// Parses user command input with support for quoted arguments, escaped characters,
/// and case-insensitive command matching.
/// </summary>
public static class CommandParser
{
    public static ParsedCommand? Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var trimmed = input.Trim();
        var tokens = Tokenize(trimmed, out int firstArgOffset);
        if (tokens.Count == 0)
        {
            return null;
        }

        var verb = tokens[0].ToLowerInvariant();
        var args = tokens.Skip(1).ToArray();
        var remainder = firstArgOffset >= 0 && firstArgOffset < trimmed.Length
            ? trimmed[firstArgOffset..].TrimStart()
            : string.Empty;

        return new ParsedCommand(trimmed, verb, args, remainder);
    }

    public static IReadOnlyList<string> Tokenize(string input, out int firstArgOffset)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        char quoteChar = '\0';
        bool tokenStarted = false;
        firstArgOffset = -1;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];

            if (inQuotes)
            {
                if (c == '\\' && i + 1 < input.Length && input[i + 1] == quoteChar)
                {
                    current.Append(quoteChar);
                    i++;
                }
                else if (c == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
                continue;
            }

            if (c == '"' || c == '\'')
            {
                if (tokens.Count == 1 && firstArgOffset == -1)
                {
                    firstArgOffset = i;
                }
                inQuotes = true;
                quoteChar = c;
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (tokenStarted)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }
                continue;
            }

            if (tokens.Count == 1 && firstArgOffset == -1)
            {
                firstArgOffset = i;
            }

            current.Append(c);
            tokenStarted = true;
        }

        if (tokenStarted)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }
}
