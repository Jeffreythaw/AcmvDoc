namespace AcmvDoc.Core.Export;

public enum StringMatch { EqualsText, Begins, Ends, Contains }

public static class FilterToken
{
    public static IEnumerable<(string Text, StringMatch Match)> Patterns(string token)
    {
        // Revit string rules have no word-boundary operator.
        if (token.Length > 4 || !token.All(char.IsUpper))
        {
            yield return (token, StringMatch.Contains);
            yield break;
        }

        const string separators = " -_/";
        yield return (token, StringMatch.EqualsText);
        foreach (var separator in separators)
        {
            yield return (token + separator, StringMatch.Begins);
            yield return (separator + token, StringMatch.Ends);
            foreach (var right in separators)
                yield return (separator + token + right, StringMatch.Contains);
        }
    }
}
