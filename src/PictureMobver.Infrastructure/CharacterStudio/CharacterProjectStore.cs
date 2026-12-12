using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using PictureMobver.Application.CharacterStudio;
using PictureMobver.Application.Imaging;
using PictureMobver.Core.CharacterStudio;
using PictureMobver.Infrastructure.Serialization;
using SkiaSharp;

namespace PictureMobver.Infrastructure.CharacterStudio;

/// <summary>
/// Stores editable character manifests and source images in isolated local project folders.
/// Manifest replacement is atomic; the manifest is written last so it never points to a partial source.
/// </summary>
public sealed class CharacterProjectStore : ICharacterProjectStore
{
    private const int CurrentSchemaVersion = 1;
    private const long MaximumSourceBytes = 128L * 1024 * 1024;
    private const int MaximumManifestBytes = 4 * 1024 * 1024;
    private const int MaximumLayers = 512;

    private readonly string _projectsRoot;
    private readonly IImageFilePreviewDecoder _imageDecoder;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public CharacterProjectStore(string projectsRoot, IImageFilePreviewDecoder imageDecoder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectsRoot);
        _projectsRoot = Path.GetFullPath(projectsRoot);
        _imageDecoder = imageDecoder ?? throw new ArgumentNullException(nameof(imageDecoder));
    }

    public static string DefaultProjectsRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PictureMobver",
            "CharacterStudio",
            "Projects");

    public async Task<CharacterProject> CreateAsync(
        string name,
        string sourceFileName,
        ReadOnlyMemory<byte> sourceImage,
        int canvasWidth,
        int canvasHeight,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFileName);
        if (sourceImage.IsEmpty || sourceImage.Length > MaximumSourceBytes)
            throw new InvalidDataException($"Source image must be between 1 byte and {MaximumSourceBytes} bytes.");
        ValidateCanvas(canvasWidth, canvasHeight);

        var sourceDimensions = ReadEncodedDimensions(sourceImage);
        if (sourceDimensions.Width != canvasWidth || sourceDimensions.Height != canvasHeight)
            throw new InvalidDataException("Character canvas dimensions must match the encoded source image dimensions.");

        _ = await _imageDecoder.DecodeAsync(
            sourceImage,
            ImageDecodeLimits.MaximumImageDimension,
            ImageDecodeLimits.MaximumImageDimension,
            cancellationToken).ConfigureAwait(false);

        var extension = GetSafeExtension(sourceFileName);
        var mediaType = GetMediaType(extension);
        var projectId = Guid.NewGuid();
        var projectDirectory = GetProjectDirectory(projectId);
        var sourceRelativePath = Path.Combine("source", "original" + extension).Replace('\\', '/');
        var sourceReference = new CharacterAssetReference(
            sourceRelativePath,
            Convert.ToHexString(SHA256.HashData(sourceImage.Span)).ToLowerInvariant(),
            sourceImage.Length,
            mediaType,
            sourceDimensions.Width,
            sourceDimensions.Height);
        var now = DateTimeOffset.UtcNow;
        var project = new CharacterProject(
            CurrentSchemaVersion,
            projectId,
            name.Trim(),
            now,
            now,
            new CharacterCanvas(canvasWidth, canvasHeight),
            sourceReference,
            Array.Empty<CharacterLayer>());

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_projectsRoot);
            if (Directory.Exists(projectDirectory))
                throw new IOException("A character project with the generated identifier already exists.");

            Directory.CreateDirectory(Path.Combine(projectDirectory, "source"));
            try
            {
                await WriteNewFileAtomicallyAsync(
                    ResolveProjectPath(projectDirectory, sourceRelativePath),
                    sourceImage,
                    cancellationToken).ConfigureAwait(false);
                await WriteManifestAtomicallyAsync(projectDirectory, project, cancellationToken).ConfigureAwait(false);
                return project;
            }
            catch
            {
                if (Directory.Exists(projectDirectory))
                    Directory.Delete(projectDirectory, recursive: true);
                throw;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<CharacterProject?> OpenAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (projectId == Guid.Empty)
            throw new ArgumentException("A valid character project identifier is required.", nameof(projectId));

        var projectDirectory = GetProjectDirectory(projectId);
        var manifestPath = ResolveProjectPath(projectDirectory, "project.json");
        if (!File.Exists(manifestPath))
            return null;

        var manifestInfo = new FileInfo(manifestPath);
        if (manifestInfo.Length <= 0 || manifestInfo.Length > MaximumManifestBytes)
            throw new InvalidDataException("Character project manifest has an invalid size.");

        await using var manifestStream = new FileStream(
            manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var project = await JsonSerializer.DeserializeAsync(
            manifestStream,
            InfrastructureJsonContext.CamelCase.CharacterProject,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Character project manifest is empty.");

        ValidateManifest(project, projectId);
        await ValidateAssetAsync(projectDirectory, project.Source, cancellationToken).ConfigureAwait(false);
        foreach (var layer in project.Layers)
            await ValidateAssetAsync(projectDirectory, layer.Asset, cancellationToken).ConfigureAwait(false);

        return project;
    }

    public async Task<CharacterProject> SaveAsync(
        CharacterProject project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var projectDirectory = GetProjectDirectory(project.Id);
        if (!Directory.Exists(projectDirectory))
            throw new DirectoryNotFoundException("The character project does not exist.");

        ValidateManifest(project, project.Id);
        await ValidateAssetAsync(projectDirectory, project.Source, cancellationToken).ConfigureAwait(false);
        foreach (var layer in project.Layers)
            await ValidateAssetAsync(projectDirectory, layer.Asset, cancellationToken).ConfigureAwait(false);

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var updated = project with { UpdatedAtUtc = DateTimeOffset.UtcNow };
            await WriteManifestAtomicallyAsync(projectDirectory, updated, cancellationToken).ConfigureAwait(false);
            return updated;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ValidateAssetAsync(
        string projectDirectory,
        CharacterAssetReference asset,
        CancellationToken cancellationToken)
    {
        ValidateAssetReference(asset);
        var path = ResolveProjectPath(projectDirectory, asset.RelativePath);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != asset.SizeBytes || info.Length > MaximumSourceBytes)
            throw new InvalidDataException($"Character asset is missing or has an invalid size: {asset.RelativePath}");

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        var actualHash = Convert.ToHexString(hash).ToLowerInvariant();
        if (!string.Equals(actualHash, asset.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException($"Character asset hash does not match the manifest: {asset.RelativePath}");

        var dimensions = ReadEncodedDimensions(path);
        if (dimensions.Width != asset.Width || dimensions.Height != asset.Height)
            throw new InvalidDataException($"Character asset dimensions do not match the manifest: {asset.RelativePath}");

        _ = await _imageDecoder.DecodeFileAsync(
            path,
            ImageDecodeLimits.MaximumImageDimension,
            ImageDecodeLimits.MaximumImageDimension,
            cancellationToken).ConfigureAwait(false);
    }

    private static (int Width, int Height) ReadEncodedDimensions(ReadOnlyMemory<byte> encodedImage)
    {
        using var stream = MemoryMarshal.TryGetArray(encodedImage, out var segment) && segment.Array is not null
            ? new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false, publiclyVisible: false)
            : new MemoryStream(encodedImage.ToArray(), writable: false);
        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException("Character source is not a supported image.");
        return ValidateEncodedDimensions(codec.Info.Width, codec.Info.Height);
    }

    private static (int Width, int Height) ReadEncodedDimensions(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var codec = SKCodec.Create(stream)
            ?? throw new InvalidDataException($"Character asset is not a supported image: {path}");
        return ValidateEncodedDimensions(codec.Info.Width, codec.Info.Height);
    }

    private static (int Width, int Height) ValidateEncodedDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 ||
            width > ImageDecodeLimits.MaximumImageDimension ||
            height > ImageDecodeLimits.MaximumImageDimension)
        {
            throw new InvalidDataException("Character image dimensions exceed the 10,000 pixel limit.");
        }

        return (width, height);
    }

    private static void ValidateManifest(CharacterProject project, Guid expectedId)
    {
        if (project.SchemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException($"Unsupported character project schema version: {project.SchemaVersion}.");
        if (project.Id != expectedId || project.Id == Guid.Empty)
            throw new InvalidDataException("Character project identifier does not match its directory.");
        if (string.IsNullOrWhiteSpace(project.Name) || project.Name.Length > 160)
            throw new InvalidDataException("Character project name is invalid.");
        if (project.Canvas is null || project.Source is null)
            throw new InvalidDataException("Character project canvas and source are required.");
        ValidateCanvas(project.Canvas.Width, project.Canvas.Height);
        ValidateAssetReference(project.Source);
        if (project.Source.Width != project.Canvas.Width || project.Source.Height != project.Canvas.Height)
            throw new InvalidDataException("Character canvas dimensions must match the source image.");
        if (project.Layers is null || project.Layers.Count > MaximumLayers)
            throw new InvalidDataException($"Character project cannot contain more than {MaximumLayers} layers.");

        var ids = new HashSet<Guid>();
        var zIndexes = new HashSet<int>();
        foreach (var layer in project.Layers)
        {
            if (layer is null)
                throw new InvalidDataException("Character project contains an empty layer entry.");
            if (layer.Id == Guid.Empty || !ids.Add(layer.Id))
                throw new InvalidDataException("Character layer identifiers must be unique and non-empty.");
            if (string.IsNullOrWhiteSpace(layer.Name) || layer.Name.Length > 160)
                throw new InvalidDataException("Character layer name is invalid.");
            if (!Enum.IsDefined(layer.Role) || !zIndexes.Add(layer.ZIndex))
                throw new InvalidDataException("Character layer roles must be valid and z-order values must be unique.");
            if (!double.IsFinite(layer.Opacity) || layer.Opacity is < 0 or > 1)
                throw new InvalidDataException("Character layer opacity must be between zero and one.");
            ValidateAssetReference(layer.Asset);
        }

    }

    private static void ValidateAssetReference(CharacterAssetReference asset)
    {
        if (asset is null ||
            string.IsNullOrWhiteSpace(asset.RelativePath) ||
            string.IsNullOrWhiteSpace(asset.Sha256) ||
            asset.Sha256.Length != 64 ||
            !asset.Sha256.All(Uri.IsHexDigit) ||
            asset.SizeBytes <= 0 ||
            asset.Width <= 0 || asset.Height <= 0 ||
            asset.Width > ImageDecodeLimits.MaximumImageDimension ||
            asset.Height > ImageDecodeLimits.MaximumImageDimension)
        {
            throw new InvalidDataException("Character asset metadata is invalid or exceeds image limits.");
        }
    }

    private static void ValidateCanvas(int width, int height)
    {
        if (width <= 0 || height <= 0 ||
            width > ImageDecodeLimits.MaximumImageDimension ||
            height > ImageDecodeLimits.MaximumImageDimension)
        {
            throw new InvalidDataException("Character canvas dimensions are invalid or exceed image limits.");
        }
    }

    private string GetProjectDirectory(Guid projectId) =>
        Path.Combine(_projectsRoot, projectId.ToString("N"));

    private static string ResolveProjectPath(string projectDirectory, string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            throw new InvalidDataException("Character asset paths must be relative.");

        var root = Path.GetFullPath(projectDirectory) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(projectDirectory, relativePath));
        if (!fullPath.StartsWith(root, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            throw new InvalidDataException("Character asset path escapes the project directory.");
        }

        var currentPath = Path.GetFullPath(projectDirectory);
        RejectReparsePoint(currentPath);
        var relative = Path.GetRelativePath(currentPath, fullPath);
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            currentPath = Path.Combine(currentPath, segment);
            if (File.Exists(currentPath) || Directory.Exists(currentPath))
                RejectReparsePoint(currentPath);
        }

        return fullPath;
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Character project assets cannot use symbolic links or reparse points.");
        }
    }

    private static string GetSafeExtension(string fileName)
    {
        var extension = Path.GetExtension(Path.GetFileName(fileName)).ToLowerInvariant();
        return extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif"
            ? extension
            : throw new InvalidDataException("Unsupported character source image extension.");
    }

    private static string GetMediaType(string extension) => extension switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".gif" => "image/gif",
        _ => "application/octet-stream"
    };

    private static async Task WriteManifestAtomicallyAsync(
        string projectDirectory,
        CharacterProject project,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            project,
            InfrastructureJsonContext.CamelCaseIndented.CharacterProject);
        var target = Path.Combine(projectDirectory, "project.json");
        await WriteNewFileAtomicallyAsync(target, bytes, cancellationToken, overwrite: true).ConfigureAwait(false);
    }

    private static async Task WriteNewFileAtomicallyAsync(
        string targetPath,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken,
        bool overwrite = false)
    {
        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("The target file has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, targetPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
