using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

// How far a ball has to roll to reach the cup on a mini golf hole, going round the walls rather than through them.
// A ball an arm's length from the cup on the far side of a wall is a long way from holing out, and a bot that judged
// by straight-line distance would keep putting into that wall. Built once per hole, a little each frame, with a shortest-path search out
// from the cup, over a grid finer than the tiles: a wall tile's collider is often a thin line along one edge, so the
// grid marks only the spots the ball itself can't sit, tested against the walls' real colliders. A pipe is a way
// through too: the spots round its entry are as far from the cup as its exit. Shared by every bot.
public class GolfCourseDistanceField
{
    const float CellSize = 0.25f;
    // A field bigger than this is not a mini golf hole worth searching cell by cell.
    const int MaxCells = 1024 * 1024;
    // Closer than this, straight-line distance is the better measure: the cells are too coarse to tell.
    const float StraightLineRange = 0.75f;
    // How often the build looks at the clock: each cell is about a microsecond's work.
    const int CellsBetweenTimeChecks = 256;
    static readonly float Diagonal = Mathf.Sqrt(2f) * CellSize;

    static GolfCourseDistanceField _cached;

    readonly Tilemap _walls;
    readonly Vector2 _cup;
    readonly BoundsInt _bounds;
    readonly Vector2 _origin;
    readonly int _width;
    readonly int _height;
    readonly bool[] _blocked;
    readonly float[] _distance;
    // For each cell round a pipe's exit, the pipes that come out there.
    readonly Dictionary<int, List<PipeLink>> _pipesByExitCell = new Dictionary<int, List<PipeLink>>();

    struct PipeLink
    {
        public Vector2 Entry;
        public Vector2 Exit;
    }

    // Builds the field for the cup over as many steps as it takes, stopping for a frame whenever outOfTime says so, so
    // the host never stalls on it. Does nothing where the field is already built or there are no walls to go round.
    // Find returns it once this has run to the end.
    public static IEnumerator Prepare(Vector2 cup, float ballRadius, Func<bool> outOfTime)
    {
        Tilemap walls = FindWalls();
        if (walls == null || Find(cup) != null)
            yield break;
        BoundsInt bounds = walls.cellBounds;
        float perTile = 1f / CellSize;
        if ((long)((bounds.size.x + 2) * perTile) * (long)((bounds.size.y + 2) * perTile) > MaxCells)
            yield break;

        GolfCourseDistanceField field = new GolfCourseDistanceField(walls, cup, bounds);
        IEnumerator build = field.Build(ballRadius, outOfTime);
        while (build.MoveNext())
            yield return null;
        _cached = field;
    }

    // The finished field for the cup on the walls as they are now, or null.
    public static GolfCourseDistanceField Find(Vector2 cup)
    {
        Tilemap walls = FindWalls();
        if (walls == null || _cached == null)
            return null;
        if (_cached._walls != walls || _cached._cup != cup || _cached._bounds != walls.cellBounds)
            return null;
        return _cached;
    }

    static Tilemap FindWalls()
    {
        MiniGolfWalls wallsObject = Object.FindAnyObjectByType<MiniGolfWalls>();
        Tilemap walls = wallsObject != null ? wallsObject.GetComponent<Tilemap>() : null;
        if (walls == null)
            return null;
        BoundsInt bounds = walls.cellBounds;
        return bounds.size.x > 0 && bounds.size.y > 0 ? walls : null;
    }

    GolfCourseDistanceField(Tilemap walls, Vector2 cup, BoundsInt bounds)
    {
        _walls = walls;
        _cup = cup;
        _bounds = bounds;
        // A tile's margin all round, so a course the walls don't fully enclose can still be gone round.
        Vector2 min = walls.CellToWorld(bounds.min);
        Vector2 max = walls.CellToWorld(bounds.max);
        _origin = min - Vector2.one;
        _width = Mathf.CeilToInt((max.x - min.x + 2f) / CellSize);
        _height = Mathf.CeilToInt((max.y - min.y + 2f) / CellSize);
        _blocked = new bool[_width * _height];
        _distance = new float[_width * _height];
    }

    IEnumerator Build(float ballRadius, Func<bool> outOfTime)
    {
        ContactFilter2D filter = new ContactFilter2D();
        filter.SetLayerMask(1 << _walls.gameObject.layer);
        filter.useTriggers = false;
        Collider2D[] buffer = new Collider2D[8];
        for (int i = 0; i < _distance.Length; i++)
        {
            _distance[i] = float.PositiveInfinity;
            int count = Physics2D.OverlapCircle(CenterOf(i), ballRadius, filter, buffer);
            for (int c = 0; c < count; c++)
            {
                if (buffer[c].CompareTag("MiniGolfWall"))
                {
                    _blocked[i] = true;
                    break;
                }
            }
            if (i % CellsBetweenTimeChecks == 0 && outOfTime())
                yield return null;
        }
        LinkPipes();
        IEnumerator search = Search(outOfTime);
        while (search.MoveNext())
            yield return null;
    }

