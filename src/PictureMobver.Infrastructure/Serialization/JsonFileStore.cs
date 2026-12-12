using System.Text.Json;
using PictureMobver.Application.Persistence;
using System.Text.Json.Serialization.Metadata;

namespace PictureMobver.Infrastructure.Serialization;

/// <summary>
/// AOT-compatible JSON file persistence with atomic replacement.
/// The caller supplies source-generated metadata for the exact serialized type.
/// </summary>
public sealed class JsonFileStore<T> : IJsonFileStore<T> where T : class
{
    private readonly string _path;
    private readonly JsonTypeInfo<T> _typeInfo;

    public JsonFileStore(string path, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(typeInfo);
        _path = path;
        _typeInfo = typeInfo;
    }

    public T? Load()
    {
        if (!File.Exists(_path))
            return null;

        using var stream = File.OpenRead(_path);
        return JsonSerializer.Deserialize(stream, _typeInfo);
    }

    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        var temporaryPath = _path + ".tmp";
        using (var stream = File.Create(temporaryPath))
            JsonSerializer.Serialize(stream, value, _typeInfo);

        File.Move(temporaryPath, _path, overwrite: true);
    }
}
