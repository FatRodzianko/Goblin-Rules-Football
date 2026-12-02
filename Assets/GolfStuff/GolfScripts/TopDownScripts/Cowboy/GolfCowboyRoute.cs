using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

// Where the Golf cowboy smokes on a hole, and the walk there from outside the course box. Built on the
// server, once per hole, from what is loaded in the scene, so built-in and custom courses behave the same.
// Positions are his feet. A cell is one tile, one unit square.
public sealed class GolfCowboyRoute
{
    public struct Settings
    {
        public float RingMin;
        public float RingMax;
        public float FallbackRingMax;
        public float LeanChance;
        public int LayerMask;
    }

    // Where he smokes.
    public Vector2 Spot { get; private set; }
    public bool Leans { get; private set; }
    public bool FacesLeft { get; private set; }
    // The statue he leans on, or null. Smashing it sends him away.
    public Statue LeanStatue { get; private set; }
    // From just outside the course box to the spot. He leaves by the same points in reverse.
    public List<Vector2> Path { get; private set; }

    // Every candidate looked at by the last search, for the editor gizmos.
    public static readonly List<Vector2> DebugPlainCandidates = new List<Vector2>();
    public static readonly List<Vector2> DebugLeanCandidates = new List<Vector2>();

    private const float StandBoxSize = 0.8f;
    private const float EntryStepOutside = 2f;
    private const float EntrySpacing = 4f;
    private const int MaxEntriesTried = 6;
    private const int MaxSpotsTried = 12;
    private const int WindowMargin = 30;
    private const int MaxWindowCells = 250000;
    private const int MaxExpansions = 120000;
    private const float GreenCost = 20f;

    private enum Cell : byte { Unknown, Blocked, Open, Green }

    private readonly Tilemap _green;
    private readonly Tilemap _directionTiles;
    private readonly Tilemap _water;
    private readonly Tilemap _walls;
    private readonly PolygonCollider2D _courseBounds;
    private readonly bool _isMiniGolf;
    private readonly Settings _settings;
    private readonly ContactFilter2D _obstacleFilter;
    private readonly List<Collider2D> _overlapResults = new List<Collider2D>();
    // Whether a walk may cross the green. Off until every spot has been tried without it; never on mini golf.
    private bool _allowGreen;

    private GolfCowboyRoute(TileMapManager tiles, bool isMiniGolf, Settings settings)
    {
        _green = tiles.GreenMap;
        _directionTiles = tiles.DirectionTilesMap;
        _water = tiles.WaterTrapMap;
        _walls = tiles.MiniGolfWallsMap;
        _courseBounds = tiles.CourseBounds;
        _isMiniGolf = isMiniGolf;
        _settings = settings;

        _obstacleFilter = new ContactFilter2D();
        _obstacleFilter.SetLayerMask(settings.LayerMask);
        // Tree trunks and statue bases are triggers.
        _obstacleFilter.useTriggers = true;
    }

    // Picks a random spot near one of the cups and a route to it. False when the hole has nowhere he can stand
    // and reach.
    public static bool TryPlan(TileMapManager tiles, bool isMiniGolf, IList<Vector3> cups, Settings settings, out GolfCowboyRoute route)
    {
        route = null;
        DebugPlainCandidates.Clear();
        DebugLeanCandidates.Clear();
        if (tiles == null || tiles.CourseBounds == null || cups == null || cups.Count == 0)
            return false;

        GolfCowboyRoute planner = new GolfCowboyRoute(tiles, isMiniGolf, settings);
        Vector2 cup = cups[Random.Range(0, cups.Count)];

        if (planner.TryPlanAround(cup, settings.RingMax, out route))
            return true;
        if (planner.TryPlanAround(cup, settings.FallbackRingMax, out route))
            return true;
        if (isMiniGolf)
            return false;

        // Only when there is no other way in: crossing the green, at a high cost so as little of it as possible.
        planner._allowGreen = true;
        if (planner.TryPlanAround(cup, settings.RingMax, out route))
            return true;
        return planner.TryPlanAround(cup, settings.FallbackRingMax, out route);
    }

