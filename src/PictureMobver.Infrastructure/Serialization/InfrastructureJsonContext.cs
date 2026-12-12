using PictureMobver.Application.Gallery;
using PictureMobver.Core.CharacterStudio;
using PictureMobver.Application.Gallery.Download;
using PictureMobver.Core.Duplicates;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Diagnostics;
using PictureMobver.Infrastructure.Downloads;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PictureMobver.Infrastructure.Serialization;

/// <summary>
/// Source-generated JSON metadata for Infrastructure persistence and diagnostics.
/// Separate options instances preserve each persisted format without reflection-based serialization.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(PictureMobverLogRecord))]
[JsonSerializable(typeof(EHentaiArchiveManifest))]
[JsonSerializable(typeof(ResumableMediaTransferCheckpoint))]
[JsonSerializable(typeof(DuplicateScanResult))]
[JsonSerializable(typeof(GalleryDownloadAllSettings))]
[JsonSerializable(typeof(GalleryBrowserSessionState))]
[JsonSerializable(typeof(List<GalleryDownloadQueueItem>))]
[JsonSerializable(typeof(GalleryPost))]
[JsonSerializable(typeof(CharacterProject))]
internal partial class InfrastructureJsonContext : JsonSerializerContext
{
    internal static InfrastructureJsonContext CamelCase { get; } = new(
        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    internal static InfrastructureJsonContext CamelCaseCaseInsensitive { get; } = new(
        new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        });

    internal static InfrastructureJsonContext Indented { get; } = new(
        new JsonSerializerOptions { WriteIndented = true });

    internal static InfrastructureJsonContext CamelCaseIndented { get; } = new(
        new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
}
