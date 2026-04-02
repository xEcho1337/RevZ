using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Dock.Model.Mvvm.Controls;
using Revbrrr.Core.Decompilation.Model;

namespace Revbrrr.ViewModels.Panels;

public class ControlFlowGraphToolViewModel : Tool
{
    public ObservableCollection<GraphNode> Nodes { get; } = [];
    public ObservableCollection<GraphEdge> Edges { get; } = [];

    public ControlFlowGraphToolViewModel()
    {
        Id = "ControlFlowGraph";
        Title = "CFG";
        CanFloat = true;
        CanDrag = true;

        // Base sample layout; will be replaced by real CFG generation later.
        LoadDemoGraph();
    }

    public void LoadFromBlocks(IReadOnlyList<BasicBlock> blocks)
    {
        Nodes.Clear();
        Edges.Clear();

        if (blocks.Count == 0)
            return;

        var layout = LayoutBlocks(blocks);
        foreach (var node in layout.Nodes)
            Nodes.Add(node);

        var nodeMap = layout.Nodes.ToDictionary(n => n.Id);
        foreach (var edge in layout.Edges)
            Edges.Add(edge);
    }

    public void LoadDemoGraph()
    {
        Nodes.Clear();
        Edges.Clear();

        var entry = new GraphNode("entry", "Entry", 20, 20);
        var blockA = new GraphNode("blockA", "Block A", 220, 20);
        var blockB = new GraphNode("blockB", "Block B", 220, 140);
        var exit = new GraphNode("exit", "Exit", 420, 80);

        Nodes.Add(entry);
        Nodes.Add(blockA);
        Nodes.Add(blockB);
        Nodes.Add(exit);

        Edges.Add(GraphEdge.From(entry, blockA));
        Edges.Add(GraphEdge.From(entry, blockB));
        Edges.Add(GraphEdge.From(blockA, exit));
        Edges.Add(GraphEdge.From(blockB, exit));
    }

    private static GraphLayout LayoutBlocks(IReadOnlyList<BasicBlock> blocks)
    {
        const double nodeWidth = 140;
        const double nodeHeight = 70;
        const double hSpacing = 90;
        const double vSpacing = 60;
        const double margin = 20;

        var levelByBlock = new Dictionary<BasicBlock, int>();
        var queue = new Queue<BasicBlock>();

        var entry = blocks[0];
        levelByBlock[entry] = 0;
        queue.Enqueue(entry);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var baseLevel = levelByBlock[current];

            foreach (var succ in current.Successors)
            {
                if (levelByBlock.ContainsKey(succ))
                    continue;

                levelByBlock[succ] = baseLevel + 1;
                queue.Enqueue(succ);
            }
        }

        foreach (var block in blocks)
        {
            if (!levelByBlock.ContainsKey(block))
                levelByBlock[block] = levelByBlock.Count;
        }

        var grouped = levelByBlock
            .GroupBy(kv => kv.Value)
            .OrderBy(g => g.Key)
            .ToList();

        var nodes = new List<GraphNode>();
        var nodeByBlock = new Dictionary<BasicBlock, GraphNode>();

        foreach (var group in grouped)
        {
            var row = group.Key;
            var ordered = group
                .Select(kv => kv.Key)
                .OrderBy(b => b.StartAddress)
                .ToList();

            for (var col = 0; col < ordered.Count; col++)
            {
                var block = ordered[col];
                var x = margin + col * (nodeWidth + hSpacing);
                var y = margin + row * (nodeHeight + vSpacing);
                var title = $"0x{block.StartAddress:X}";

                var node = new GraphNode(block.StartAddress.ToString("X"), title, x, y)
                {
                    Width = nodeWidth,
                    Height = nodeHeight
                };

                nodes.Add(node);
                nodeByBlock[block] = node;
            }
        }

