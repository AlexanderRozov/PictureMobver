using System.Collections.Concurrent;
using PictureMobver.Core.Duplicates;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>
/// Explicit, on-demand directory scanner. It has no watcher, timer, startup hook,
/// or background lifetime of its own.
/// </summary>
public sealed class DuplicateScanner : IDuplicateScanner
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

    private readonly ImageFileHasher _hasher;
    private readonly DuplicateMatcher _matcher;

    public DuplicateScanner(ImageFileHasher? hasher = null, DuplicateMatcher? matcher = null)
    {
        _hasher = hasher ?? new ImageFileHasher();
        _matcher = matcher ?? new DuplicateMatcher();
    }

    public async Task<DuplicateScanResult> ScanAsync(
        DuplicateScanOptions options,
        IProgress<DuplicateScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Directories is null || options.Directories.Count == 0)
            throw new ArgumentException("At least one directory must be selected.", nameof(options));
        if (options.MaxConcurrency is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxConcurrency must be between 1 and 32.");

        var startedAt = DateTimeOffset.UtcNow;
        var errors = new ConcurrentBag<DuplicateScanError>();
        var paths = DiscoverFiles(options, errors, cancellationToken);
        var results = new ConcurrentBag<DuplicateFileRecord>();
        var processed = 0;
        var failed = 0;
        string? currentPath = null;

        progress?.Report(new DuplicateScanProgress(paths.Count, 0, 0, null));

        await Parallel.ForEachAsync(
            paths,
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = options.MaxConcurrency
            },
            async (path, token) =>
            {
                Volatile.Write(ref currentPath, path);
                try
                {
                    var file = await _hasher.HashAsync(path, token).ConfigureAwait(false);
                    results.Add(file);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                   InvalidDataException or ArgumentException)
                {
                    errors.Add(new DuplicateScanError(path, exception.Message));
                    Interlocked.Increment(ref failed);
                }
                finally
                {
                    var completed = Interlocked.Increment(ref processed);
                    progress?.Report(new DuplicateScanProgress(
                        paths.Count, completed, Volatile.Read(ref failed), Volatile.Read(ref currentPath)));
                }
            }).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var fileResults = results.OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
        var exactGroups = _matcher.FindExactGroups(fileResults);
        var visualGroups = options.IncludeVisualDuplicates
            ? _matcher.FindVisualGroups(fileResults, options.PHashDistanceThreshold, options.DHashDistanceThreshold)
            : [];

        return new DuplicateScanResult(
            startedAt,
            DateTimeOffset.UtcNow,
            fileResults,
            exactGroups,
            visualGroups,
            errors.OrderBy(error => error.Path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static List<string> DiscoverFiles(
        DuplicateScanOptions options,
        ConcurrentBag<DuplicateScanError> errors,
        CancellationToken cancellationToken)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in options.Directories.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string root;
            try { root = Path.GetFullPath(directory); }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                errors.Add(new DuplicateScanError(directory, exception.Message));
                continue;
            }

            if (!Directory.Exists(root))
            {
                errors.Add(new DuplicateScanError(root, "Directory does not exist or is unavailable."));
                continue;
            }

            var enumerationOptions = new EnumerationOptions
            {
                RecurseSubdirectories = options.Recursive,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            try
            {
                foreach (var path in Directory.EnumerateFiles(root, "*", enumerationOptions))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (SupportedExtensions.Contains(Path.GetExtension(path)))
                        paths.Add(Path.GetFullPath(path));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add(new DuplicateScanError(root, exception.Message));
            }
        }

        return paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
