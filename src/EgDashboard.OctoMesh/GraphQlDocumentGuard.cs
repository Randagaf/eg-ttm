namespace EgDashboard.OctoMesh;

/// <summary>
/// The dashboard only reads. The client <c>eg-ttm-api</c> also has a write role, so every document
/// is checked before it is sent: only query operations (and fragments) are allowed.
/// </summary>
public static class GraphQlDocumentGuard
{
    /// <summary>Throws <see cref="OctoMeshException"/> (kind Rejected) unless the document is read-only.</summary>
    public static void EnsureReadOnly(string document)
    {
        if (string.IsNullOrWhiteSpace(document))
        {
            throw new OctoMeshException(OctoMeshErrorKind.Rejected, "Empty GraphQL document.");
        }

        foreach (var keyword in TopLevelWords(document))
        {
            if (keyword is "mutation" or "subscription")
            {
                throw new OctoMeshException(OctoMeshErrorKind.Rejected,
                    $"GraphQL '{keyword}' operations are not allowed: the dashboard is read-only.");
            }
        }
    }

    /// <summary>
    /// Words outside any selection set or argument list: operation keywords and names.
    /// Strings and comments are skipped, so "mutation" inside a filter value does not count.
    /// </summary>
    private static IEnumerable<string> TopLevelWords(string document)
    {
        var depth = 0;
        var i = 0;
        while (i < document.Length)
        {
            var c = document[i];
            if (c == '#')
            {
                while (i < document.Length && document[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '"')
            {
                i = SkipString(document, i);
            }
            else if (c is '{' or '(' or '[')
            {
                depth++;
                i++;
            }
            else if (c is '}' or ')' or ']')
            {
                depth = Math.Max(depth - 1, 0);
                i++;
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < document.Length && (char.IsLetterOrDigit(document[i]) || document[i] == '_'))
                {
                    i++;
                }

                if (depth == 0)
                {
                    yield return document[start..i];
                }
            }
            else
            {
                i++;
            }
        }
    }

    private static int SkipString(string document, int i)
    {
        if (string.CompareOrdinal(document, i, "\"\"\"", 0, 3) == 0)
        {
            var end = document.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
            return end < 0 ? document.Length : end + 3;
        }

        i++;
        while (i < document.Length && document[i] != '"')
        {
            i += document[i] == '\\' ? 2 : 1;
        }

        return i + 1;
    }
}
