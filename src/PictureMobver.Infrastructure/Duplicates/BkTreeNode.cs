using PictureMobver.Core.Duplicates;

namespace PictureMobver.Infrastructure.Duplicates;

internal sealed class BkTreeNode(ulong hash, List<DuplicateFileRecord> group)
{
            public ulong Hash { get; } = hash;
            public List<List<DuplicateFileRecord>> Groups { get; } = [group];
            public Dictionary<int, BkTreeNode> Children { get; } = [];
}
