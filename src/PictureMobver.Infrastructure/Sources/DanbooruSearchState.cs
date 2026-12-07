using PictureMobver.Core.Abstractions;
using PictureMobver.Core.Models;
using PictureMobver.Infrastructure.Downloads;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PictureMobver.Infrastructure.Sources;

internal sealed class DanbooruSearchState(string sourceQuery)
    {
        public string SourceQuery { get; } = sourceQuery;
        public Task<long?>? CountTask { get; set; }
        public List<GalleryPost> Posts { get; } = [];
        public int NextSourcePage { get; set; } = 1;
        public bool Exhausted { get; set; }
    }
