using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

internal sealed class DanbooruParsedQuery
    {
        private readonly string[] _requiredTags;
        private readonly string[] _excludedTags;
        private readonly string[] _orTags;
        private readonly (string Field, string Operator, string Value)[] _filters;

        private DanbooruParsedQuery(string normalizedQuery, string sourceQuery, string[] requiredTags,
            string[] excludedTags, string[] orTags, (string Field, string Operator, string Value)[] filters)
        {
            NormalizedQuery = normalizedQuery;
            SourceQuery = sourceQuery;
            _requiredTags = requiredTags;
            _excludedTags = excludedTags;
            _orTags = orTags;
            _filters = filters;
        }

        public string NormalizedQuery { get; }
        public string SourceQuery { get; }

        public static DanbooruParsedQuery Parse(string query)
        {
            var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var required = new List<string>();
            var excluded = new List<string>();
            var orTags = new List<string>();
            var filters = new List<(string Field, string Operator, string Value)>();

            foreach (var token in tokens)
            {
                var value = token;
                var negative = value.StartsWith("-", StringComparison.Ordinal);
                if (negative) value = value[1..];
                var colon = value.IndexOf(':');
                if (colon > 0)
                {
                    var field = value[..colon].ToLowerInvariant();
                    var expression = value[(colon + 1)..];
                    var op = expression.StartsWith(">=", StringComparison.Ordinal) ? ">=" :
                             expression.StartsWith("<=", StringComparison.Ordinal) ? "<=" :
                             expression.StartsWith('>') ? ">" :
                             expression.StartsWith('<') ? "<" : "=";
                    var filterValue = op == "=" ? expression : expression[op.Length..];
                    filters.Add((field, negative ? "!" + op : op, filterValue));
                    continue;
                }

                if (negative) excluded.Add(value);
                else if (value.StartsWith("~", StringComparison.Ordinal) && value.Length > 1) orTags.Add(value[1..]);
                else required.Add(value);
            }

            // Danbooru's public search supports two tag terms. The rest are post-filtered locally.
            // Keep the source-side query broad enough for local OR post-filtering:
            // if normal AND/NOT tags exist, do not narrow the API request with only one OR alternative.
            var sourceTerms = tokens.Where(token =>
            {
                var value = token.StartsWith("-", StringComparison.Ordinal) ? token[1..] : token;
                return !value.Contains(':') && !value.StartsWith("~", StringComparison.Ordinal);
            }).Take(2).ToList();
            if (sourceTerms.Count == 0)
                sourceTerms.AddRange(tokens.Where(token => token.StartsWith("~", StringComparison.Ordinal)).Take(2));
            sourceTerms.AddRange(tokens.Where(token =>
            {
                var colon = token.IndexOf(':');
                if (colon <= 0) return false;
                var field = token[..colon].ToLowerInvariant();
                return field == "order" ||
                       field is not ("rating" or "id" or "width" or "height" or "filesize" or "file_size");
            }));
            var sourceQuery = string.Join(' ', sourceTerms.Distinct(StringComparer.OrdinalIgnoreCase));

            return new DanbooruParsedQuery(string.Join(' ', tokens), sourceQuery,
                required.ToArray(), excluded.ToArray(), orTags.ToArray(), filters.ToArray());
        }

        public bool Matches(GalleryPost post)
        {
            foreach (var tag in _requiredTags)
                if (!post.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) return false;

            foreach (var tag in _excludedTags)
                if (post.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) return false;

            if (_orTags.Length > 0 && !_orTags.Any(tag => post.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
                return false;

            foreach (var (field, op, value) in _filters)
            {
                // Unknown fields are passed through to Danbooru; do not post-filter them.
                if (field == "order" ||
                    field is not ("rating" or "id" or "width" or "height" or "filesize" or "file_size"))
                    continue;

                var negate = op.StartsWith('!');
                var actualOperator = negate ? op[1..] : op;
                var matches = field switch
                {
                    "rating" => MatchRating(post.Rating, value),
                    "id" => MatchNumber(post.Id, actualOperator, value),
                    "width" => post.Width is { } width && MatchNumber(width, actualOperator, value),
                    "height" => post.Height is { } height && MatchNumber(height, actualOperator, value),
                    "filesize" or "file_size" => post.FileSize is { } size && MatchNumber(size, actualOperator, value),
                    "order" => true,
                    _ => true
                };
                if (negate) matches = !matches;
                if (!matches) return false;
            }

            return true;
        }

        private static bool MatchRating(string? rating, string value)
        {
            var expected = value.ToLowerInvariant() switch
            {
                "safe" or "general" => "g",
                "s" => "s",
                "questionable" or "q" => "q",
                "explicit" or "e" => "e",
                _ => value
            };
            if (value.Equals("safe", StringComparison.OrdinalIgnoreCase)) return string.Equals(rating, "g", StringComparison.OrdinalIgnoreCase);
            return string.Equals(rating, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchNumber(long actual, string op, string value)
        {
            var range = value.Split("..", StringSplitOptions.None);
            if (range.Length == 2)
            {
                var lowerOk = !long.TryParse(range[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lower) || actual >= lower;
                var upperOk = !long.TryParse(range[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var upper) || actual <= upper;
                return lowerOk && upperOk;
            }

            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expected))
                return false;
            return op switch
            {
                ">" => actual > expected,
                ">=" => actual >= expected,
                "<" => actual < expected,
                "<=" => actual <= expected,
                "!=" => actual != expected,
                _ => actual == expected
            };
        }
    }
