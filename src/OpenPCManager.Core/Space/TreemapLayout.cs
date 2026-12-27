namespace OpenPCManager.Core.Space;

/// <summary>
/// Pure Bruls-Huizing-van Wijk squarified treemap layout. Produces finite, non-overlapping
/// rectangles strictly inside [0, width] x [0, height] whose areas sum to width * height.
/// </summary>
public static class TreemapLayout
{
    private const int NeutralColorIndex = 7;

    public static IReadOnlyList<TreemapRect> Compute(
        IReadOnlyList<TreemapInput> inputs,
        double width,
        double height,
        int maxTiles = 60)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || inputs.Count == 0)
        {
            return [];
        }

        var positive = inputs
            .Where(i => i.Bytes > 0)
            .OrderByDescending(i => i.Bytes)
            .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (positive.Count == 0)
        {
            return [];
        }

        var cap = Math.Max(2, maxTiles);
        if (positive.Count > cap)
        {
            var head = positive.Take(cap - 1).ToList();
            var tailBytes = positive.Skip(cap - 1).Sum(i => i.Bytes);
            head.Add(new TreemapInput("", "", tailBytes, IsDirectory: false, IsAggregate: true, Node: null));
            positive = head;
        }

        var totalBytes = positive.Sum(i => i.Bytes);
        if (totalBytes <= 0)
        {
            return [];
        }

        var totalArea = width * height;
        var items = new List<(TreemapInput Input, double Area, int ColorIndex)>(positive.Count);
        for (var i = 0; i < positive.Count; i++)
        {
            var item = positive[i];
            var area = (double)item.Bytes / totalBytes * totalArea;
            var colorIndex = item.IsAggregate || item.Node?.IsAggregateFiles == true ? NeutralColorIndex : i % 8;
            items.Add((item, area, colorIndex));
        }

        var result = new List<TreemapRect>(items.Count);
        var x = 0.0;
        var y = 0.0;
        var rw = width;
        var rh = height;
        var index = 0;

        while (index < items.Count)
        {
            var horizontal = rw < rh;
            var shortSide = Math.Min(rw, rh);
            if (shortSide <= 0)
            {
                break;
            }

            var rowStart = index;
            var rowSum = items[index].Area;
            var rowMin = items[index].Area;
            var rowMax = items[index].Area;
            index++;

            var currentWorst = Worst(rowSum, rowMin, rowMax, shortSide);
            while (index < items.Count)
            {
                var nextArea = items[index].Area;
                var candidateSum = rowSum + nextArea;
                var candidateMin = Math.Min(rowMin, nextArea);
                var candidateMax = Math.Max(rowMax, nextArea);
                var candidateWorst = Worst(candidateSum, candidateMin, candidateMax, shortSide);

                if (candidateWorst <= currentWorst)
                {
                    rowSum = candidateSum;
                    rowMin = candidateMin;
                    rowMax = candidateMax;
                    currentWorst = candidateWorst;
                    index++;
                }
                else
                {
                    break;
                }
            }

            var isFinalStrip = index >= items.Count;
            if (horizontal)
            {
                var stripHeight = isFinalStrip ? rh : Math.Clamp(rowSum / rw, 0, rh);
                var cursorX = x;
                for (var i = rowStart; i < index; i++)
                {
                    var isLastInRow = i == index - 1;
                    var tileWidth = isLastInRow
                        ? Math.Max(0, x + rw - cursorX)
                        : stripHeight > 0 ? Math.Clamp(items[i].Area / stripHeight, 0, Math.Max(0, x + rw - cursorX)) : 0;

                    var entry = items[i];
                    result.Add(new TreemapRect(
                        cursorX,
                        y,
                        tileWidth,
                        stripHeight,
                        entry.Input.Bytes,
                        (double)entry.Input.Bytes / totalBytes,
                        entry.ColorIndex,
                        entry.Input.Label,
                        entry.Input.FullPath,
                        entry.Input.IsDirectory,
                        entry.Input.IsAggregate,
                        entry.Input.Node));
                    cursorX += tileWidth;
                }

                y += stripHeight;
                rh = Math.Max(0, height - y);
            }
            else
            {
                var stripWidth = isFinalStrip ? rw : Math.Clamp(rowSum / rh, 0, rw);
                var cursorY = y;
                for (var i = rowStart; i < index; i++)
                {
                    var isLastInRow = i == index - 1;
                    var tileHeight = isLastInRow
                        ? Math.Max(0, y + rh - cursorY)
                        : stripWidth > 0 ? Math.Clamp(items[i].Area / stripWidth, 0, Math.Max(0, y + rh - cursorY)) : 0;

                    var entry = items[i];
                    result.Add(new TreemapRect(
                        x,
                        cursorY,
                        stripWidth,
                        tileHeight,
                        entry.Input.Bytes,
                        (double)entry.Input.Bytes / totalBytes,
                        entry.ColorIndex,
                        entry.Input.Label,
                        entry.Input.FullPath,
                        entry.Input.IsDirectory,
                        entry.Input.IsAggregate,
                        entry.Input.Node));
                    cursorY += tileHeight;
                }

                x += stripWidth;
                rw = Math.Max(0, width - x);
            }
        }

        return result;
    }

    private static double Worst(double sum, double minArea, double maxArea, double side)
    {
        if (sum <= 0 || minArea <= 0 || side <= 0)
        {
            return double.PositiveInfinity;
        }

        var sideSq = side * side;
        var sumSq = sum * sum;
        return Math.Max(sideSq * maxArea / sumSq, sumSq / (sideSq * minArea));
    }
}
