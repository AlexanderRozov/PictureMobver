using PictureMobver.Core.Models;

namespace PictureMobver.Infrastructure.Sources.Danboru;

internal sealed class DanbooruSearchState(string sourceQuery)
    {
        public string SourceQuery { get; } = sourceQuery;
        public Task<long?>? CountTask { get; set; }
        public List<GalleryPost> Posts { get; } = [];
        public int NextSourcePage { get; set; } = 1;
        public bool Exhausted { get; set; }
    }
