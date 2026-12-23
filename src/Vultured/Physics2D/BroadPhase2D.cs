using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>A balanced tree of boxes, each a little larger than what it holds so small movements leave it alone.</summary>
internal sealed class BroadPhase2D<T> where T : class
{
    private const int None = -1;

    private struct Node
    {
        public Aabb2 Box;
        public T? Item;
        public int Parent, Left, Right;
        /// <summary>0 for a leaf, -1 while free.</summary>
        public int Height;
    }

    private Node[] _nodes = new Node[64];
    private int _root = None, _free = None, _used;
    private int[] _stack = new int[64];

    public Aabb2 Box(int leaf) => _nodes[leaf].Box;

    public int Add(in Aabb2 box, T item)
    {
        var leaf = Allocate();
        ref var node = ref _nodes[leaf];
        (node.Box, node.Item, node.Height) = (box, item, 0);
        Insert(leaf);
        return leaf;
    }

    public void Remove(int leaf)
    {
        Detach(leaf);
        Release(leaf);
    }

    public void Move(int leaf, in Aabb2 box)
    {
        Detach(leaf);
        _nodes[leaf].Box = box;
        Insert(leaf);
    }

    /// <summary>Adds the items whose boxes overlap <paramref name="box"/>.</summary>
    public void Query(in Aabb2 box, List<T> results)
    {
        if (_root == None) return;
        var nodes = _nodes;
        var stack = _stack;
        var count = 0;
        stack[count++] = _root;
        while (count > 0)
        {
            ref var node = ref nodes[stack[--count]];
            if (!node.Box.Overlaps(box)) continue;
            if (node.Height == 0)
            {
                results.Add(node.Item!);
                continue;
            }
            if (count + 2 > stack.Length)
            {
                Array.Resize(ref _stack, stack.Length * 2);
                stack = _stack;
            }
            stack[count++] = node.Left;
            stack[count++] = node.Right;
        }
    }

    private int Allocate()
    {
        int index;
        if (_free != None)
        {
            index = _free;
            _free = _nodes[index].Parent;
        }
        else
        {
            if (_used == _nodes.Length) Array.Resize(ref _nodes, _used * 2);
            index = _used++;
        }
        _nodes[index] = new() { Parent = None, Left = None, Right = None };
        return index;
    }

    private void Release(int index)
    {
        _nodes[index] = new() { Parent = _free, Height = -1 };
        _free = index;
    }

    private void Insert(int leaf)
    {
        if (_root == None)
        {
            _root = leaf;
            _nodes[leaf].Parent = None;
            return;
        }
        // Go down to the sibling that enlarges the tree the least.
        var box = _nodes[leaf].Box;
        var index = _root;
        while (_nodes[index].Height > 0)
        {
            ref var node = ref _nodes[index];
            var area = node.Box.Perimeter;
            var combined = node.Box.Union(box).Perimeter;
            var here = 2 * combined;
            var inherited = 2 * (combined - area);
            var left = Cost(node.Left) + inherited;
            var right = Cost(node.Right) + inherited;
            if (here < left && here < right) break;
            index = left < right ? node.Left : node.Right;
        }
        var sibling = index;
        var above = _nodes[sibling].Parent;
        var parent = Allocate();
        ref var joined = ref _nodes[parent];
        (joined.Parent, joined.Left, joined.Right) = (above, sibling, leaf);
        joined.Box = box.Union(_nodes[sibling].Box);
        joined.Height = _nodes[sibling].Height + 1;
        if (above == None) _root = parent;
        else if (_nodes[above].Left == sibling) _nodes[above].Left = parent;
        else _nodes[above].Right = parent;
        _nodes[sibling].Parent = parent;
        _nodes[leaf].Parent = parent;
        Refit(parent);

        float Cost(int child)
        {
            ref var node = ref _nodes[child];
            var combined = node.Box.Union(box).Perimeter;
            return node.Height == 0 ? combined : combined - node.Box.Perimeter;
        }
    }

    private void Detach(int leaf)
    {
        if (leaf == _root)
        {
            _root = None;
            return;
        }
        var parent = _nodes[leaf].Parent;
        var above = _nodes[parent].Parent;
        var sibling = _nodes[parent].Left == leaf ? _nodes[parent].Right : _nodes[parent].Left;
        _nodes[sibling].Parent = above;
        Release(parent);
        if (above == None)
        {
            _root = sibling;
            return;
        }
        if (_nodes[above].Left == parent) _nodes[above].Left = sibling;
        else _nodes[above].Right = sibling;
        Refit(above);
    }

    private void Refit(int index)
    {
        while (index != None)
        {
            index = Balance(index);
            ref var node = ref _nodes[index];
            ref var left = ref _nodes[node.Left];
            ref var right = ref _nodes[node.Right];
            node.Height = 1 + Math.Max(left.Height, right.Height);
            node.Box = left.Box.Union(right.Box);
            index = node.Parent;
        }
    }

    /// <summary>Lifts the taller child of a node that leans, and returns the node now on top.</summary>
    private int Balance(int a)
    {
        ref var node = ref _nodes[a];
        if (node.Height < 2) return a;
        var lean = _nodes[node.Right].Height - _nodes[node.Left].Height;
        return lean > 1 ? Lift(a, node.Right) : lean < -1 ? Lift(a, node.Left) : a;
    }

    private int Lift(int a, int up)
    {
        ref var node = ref _nodes[a];
        ref var top = ref _nodes[up];
        var fromRight = node.Right == up;
        var (first, second) = (top.Left, top.Right);
        var (tall, low) = _nodes[first].Height > _nodes[second].Height ? (first, second) : (second, first);

        (top.Left, top.Right, top.Parent) = (a, tall, node.Parent);
        node.Parent = up;
        if (top.Parent == None) _root = up;
        else if (_nodes[top.Parent].Left == a) _nodes[top.Parent].Left = up;
        else _nodes[top.Parent].Right = up;
        if (fromRight) node.Right = low;
        else node.Left = low;
        _nodes[low].Parent = a;
        _nodes[tall].Parent = up;
        node.Box = _nodes[node.Left].Box.Union(_nodes[node.Right].Box);
        node.Height = 1 + Math.Max(_nodes[node.Left].Height, _nodes[node.Right].Height);
        top.Box = node.Box.Union(_nodes[tall].Box);
        top.Height = 1 + Math.Max(node.Height, _nodes[tall].Height);
        return up;
    }
}
