using System;
using System.Collections.Generic;
using System.Text;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>
/// Minimal, dependency free .env parser compatible with the usual docker-compose / dotenv dialect:
/// <c>KEY=value</c>, optional <c>export </c> prefix, <c>#</c> comments, single quoted literals,
/// double quoted values with escapes (\n, \t, \", \\) that may span several lines.
/// </summary>
public static class EnvFile
{
    /// <summary>Parses .env content.</summary>
    /// <param name="content">File content.</param>
    /// <returns>Parsed key/value pairs; later duplicates win.</returns>
    public static Dictionary<string, string> Parse(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        var n = content.Length;

        while (i < n)
        {
            // Skip whitespace / blank lines.
            while (i < n && char.IsWhiteSpace(content[i]))
            {
                i++;
            }

            if (i >= n)
            {
                break;
            }

            if (content[i] == '#')
            {
                SkipLine(content, ref i);
                continue;
            }

            var keyStart = i;
            while (i < n && content[i] != '=' && content[i] != '\n')
            {
                i++;
            }

            if (i >= n || content[i] != '=')
            {
                // Not a KEY=VALUE line, ignore it.
                continue;
            }

            var key = content[keyStart..i].Trim();
            if (key.StartsWith("export ", StringComparison.Ordinal))
            {
                key = key[7..].Trim();
            }

            i++; // '='

            // Allow spaces after '='.
            while (i < n && (content[i] == ' ' || content[i] == '\t'))
            {
                i++;
            }

            string value;
            if (i < n && content[i] == '\'')
            {
                var end = content.IndexOf('\'', i + 1);
                if (end < 0)
                {
                    end = n;
                }

                value = content[(i + 1)..end];
                i = Math.Min(n, end + 1);
                SkipLine(content, ref i);
            }
            else if (i < n && content[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < n && content[i] != '"')
                {
                    if (content[i] == '\\' && i + 1 < n)
                    {
                        i++;
                        sb.Append(content[i] switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            _ => content[i],
                        });
                    }
                    else
                    {
                        sb.Append(content[i]);
                    }

                    i++;
                }

                i = Math.Min(n, i + 1);
                value = sb.ToString();
                SkipLine(content, ref i);
            }
            else
            {
                var start = i;
                SkipLine(content, ref i);
                value = content[start..i].TrimEnd('\r', '\n');

                // Inline comment: " #" outside quotes.
                var hash = value.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0)
                {
                    value = value[..hash];
                }

                value = value.Trim();
            }

            if (key.Length > 0)
            {
                result[key] = value;
            }
        }

        return result;
    }

    private static void SkipLine(string content, ref int i)
    {
        while (i < content.Length && content[i] != '\n')
        {
            i++;
        }
    }
}
