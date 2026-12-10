using System.Text.RegularExpressions;
using PictureMobver.Core;
using PictureMobver.Core.Models;
using PictureMobver.Core.Tags;

namespace PictureMobver.App.Features.LocalLibrary;

/// <summary>
/// Parses and evaluates the Local Library search syntax.
/// Kept independent from the view so the rules can be tested without Avalonia.
/// </summary>
internal static class LocalLibrarySearch
{
    private const string TermPattern = "\"(?:\\\\.|[^\"\\\\])*\"|\\S+";

    public static bool RequiresTagMetadata(
        string query,
        bool hasExplicitTagFilters)
    {
        if (hasExplicitTagFilters)
            return true;

        if (query.Length < 2)
            return false;

        var terms = ParseTerms(query)
            .Select(RemoveNegation);

        return terms.Any(term =>
            !term.StartsWith("name:", StringComparison.OrdinalIgnoreCase) &&
            !term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) &&
            !term.StartsWith("re:", StringComparison.OrdinalIgnoreCase));
    }

    public static bool Matches(
        ImageFileRecord image,
        string query,
        IReadOnlyList<string> includedTags,
        IReadOnlyList<string> excludedTags)
    {
        if (!MatchesExplicitTagFilters(image, includedTags, excludedTags))
            return false;

        if (string.IsNullOrWhiteSpace(query))
            return true;

        foreach (var rawTerm in ParseTerms(query))
        {
            var negative = rawTerm.Length > 1 && rawTerm[0] == '-';
            var term = negative ? rawTerm[1..] : rawTerm;
            var matches = MatchesTerm(image, term);

            if (negative ? matches : !matches)
                return false;
        }

        return true;
    }

    private static bool MatchesExplicitTagFilters(
        ImageFileRecord image,
        IReadOnlyList<string> includedTags,
        IReadOnlyList<string> excludedTags)
    {
        // The Local Library filter UI supports partial tag text (e.g. "blue"
        // matches "blue hair"). Keep the Core tag filter's exact-match contract
        // unchanged for callers that require exact tag identity.
        bool ContainsTag(string expected)
        {
            var normalizedExpected = NormalizeTag(expected);
            return image.LocalTags.Any(tag =>
                       NormalizeTag(tag).Contains(normalizedExpected, StringComparison.Ordinal)) ||
                   image.ProviderTags.Any(tag =>
                       NormalizeTag(GetOriginalProviderTag(tag))
                           .Contains(normalizedExpected, StringComparison.Ordinal));
        }

        return includedTags
                   .Where(tag => !string.IsNullOrWhiteSpace(tag))
                   .All(ContainsTag) &&
               !excludedTags
                   .Where(tag => !string.IsNullOrWhiteSpace(tag))
                   .Any(ContainsTag);
    }

    private static string GetOriginalProviderTag(string displayTag)
    {
        var separator = displayTag.IndexOf(": ", StringComparison.Ordinal);
        return separator > 0 ? displayTag[(separator + 2)..] : displayTag;
    }

    private static string NormalizeTag(string value) =>
        value.Trim().Replace(' ', '_').ToLowerInvariant();

    private static IEnumerable<string> ParseTerms(string query) =>
        Regex.Matches(query, TermPattern)
            .Select(match => match.Value.Trim('"'))
            .Where(term => term.Length > 0);

    private static string RemoveNegation(string term) =>
        term.Length > 1 && term[0] == '-' ? term[1..] : term;

    private static bool MatchesTerm(ImageFileRecord image, string term)
    {
        if (term.StartsWith("re:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Regex.IsMatch(
                    image.FileName,
                    term[3..],
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        if (term.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
        {
            var extension = term[4..].TrimStart('.', '*');
            return extension.Length > 0 &&
                   Path.GetExtension(image.FullPath)
                       .Equals("." + extension, StringComparison.OrdinalIgnoreCase);
        }

        if (term.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            return image.FileName.Contains(term[5..], StringComparison.OrdinalIgnoreCase);

        if (term.StartsWith("local:", StringComparison.OrdinalIgnoreCase))
            return image.LocalTags.Any(tag =>
                tag.Contains(term[6..], StringComparison.OrdinalIgnoreCase));

        if (term.StartsWith("source:", StringComparison.OrdinalIgnoreCase))
            return image.ProviderTags.Any(tag =>
                tag.Contains(term[7..], StringComparison.OrdinalIgnoreCase));

        if (term.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            var tag = term[4..];
            return image.LocalTags.Any(value =>
                       value.Contains(tag, StringComparison.OrdinalIgnoreCase)) ||
                   image.ProviderTags.Any(value =>
                       value.Contains(tag, StringComparison.OrdinalIgnoreCase));
        }

        var extensionTerm = term.TrimStart('.');
        return image.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               (extensionTerm.Length > 0 &&
                Path.GetExtension(image.FullPath)
                    .Contains(extensionTerm, StringComparison.OrdinalIgnoreCase)) ||
               image.LocalTags.Any(tag =>
                   tag.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
               image.ProviderTags.Any(tag =>
                   tag.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