    private bool TryPlanAround(Vector2 cup, float ringMax, out GolfCowboyRoute route)
    {
        route = null;
        List<LeanCandidate> leanCandidates = FindLeanCandidates(cup, ringMax);
        List<Vector2> plainCandidates = FindPlainCandidates(cup, ringMax);
        DebugLeanCandidates.Clear();
        for (int i = 0; i < leanCandidates.Count; i++)
            DebugLeanCandidates.Add(leanCandidates[i].Spot);
        DebugPlainCandidates.Clear();
        DebugPlainCandidates.AddRange(plainCandidates);

        for (int attempt = 0; attempt < MaxSpotsTried; attempt++)
        {
            if (leanCandidates.Count == 0 && plainCandidates.Count == 0)
                return false;

            bool lean = leanCandidates.Count > 0 && (plainCandidates.Count == 0 || Random.value < _settings.LeanChance);
            if (lean)
            {
                int index = Random.Range(0, leanCandidates.Count);
                LeanCandidate candidate = leanCandidates[index];
                leanCandidates.RemoveAt(index);
                if (TryFindPath(candidate.Spot, out List<Vector2> path))
                {
                    route = this;
                    Spot = candidate.Spot;
                    Leans = true;
                    FacesLeft = candidate.FacesLeft;
                    LeanStatue = candidate.Statue;
                    Path = path;
                    return true;
                }
            }
            else
            {
                int index = Random.Range(0, plainCandidates.Count);
                Vector2 spot = plainCandidates[index];
                plainCandidates.RemoveAt(index);
                if (TryFindPath(spot, out List<Vector2> path))
                {
                    route = this;
                    Spot = spot;
                    Leans = false;
                    // Facing the cup, so he looks at the players coming in.
                    FacesLeft = cup.x < spot.x;
                    LeanStatue = null;
                    Path = path;
                    return true;
                }
            }
        }
        return false;
    }

    #region Candidates
    private struct LeanCandidate
    {
        public Vector2 Spot;
        public bool FacesLeft;
        public Statue Statue;
    }

    // The two spots each obstacle near the cup with a LeanSpots component sets on its prefab, one on either side. He
    // faces away from the obstacle, so it sits behind his shoulder.
    private List<LeanCandidate> FindLeanCandidates(Vector2 cup, float ringMax)
    {
        List<LeanCandidate> candidates = new List<LeanCandidate>();
        Collider2D[] hits = Physics2D.OverlapCircleAll(cup, ringMax, _settings.LayerMask);
        HashSet<EnvironmentObstacleTopDown> seen = new HashSet<EnvironmentObstacleTopDown>();
        for (int i = 0; i < hits.Length; i++)
        {
            EnvironmentObstacleTopDown obstacle = hits[i].GetComponentInParent<EnvironmentObstacleTopDown>();
            if (obstacle == null || !seen.Add(obstacle))
                continue;
            LeanSpots leanSpots = obstacle.GetComponent<LeanSpots>();
            if (leanSpots == null)
                continue;

            Statue statue = obstacle.Statue;
            if (statue != null && statue.IsDestroyed)
                continue;

            TryAddLeanCandidate(candidates, leanSpots.Left, true, obstacle, statue, cup, ringMax);
            TryAddLeanCandidate(candidates, leanSpots.Right, false, obstacle, statue, cup, ringMax);
        }
        return candidates;
    }

    private void TryAddLeanCandidate(List<LeanCandidate> candidates, Vector2 spot, bool facesLeft, EnvironmentObstacleTopDown obstacle, Statue statue, Vector2 cup, float ringMax)
    {
        float distance = Vector2.Distance(spot, cup);
        if (distance < _settings.RingMin || distance > ringMax)
            return;
        if (!IsStandable(spot, obstacle))
            return;
        candidates.Add(new LeanCandidate { Spot = spot, FacesLeft = facesLeft, Statue = statue });
    }

