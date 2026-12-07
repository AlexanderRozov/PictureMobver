using PictureMobver.Application.Gallery;
using PictureMobver.Infrastructure.Caching;
using System.Security.Cryptography;
using System.Text;

namespace PictureMobver.Infrastructure.Tests;

internal sealed class ViewerCacheIsolatedMediaFileStore : IMediaFileStore, IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "PictureMobverViewerCacheTests", Guid.NewGuid().ToString("N"));

        public async Task<StagedMediaFile> CreateStagedAsync(string value)
        {
            Directory.CreateDirectory(_root);
            var bytes = Encoding.UTF8.GetBytes(value);
            var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".jpg.part");
            await File.WriteAllBytesAsync(path, bytes);
            return new StagedMediaFile(path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), "jpg");
        }

        public Task<StagedMediaFile> StageAsync(Stream source, string? extension, long maxBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> SaveAtomicallyAsync(string requestedPath, Stream source, long expectedLength, string expectedSha256, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteStagedAsync(string stagedPath)
        {
            var fullPath = Path.GetFullPath(stagedPath);
            var root = Path.GetFullPath(_root) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to delete outside the isolated test directory.");
            if (File.Exists(fullPath)) File.Delete(fullPath);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