        var edges = new List<GraphEdge>();
        foreach (var block in blocks)
        {
            if (!nodeByBlock.TryGetValue(block, out var fromNode))
                continue;

            foreach (var succ in block.Successors)
            {
                if (!nodeByBlock.TryGetValue(succ, out var toNode))
                    continue;

                edges.Add(GraphEdge.From(fromNode, toNode));
            }
        }

        return new GraphLayout(nodes, edges);
    }
}

public sealed record GraphLayout(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges);

public sealed record GraphNode(string Id, string Title, double X, double Y)
{
    public double Width { get; init; } = 140;
    public double Height { get; init; } = 70;
}

public sealed record GraphEdge(string FromId, string ToId, Point StartPoint, Point EndPoint)
{
    public static GraphEdge From(GraphNode from, GraphNode to)
    {
        var fromCenterX = from.X + from.Width / 2;
        var fromCenterY = from.Y + from.Height / 2;
        var toCenterX = to.X + to.Width / 2;
        var toCenterY = to.Y + to.Height / 2;

        double startX;
        double startY;
        double endX;
        double endY;

        if (toCenterY > fromCenterY)
        {
            startX = fromCenterX;
            startY = from.Y + from.Height;
            endX = toCenterX;
            endY = to.Y;
        }
        else if (toCenterY < fromCenterY)
        {
            startX = fromCenterX;
            startY = from.Y;
            endX = toCenterX;
            endY = to.Y + to.Height;
        }
        else
        {
            startX = from.X + from.Width;
            startY = fromCenterY;
            endX = to.X;
            endY = toCenterY;
        }

        var edge = new GraphEdge(from.Id, to.Id, new Point(startX, startY), new Point(endX, endY));
        edge.PathGeometry = BuildOrthogonalPath(edge.StartPoint, edge.EndPoint, out var arrowDir);
        edge.ArrowGeometry = BuildArrowGeometry(edge.EndPoint, arrowDir);
        return edge;
    }

    public Geometry? PathGeometry { get; private set; }
    public Geometry? ArrowGeometry { get; private set; }

    private static Geometry BuildOrthogonalPath(Point start, Point end, out Vector arrowDir)
    {
        var points = new List<Point> { start };
        var midY = (start.Y + end.Y) / 2;

        if (Math.Abs(start.X - end.X) > 0.1 && Math.Abs(start.Y - end.Y) > 0.1)
        {
            points.Add(new Point(start.X, midY));
            points.Add(new Point(end.X, midY));
        }
        else if (Math.Abs(start.X - end.X) > 0.1)
        {
            points.Add(new Point(end.X, start.Y));
        }
        else if (Math.Abs(start.Y - end.Y) > 0.1)
        {
            points.Add(new Point(start.X, end.Y));
        }

        points.Add(end);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(points[0], false);
            for (var i = 1; i < points.Count; i++)
                ctx.LineTo(points[i]);
            ctx.EndFigure(false);
        }

        var last = points[^1];
        var prev = points.Count > 1 ? points[^2] : points[^1];
        var dir = last - prev;
        var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        arrowDir = len < double.Epsilon ? new Vector(0, 1) : new Vector(dir.X / len, dir.Y / len);
        return geometry;
    }

    private static Geometry BuildArrowGeometry(Point end, Vector dir)
    {
        const double arrowLength = 10;
        const double arrowWidth = 6;

        var ux = dir.X;
        var uy = dir.Y;
        var baseX = end.X - ux * arrowLength;
        var baseY = end.Y - uy * arrowLength;

        var perpX = -uy;
        var perpY = ux;

        var p1 = new Point(baseX + perpX * arrowWidth, baseY + perpY * arrowWidth);
        var p2 = new Point(baseX - perpX * arrowWidth, baseY - perpY * arrowWidth);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(end, true);
            ctx.LineTo(p1);
            ctx.LineTo(p2);
            ctx.EndFigure(true);
        }

        return geometry;
    }
}
