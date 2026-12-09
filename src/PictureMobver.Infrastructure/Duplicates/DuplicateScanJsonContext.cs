using System.Text.Json.Serialization;
using PictureMobver.Core.Duplicates;

namespace PictureMobver.Infrastructure.Duplicates;

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(DuplicateScanResult))]
internal partial class DuplicateScanJsonContext : JsonSerializerContext
{
}
