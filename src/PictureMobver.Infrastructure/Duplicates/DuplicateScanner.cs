using PictureMobver.Core.Duplicates;
using System.Collections.Concurrent;

namespace PictureMobver.Infrastructure.Duplicates;

/// <summary>
/// Explicit, on-demand directory scanner. It has no watcher, timer, startup hook,
/// or background lifetime of its own.
/// </summary>
public sealed class DuplicateScanner : IDuplicateScanner
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif", ".bmp", ".tif", ".tiff" };

    private readonly ImageFileHasher _hasher;
    private readonly DuplicateMatcher _matcher;
    private readonly IDuplicateIndexRepository? _repository;

    public DuplicateScanner(
        ImageFileHasher? hasher = null,
        DuplicateMatcher? matcher = null,
        IDuplicateIndexRepository? repository = null)
    {
        _hasher = hasher ?? new ImageFileHasher();
        _matcher = matcher ?? new DuplicateMatcher();
        _repository = repository;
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
        progress?.Report(new DuplicateScanProgress(0, 0, 0, null));
        var paths = await Task.Run(
            () => DiscoverFiles(options, errors, cancellationToken), cancellationToken).ConfigureAwait(false);
        var results = new ConcurrentBag<DuplicateFileRecord>();
        var processed = 0;
        var failed = 0;
        string? currentPath = null;
        var persistentRoots = NormalizeRoots(options.PersistentDirectories ?? []);

        progress?.Report(new DuplicateScanProgress(paths.Count, 0, 0, null));

        try
        {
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
                        var file = await TryGetCachedOrHashAsync(path, options.ForceRescan, persistentRoots, token)
                            .ConfigureAwait(false);
                        results.Add(file);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                       ArgumentException or InvalidDataException)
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
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Keep hashes already completed, but never publish a partial duplicate result as a
            // completed scan. The caller retains the last completed result set.
            await SavePersistentCacheAsync(results, persistentRoots, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await SavePersistentCacheAsync(results, persistentRoots, cancellationToken).ConfigureAwait(false);

        var fileResults = results.OrderBy(file => file.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
        var groups = await Task.Run(() =>
        {
            var exact = _matcher.FindExactGroups(fileResults);
            IReadOnlyList<DuplicateGroup> visual = options.IncludeVisualDuplicates
                ? _matcher.FindVisualGroups(fileResults, options.PHashDistanceThreshold, options.DHashDistanceThreshold)
                : Array.Empty<DuplicateGroup>();
            return (Exact: exact, Visual: visual);
        }, cancellationToken).ConfigureAwait(false);
        var exactGroups = groups.Exact;
        var visualGroups = groups.Visual;

        return new DuplicateScanResult(
            startedAt,
            DateTimeOffset.UtcNow,
            fileResults,
            exactGroups,
            visualGroups,
            errors.OrderBy(error => error.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            options.PHashDistanceThreshold,
            options.DHashDistanceThreshold);
    }

    private async Task<DuplicateFileRecord> TryGetCachedOrHashAsync(
        string path,
        bool forceRescan,
        IReadOnlyList<string> persistentRoots,
        CancellationToken cancellationToken)
    {
        if (!forceRescan && _repository is not null && IsWithinRoots(path, persistentRoots))
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                var cached = await _repository.GetCachedFileAsync(
                    path, info.Length, info.LastWriteTimeUtc, cancellationToken).ConfigureAwait(false);
                if (cached is not null) return cached;
            }
        }

        return await _hasher.HashAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private async Task SavePersistentCacheAsync(
        IEnumerable<DuplicateFileRecord> files,
        IReadOnlyList<string> persistentRoots,
        CancellationToken cancellationToken)
    {
        if (_repository is null || persistentRoots.Count == 0) return;
        var persistentFiles = files
            .Where(file => IsWithinRoots(file.FullPath, persistentRoots))
            .ToArray();
        await _repository.SaveCachedFilesAsync(persistentFiles, cancellationToken).ConfigureAwait(false);
    }

    private static string[] NormalizeRoots(IEnumerable<string> roots) =>
        roots.Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool IsWithinRoots(string path, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            var relative = Path.GetRelativePath(root, path);
            if (relative == "." || (!Path.IsPathRooted(relative) &&
                relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)))
                return true;
        }

        return false;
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
                IgnoreInaccessible = false,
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