    void LinkPipes()
    {
        foreach (PipeMiniGolfScript pipe in Object.FindObjectsByType<PipeMiniGolfScript>(FindObjectsSortMode.None))
        {
            if (!pipe.IsEntryPipe || pipe.MyExitPipe == null || pipe.PipeCollider == null)
                continue;
            PipeLink link = new PipeLink { Entry = pipe.PipeCollider.bounds.center, Exit = pipe.ExitPoint };
            foreach (int cell in CellsAround(link.Exit))
            {
                if (!_pipesByExitCell.TryGetValue(cell, out List<PipeLink> links))
                {
                    links = new List<PipeLink>();
                    _pipesByExitCell[cell] = links;
                }
                links.Add(link);
            }
        }
    }

    // The free cells in the three by three block round a position.
    IEnumerable<int> CellsAround(Vector2 position)
    {
        int x = Mathf.FloorToInt((position.x - _origin.x) / CellSize);
        int y = Mathf.FloorToInt((position.y - _origin.y) / CellSize);
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int index = IndexOf(x + dx, y + dy);
                if (index >= 0 && !_blocked[index])
                    yield return index;
            }
        }
    }

    // The rolling distance from a position to the cup. Infinite if the walls shut it off from the cup.
    public float DistanceFrom(Vector2 position)
    {
        float straight = Vector2.Distance(position, _cup);
        if (straight <= StraightLineRange)
            return straight;

        int x = Mathf.FloorToInt((position.x - _origin.x) / CellSize);
        int y = Mathf.FloorToInt((position.y - _origin.y) / CellSize);
        float best = float.PositiveInfinity;
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int index = IndexOf(x + dx, y + dy);
                if (index < 0 || float.IsInfinity(_distance[index]))
                    continue;
                best = Mathf.Min(best, _distance[index] + Vector2.Distance(position, CenterOf(index)));
            }
        }
        // Rolling is never shorter than the straight line, unless a pipe carries the ball part of the way.
        return _pipesByExitCell.Count > 0 ? best : Mathf.Max(best, straight);
    }

    // Dijkstra over the free cells, eight ways, never cutting a blocked corner.
    IEnumerator Search(Func<bool> outOfTime)
    {
        int settled = 0;
        MinHeap open = new MinHeap();
        int cupX = Mathf.FloorToInt((_cup.x - _origin.x) / CellSize);
        int cupY = Mathf.FloorToInt((_cup.y - _origin.y) / CellSize);
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                int index = IndexOf(cupX + dx, cupY + dy);
                if (index < 0 || _blocked[index])
                    continue;
                _distance[index] = Vector2.Distance(_cup, CenterOf(index));
                open.Push(_distance[index], index);
            }
        }

        while (open.Count > 0)
        {
            open.Pop(out float distance, out int index);
            if (distance > _distance[index])
                continue;
            if (++settled % CellsBetweenTimeChecks == 0 && outOfTime())
                yield return null;
            if (_pipesByExitCell.TryGetValue(index, out List<PipeLink> links))
            {
                foreach (PipeLink link in links)
                {
                    float atExit = distance + Vector2.Distance(CenterOf(index), link.Exit);
                    foreach (int entry in CellsAround(link.Entry))
                    {
                        float through = atExit + Vector2.Distance(link.Entry, CenterOf(entry));
                        if (through < _distance[entry])
                        {
                            _distance[entry] = through;
                            open.Push(through, entry);
                        }
                    }
                }
            }
            int x = index % _width;
            int y = index / _width;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    int next = IndexOf(x + dx, y + dy);
                    if (next < 0 || _blocked[next])
                        continue;
                    bool diagonal = dx != 0 && dy != 0;
                    if (diagonal && (_blocked[y * _width + x + dx] || _blocked[(y + dy) * _width + x]))
                        continue;
                    float through = distance + (diagonal ? Diagonal : CellSize);
                    if (through < _distance[next])
                    {
                        _distance[next] = through;
                        open.Push(through, next);
                    }
                }
            }
        }
    }

    Vector2 CenterOf(int index)
    {
        return _origin + new Vector2((index % _width + 0.5f) * CellSize, (index / _width + 0.5f) * CellSize);
    }

    int IndexOf(int x, int y)
    {
        if (x < 0 || y < 0 || x >= _width || y >= _height)
            return -1;
        return y * _width + x;
    }

    // A binary min-heap of (distance, cell index).
    class MinHeap
    {
        readonly List<float> _keys = new List<float>();
        readonly List<int> _values = new List<int>();

        public int Count => _keys.Count;

        public void Push(float key, int value)
        {
            _keys.Add(key);
            _values.Add(value);
            int i = _keys.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_keys[parent] <= _keys[i])
                    break;
                Swap(i, parent);
                i = parent;
            }
        }

        public void Pop(out float key, out int value)
        {
            key = _keys[0];
            value = _values[0];
            int last = _keys.Count - 1;
            _keys[0] = _keys[last];
            _values[0] = _values[last];
            _keys.RemoveAt(last);
            _values.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int left = i * 2 + 1;
                int right = left + 1;
                int smallest = i;
                if (left < _keys.Count && _keys[left] < _keys[smallest])
                    smallest = left;
                if (right < _keys.Count && _keys[right] < _keys[smallest])
                    smallest = right;
                if (smallest == i)
                    break;
                Swap(i, smallest);
                i = smallest;
            }
        }

        void Swap(int a, int b)
        {
            float key = _keys[a];
            _keys[a] = _keys[b];
            _keys[b] = key;
            int value = _values[a];
            _values[a] = _values[b];
            _values[b] = value;
        }
    }
}