    // Every valid cell in the ring, thinned to one per 2x2 block so neighbouring cells don't count as
    // different spots.
    private List<Vector2> FindPlainCandidates(Vector2 cup, float ringMax)
    {
        List<Vector2> candidates = new List<Vector2>();
        Vector3Int cupCell = _green.WorldToCell(cup);
        int reach = Mathf.CeilToInt(ringMax);
        HashSet<Vector2Int> blocksTaken = new HashSet<Vector2Int>();
        for (int dx = -reach; dx <= reach; dx++)
        {
            for (int dy = -reach; dy <= reach; dy++)
            {
                Vector3Int cell = new Vector3Int(cupCell.x + dx, cupCell.y + dy, 0);
                Vector2 centre = _green.GetCellCenterWorld(cell);
                float distance = Vector2.Distance(centre, cup);
                if (distance < _settings.RingMin || distance > ringMax)
                    continue;

                Vector2Int block = new Vector2Int(Mathf.FloorToInt(cell.x / 2f), Mathf.FloorToInt(cell.y / 2f));
                if (blocksTaken.Contains(block))
                    continue;
                if (ClassifyCell(cell) != Cell.Open || !_courseBounds.OverlapPoint(centre))
                    continue;

                blocksTaken.Add(block);
                candidates.Add(centre);
            }
        }
        return candidates;
    }

    // A spot he can stand on: off the green, out of the water, inside the course box, and clear of everything
    // but the obstacle he leans on.
    private bool IsStandable(Vector2 spot, EnvironmentObstacleTopDown leaningOn)
    {
        Vector3Int cell = _green.WorldToCell(spot);
        if (HasGroundHazard(cell))
            return false;
        if (!_courseBounds.OverlapPoint(spot))
            return false;

        int count = Physics2D.OverlapBox(spot, Vector2.one * StandBoxSize, 0f, _obstacleFilter, _overlapResults);
        for (int i = 0; i < count; i++)
        {
            EnvironmentObstacleTopDown other = _overlapResults[i].GetComponentInParent<EnvironmentObstacleTopDown>();
            if (other == null || other != leaningOn)
                return false;
        }
        return true;
    }
    #endregion

    #region Cells
    private bool HasGroundHazard(Vector3Int cell)
    {
        return _green.HasTile(cell) || _directionTiles.HasTile(cell) || _water.HasTile(cell) || _walls.HasTile(cell);
    }

    private Cell ClassifyCell(Vector3Int cell)
    {
        if (_water.HasTile(cell) || _walls.HasTile(cell))
            return Cell.Blocked;

        Vector2 centre = _green.GetCellCenterWorld(cell);
        if (Physics2D.OverlapBox(centre, Vector2.one * StandBoxSize, 0f, _obstacleFilter, _overlapResults) > 0)
            return Cell.Blocked;

        if (_green.HasTile(cell) || _directionTiles.HasTile(cell))
            return _allowGreen && !_isMiniGolf ? Cell.Green : Cell.Blocked;

        return Cell.Open;
    }
    #endregion

    #region Path
    // Tries the course-box edge points nearest the spot, in order, until one connects.
    private bool TryFindPath(Vector2 spot, out List<Vector2> path)
    {
        path = null;
        List<Vector2> entries = FindEntryPoints(spot);
        for (int i = 0; i < entries.Count && i < MaxEntriesTried; i++)
        {
            if (TryAStar(entries[i], spot, out path))
                return true;
        }
        return false;
    }

    // Points along the course box's edge, nearest the spot first, each stepped outside the box so he walks
    // into view rather than appearing in it.
    private List<Vector2> FindEntryPoints(Vector2 spot)
    {
        List<Vector2> edgePoints = new List<Vector2>();
        Transform boundsTransform = _courseBounds.transform;
        Vector2[] points = _courseBounds.points;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = boundsTransform.TransformPoint(points[i] + _courseBounds.offset);
            Vector2 b = boundsTransform.TransformPoint(points[(i + 1) % points.Length] + _courseBounds.offset);
            float length = Vector2.Distance(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(length / EntrySpacing));
            for (int s = 0; s < steps; s++)
                edgePoints.Add(Vector2.Lerp(a, b, (s + 0.5f) / steps));
        }
        edgePoints.Sort((p, q) => (p - spot).sqrMagnitude.CompareTo((q - spot).sqrMagnitude));

