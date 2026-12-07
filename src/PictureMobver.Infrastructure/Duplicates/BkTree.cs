using PictureMobver.Core.Duplicates;

namespace PictureMobver.Infrastructure.Duplicates;

internal sealed class BkTree
{
        private BkTreeNode? _root;

        public void Add(List<DuplicateFileRecord> group)
        {
            var hash = group[0].PHash!.Value;
            if (_root is null)
            {
                _root = new BkTreeNode(hash, group);
                return;
            }

            var current = _root;
            while (true)
            {
                var distance = DuplicateMatcher.HammingDistance(hash, current.Hash);
                if (distance == 0)
                {
                    current.Groups.Add(group);
                    return;
                }

                if (!current.Children.TryGetValue(distance, out var child))
                {
                    current.Children.Add(distance, new BkTreeNode(hash, group));
                    return;
                }
                current = child;
            }
        }

        public IEnumerable<List<DuplicateFileRecord>> Find(ulong hash, int maximumDistance)
        {
            if (_root is null) yield break;
            var pending = new Stack<BkTreeNode>();
            pending.Push(_root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                var distance = DuplicateMatcher.HammingDistance(hash, node.Hash);
                if (distance <= maximumDistance)
                    foreach (var group in node.Groups) yield return group;

                var minimum = distance - maximumDistance;
                var maximum = distance + maximumDistance;
                foreach (var child in node.Children)
                    if (child.Key >= minimum && child.Key <= maximum)
                        pending.Push(child.Value);
            }
        }
}