        List<Vector2> entries = new List<Vector2>();
        for (int i = 0; i < edgePoints.Count && entries.Count < MaxEntriesTried; i++)
        {
            Vector2 outward = edgePoints[i] - spot;
            if (outward.sqrMagnitude < 0.0001f)
                continue;
            Vector2 entry = edgePoints[i] + outward.normalized * EntryStepOutside;
            if (_courseBounds.OverlapPoint(entry))
                continue;
            entries.Add(entry);
        }
        return entries;
    }

    private struct Node
    {
        public float G;
        public int Parent;
        public bool Closed;
        public bool Opened;
    }

    // A* over the tile grid between entry and spot, in a window around both. Green is blocked unless _allowGreen,
    // and costs a lot even then.
    private bool TryAStar(Vector2 entry, Vector2 spot, out List<Vector2> path)
    {
        path = null;
        Vector3Int startCell = _green.WorldToCell(entry);
        Vector3Int goalCell = _green.WorldToCell(spot);

        int minX = Mathf.Min(startCell.x, goalCell.x) - WindowMargin;
        int minY = Mathf.Min(startCell.y, goalCell.y) - WindowMargin;
        int maxX = Mathf.Max(startCell.x, goalCell.x) + WindowMargin;
        int maxY = Mathf.Max(startCell.y, goalCell.y) + WindowMargin;
        int width = maxX - minX + 1;
        int height = maxY - minY + 1;
        if (width * height > MaxWindowCells)
            return false;

        Cell[] cells = new Cell[width * height];
        Node[] nodes = new Node[width * height];
        int start = (startCell.x - minX) + (startCell.y - minY) * width;
        int goal = (goalCell.x - minX) + (goalCell.y - minY) * width;

        // The spot was already checked as standable, which for a lean spot allows touching what he leans on.
        cells[goal] = Cell.Open;
        cells[start] = ClassifyWindowCell(cells, start, width, minX, minY);
        if (cells[start] == Cell.Blocked)
            return false;

        MinHeap open = new MinHeap();
        nodes[start].G = 0f;
        nodes[start].Parent = -1;
        nodes[start].Opened = true;
        open.Push(start, Heuristic(start, goal, width));

        int expansions = 0;
        while (open.Count > 0)
        {
            if (++expansions > MaxExpansions)
                return false;

            int current = open.Pop();
            if (nodes[current].Closed)
                continue;
            nodes[current].Closed = true;

            if (current == goal)
            {
                path = BuildPath(nodes, cells, goal, width, minX, minY, entry, spot);
                return true;
            }

            int cx = current % width;
            int cy = current / width;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    int nx = cx + dx;
                    int ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                        continue;
                    int next = nx + ny * width;
                    if (nodes[next].Closed)
                        continue;
                    Cell nextCell = ClassifyWindowCell(cells, next, width, minX, minY);
                    if (nextCell == Cell.Blocked)
                        continue;
                    // No cutting a corner between two blocked cells.
                    if (dx != 0 && dy != 0)
                    {
                        if (ClassifyWindowCell(cells, cx + dx + cy * width, width, minX, minY) == Cell.Blocked)
                            continue;
                        if (ClassifyWindowCell(cells, cx + (cy + dy) * width, width, minX, minY) == Cell.Blocked)
                            continue;
                    }

                    float stepCost = (dx != 0 && dy != 0) ? 1.4142f : 1f;
                    if (nextCell == Cell.Green)
                        stepCost *= GreenCost;
                    float g = nodes[current].G + stepCost;
                    if (nodes[next].Opened && g >= nodes[next].G)
                        continue;

                    nodes[next].G = g;
                    nodes[next].Parent = current;
                    nodes[next].Opened = true;
                    open.Push(next, g + Heuristic(next, goal, width));
                }
            }
        }
        return false;
    }

    // Binary min-heap of cell indices by f cost. Stale entries are skipped by the Closed check when popped.
    private sealed class MinHeap
    {
        private readonly List<int> _items = new List<int>();
        private readonly List<float> _keys = new List<float>();

        public int Count => _items.Count;

        public void Push(int item, float key)
        {
            _items.Add(item);
            _keys.Add(key);
            int i = _items.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_keys[parent] <= _keys[i])
                    break;
                Swap(i, parent);
                i = parent;
            }
        }

        public int Pop()
        {
            int top = _items[0];
            int last = _items.Count - 1;
            _items[0] = _items[last];
            _keys[0] = _keys[last];
            _items.RemoveAt(last);
            _keys.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int left = i * 2 + 1;
                if (left >= _items.Count)
                    break;
                int smallest = left;
                int right = left + 1;
                if (right < _items.Count && _keys[right] < _keys[left])
                    smallest = right;
                if (_keys[i] <= _keys[smallest])
                    break;
                Swap(i, smallest);
                i = smallest;
            }
            return top;
        }

        private void Swap(int a, int b)
        {
            int item = _items[a];
            _items[a] = _items[b];
            _items[b] = item;
            float key = _keys[a];
            _keys[a] = _keys[b];
            _keys[b] = key;
        }
    }

    private Cell ClassifyWindowCell(Cell[] cells, int index, int width, int minX, int minY)
    {
        if (cells[index] == Cell.Unknown)
            cells[index] = ClassifyCell(new Vector3Int(minX + index % width, minY + index / width, 0));
        return cells[index];
    }

    private static float Heuristic(int from, int to, int width)
    {
        int dx = Mathf.Abs(from % width - to % width);
        int dy = Mathf.Abs(from / width - to / width);
        return Mathf.Max(dx, dy) + 0.4142f * Mathf.Min(dx, dy);
    }

    // Walks the parents back into a list of points from the entry to the spot, then drops every point a
    // straight line can skip, so he walks in long straight legs instead of cell to cell.
    private List<Vector2> BuildPath(Node[] nodes, Cell[] cells, int goal, int width, int minX, int minY, Vector2 entry, Vector2 spot)
    {
        List<int> indices = new List<int>();
        for (int i = goal; i >= 0; i = nodes[i].Parent)
            indices.Add(i);
        indices.Reverse();

        List<Vector2> raw = new List<Vector2>(indices.Count);
        List<bool> rawGreen = new List<bool>(indices.Count);
        for (int i = 0; i < indices.Count; i++)
        {
            Vector3Int cell = new Vector3Int(minX + indices[i] % width, minY + indices[i] / width, 0);
            raw.Add(_green.GetCellCenterWorld(cell));
            rawGreen.Add(cells[indices[i]] == Cell.Green);
        }
        raw[0] = entry;
        raw[raw.Count - 1] = spot;

        List<Vector2> straight = new List<Vector2> { raw[0] };
        int from = 0;
        while (from < raw.Count - 1)
        {
            int to = raw.Count - 1;
            while (to > from + 1 && !IsLineClear(raw[from], raw[to], AnyGreenBetween(rawGreen, from, to)))
                to--;
            straight.Add(raw[to]);
            from = to;
        }
        return straight;
    }

    private static bool AnyGreenBetween(List<bool> green, int from, int to)
    {
        for (int i = from; i <= to; i++)
        {
            if (green[i])
                return true;
        }
        return false;
    }

    // Clear when every cell the line passes over is walkable, and green only where the A* path already
    // crossed green between the same two points.
    private bool IsLineClear(Vector2 a, Vector2 b, bool greenAllowed)
    {
        float length = Vector2.Distance(a, b);
        int samples = Mathf.CeilToInt(length / 0.25f);
        Vector3Int lastCell = new Vector3Int(int.MinValue, int.MinValue, 0);
        for (int i = 1; i < samples; i++)
        {
            Vector2 point = Vector2.Lerp(a, b, (float)i / samples);
            Vector3Int cell = _green.WorldToCell(point);
            if (cell == lastCell)
                continue;
            lastCell = cell;

            Cell kind = ClassifyCell(cell);
            if (kind == Cell.Blocked)
                return false;
            if (kind == Cell.Green && !greenAllowed)
                return false;
        }
        return true;
    }
    #endregion
}
