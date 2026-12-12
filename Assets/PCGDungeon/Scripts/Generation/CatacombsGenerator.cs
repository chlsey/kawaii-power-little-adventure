using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Stage one of the catacombs, after Diablo's: rooms placed by recursive subdivision,
// joined by hallways 1 to 3 tiles wide, then extra rooms glued onto walls that face
// empty space ("fill voids") until the level is big enough. Openings are left open;
// the catacombs have no doors. Creates no GameObjects.
public class CatacombsGenerator : IPredungeonGenerator
{
    // A hallway recorded while subdividing and drawn once every room is placed.
    // Direction points from the From room to the To room, which lies wholly on that side.
    private struct Hallway
    {
        public int From;
        public int To;
        public Vector2Int Direction;
    }

    // A wall tile with floor behind it and empty rock in front, where fill voids can glue a room.
    private struct WallSpot
    {
        public Vector2Int Cell;
        public Vector2Int Outward;
    }

    private static readonly Vector2Int[] Steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

    private readonly CatacombsParameters parameters;
    // Treasure room template sizes, x along the doorway wall. Empty carves none.
    private readonly IReadOnlyList<Vector2Int> treasureRoomSizes;
    private readonly int treasureRoomsWanted;
    private readonly List<Hallway> hallways = new List<Hallway>();

    public CatacombsGenerator(CatacombsParameters parameters, IReadOnlyList<Vector2Int> treasureRoomSizes = null, int treasureRoomsWanted = 0)
    {
        this.parameters = parameters;
        this.treasureRoomSizes = treasureRoomSizes ?? new List<Vector2Int>();
        this.treasureRoomsWanted = treasureRoomsWanted;
    }

    // Null when no attempt reached MinFloorTiles. Like the cathedral, layouts with fewer
    // treasure-shaped rooms than wanted are retried, falling back to the first good one.
    public Predungeon Generate()
    {
        if (parameters.MinRoomSize < 1 || parameters.MaxRoomSize < parameters.MinRoomSize)
            return null;

        int border = Predungeon.Border;
        Predungeon fallback = null;

        for (int attempt = 0; attempt < parameters.MaxAttempts; attempt++)
        {
            Predungeon predungeon = new Predungeon(parameters.GridWidth, parameters.GridHeight);
            hallways.Clear();

            CreateRoom(predungeon, new RectInt(border, border, predungeon.Width - 2 * border, predungeon.Height - 2 * border), -1, Vector2Int.zero);
            if (predungeon.Rooms.Count < 2)
                continue;

            foreach (Hallway hallway in hallways)
                DrawHallway(predungeon, hallway);

            // Diablo's clean-up: rock touching a hallway or room becomes its wall.
            predungeon.WallOffFloor();
            // Before fill voids, so glued rooms cannot open new ways into a sealed-room candidate.
            MarkSealedCandidates(predungeon);
            FillVoids(predungeon);

            if (predungeon.CountFloor() < parameters.MinFloorTiles || !IsConnected(predungeon))
                continue;

            ChooseBossAndSpawn(predungeon);
            int sealedRooms = ChooseSealedRooms(predungeon);
            if (predungeon.Rooms.Count(room => room.TreasureTemplate >= 0) >= treasureRoomsWanted
                && sealedRooms >= parameters.SealedRoomCount)
                return predungeon;

            if (fallback == null)
                fallback = predungeon;
        }

        return fallback;
    }

    // Diablo's CreateRoom: places a room somewhere in area, records a hallway back to
    // the room it was subdivided from, then recurses into the four strips of area
    // around it, kept RoomSpacing tiles from it. A treasure-shaped room stops there,
    // so its hallway is its only way in.
    private void CreateRoom(Predungeon predungeon, RectInt area, int origin, Vector2Int direction)
    {
        int min = parameters.MinRoomSize;
        if (area.width < min || area.height < min)
            return;

        int template = origin >= 0 ? RollTreasureTemplate() : -1;
        Vector2Int size = Vector2Int.zero;
        if (template >= 0)
        {
            size = TemplateFootprint(template, direction.x != 0);
            // A template too big for the space still leaves room for an ordinary room.
            if (size.x > area.width || size.y > area.height)
                template = -1;
        }
        if (template < 0)
            size = new Vector2Int(RandomRoomSize(area.width), RandomRoomSize(area.height));

        RectInt rect = new RectInt(
            Random.Range(area.xMin, area.xMax - size.x + 1),
            Random.Range(area.yMin, area.yMax - size.y + 1),
            size.x, size.y);

        int index = predungeon.Rooms.Count;
        predungeon.CarveRect(rect);
        predungeon.Rooms.Add(new PreRoom(rect) { TreasureTemplate = template, EntrySide = -direction });
        if (origin >= 0)
            hallways.Add(new Hallway { From = origin, To = index, Direction = direction });

        if (template >= 0)
            return;

        // Left and right strips run the area's full height; the strips above and below
        // only span the room, so no two strips overlap.
        int gap = Mathf.Max(1, parameters.RoomSpacing);
        CreateRoom(predungeon, new RectInt(area.xMin, area.yMin, rect.xMin - gap - area.xMin, area.height), index, Vector2Int.left);
        CreateRoom(predungeon, new RectInt(rect.xMax + gap, area.yMin, area.xMax - rect.xMax - gap, area.height), index, Vector2Int.right);
        CreateRoom(predungeon, new RectInt(rect.xMin, area.yMin, rect.width, rect.yMin - gap - area.yMin), index, Vector2Int.down);
        CreateRoom(predungeon, new RectInt(rect.xMin, rect.yMax + gap, rect.width, area.yMax - rect.yMax - gap), index, Vector2Int.up);
    }

    private int RandomRoomSize(int space)
    {
        return Random.Range(parameters.MinRoomSize, Mathf.Min(parameters.MaxRoomSize, space) + 1);
    }

    // Joins a random tile on each room's facing side with a Z-shaped path: out of one
    // room, across the gap between them, and into the other. A treasure room is entered
    // through the middle of its facing side by a 1-wide hallway, matching its prefab's doorway.
    private void DrawHallway(Predungeon predungeon, Hallway hallway)
    {
        PreRoom fromRoom = predungeon.Rooms[hallway.From];
        PreRoom toRoom = predungeon.Rooms[hallway.To];
        RectInt from = fromRoom.Rect;
        RectInt to = toRoom.Rect;
        Vector2Int dir = hallway.Direction;
        bool horizontal = dir.x != 0;
        bool intoTemplate = toRoom.TreasureTemplate >= 0;

        // Across: the axis the hallway travels; along: the axis of the two facing sides.
        int sign = horizontal ? dir.x : dir.y;
        int fromEdge = horizontal ? (sign > 0 ? from.xMax - 1 : from.xMin) : (sign > 0 ? from.yMax - 1 : from.yMin);
        int toEdge = horizontal ? (sign > 0 ? to.xMin : to.xMax - 1) : (sign > 0 ? to.yMin : to.yMax - 1);
        int fromMin = horizontal ? from.yMin : from.xMin, fromMax = horizontal ? from.yMax : from.xMax;
        int toMin = horizontal ? to.yMin : to.xMin, toMax = horizontal ? to.yMax : to.xMax;

        int width = intoTemplate ? 1 : Random.Range(1, Mathf.Max(1, parameters.MaxHallwayWidth) + 1);
        width = Mathf.Min(width, fromMax - fromMin, toMax - toMin);

        int startAlong = PickAlong(fromMin, fromMax, width);
        int endAlong = intoTemplate ? toMin + (toMax - toMin - 1) / 2 : PickAlong(toMin, toMax, width);
        Vector2Int doorway = Cell(horizontal, toEdge - sign, endAlong);

        // The turn can be anywhere in the gap between the rooms. Prefer one that keeps
        // every treasure room down to its single doorway.
        List<Vector2Int> best = null;
        List<int> bestCrossed = null;
        List<int> turns = new List<int>();
        for (int across = fromEdge + sign; across != toEdge; across += sign)
            turns.Add(across);
        Shuffle(turns);

        foreach (int turn in turns)
        {
            List<Vector2Int> cells = PathCells(horizontal, fromEdge, turn, toEdge, startAlong, endAlong, width, predungeon);
            List<int> crossed = CrossedTemplates(predungeon, cells, hallway.To, doorway);
            if (best == null || crossed.Count < bestCrossed.Count)
            {
                best = cells;
                bestCrossed = crossed;
            }
            if (crossed.Count == 0)
                break;
        }

        if (best == null)
            return;

        // A treasure room the hallway had to cut into gains a second way in, so it
        // becomes an ordinary room.
        foreach (int room in bestCrossed)
            predungeon.Rooms[room].TreasureTemplate = -1;

        PreCorridor corridor = new PreCorridor { StartRoom = hallway.From };
        foreach (Vector2Int cell in best)
        {
            if (predungeon.Carve(cell))
                corridor.Cells.Add(cell);
        }
        predungeon.Corridors.Add(corridor);
    }

    // A start for a hallway of the given width whose tiles all lie on [min, max).
    private static int PickAlong(int min, int max, int width)
    {
        return Random.Range(min + (width - 1) / 2, max - width / 2);
    }

    private static Vector2Int Cell(bool horizontal, int across, int along)
    {
        return horizontal ? new Vector2Int(across, along) : new Vector2Int(along, across);
    }

    // The tiles of a Z: along startAlong to the turn, across to endAlong, then on to
    // toEdge, each widened into a width-by-width square. Tiles that would come closer
    // to the grid edge than Predungeon.Border are dropped.
    private static List<Vector2Int> PathCells(bool horizontal, int fromEdge, int turn, int toEdge, int startAlong, int endAlong, int width, Predungeon predungeon)
    {
        List<Vector2Int> spine = new List<Vector2Int>();
        int step = turn > fromEdge ? 1 : -1;
        for (int across = fromEdge; across != turn; across += step)
            spine.Add(Cell(horizontal, across, startAlong));
        int alongStep = endAlong >= startAlong ? 1 : -1;
        for (int along = startAlong; along != endAlong; along += alongStep)
            spine.Add(Cell(horizontal, turn, along));
        for (int across = turn; across != toEdge + step; across += step)
            spine.Add(Cell(horizontal, across, endAlong));

        HashSet<Vector2Int> cells = new HashSet<Vector2Int>();
        int low = -(width - 1) / 2, high = width / 2;
        int border = Predungeon.Border;
        foreach (Vector2Int cell in spine)
        {
            for (int dx = low; dx <= high; dx++)
            {
                for (int dy = low; dy <= high; dy++)
                {
                    Vector2Int brushed = cell + new Vector2Int(dx, dy);
                    if (brushed.x >= border && brushed.y >= border && brushed.x < predungeon.Width - border && brushed.y < predungeon.Height - border)
                        cells.Add(brushed);
                }
            }
        }

        return cells.ToList();
    }

    // Treasure-shaped rooms the path would open up: it touches their wall ring anywhere
    // except the destination's own doorway.
    private static List<int> CrossedTemplates(Predungeon predungeon, List<Vector2Int> cells, int destination, Vector2Int doorway)
    {
        List<int> crossed = new List<int>();
        for (int i = 0; i < predungeon.Rooms.Count; i++)
        {
            PreRoom room = predungeon.Rooms[i];
            if (room.TreasureTemplate < 0)
                continue;

            RectInt ring = Inflate(room.Rect, 1);
            foreach (Vector2Int cell in cells)
            {
                if (!ring.Contains(cell))
                    continue;
                if (i == destination && (room.Rect.Contains(cell) || cell == doorway))
                    continue;

                crossed.Add(i);
                break;
            }
        }

        return crossed;
    }

    // Diablo's fill voids: glues rooms onto walls that face empty rock until the level
    // has MinFloorTiles of floor or the attempts run out. Each new room knocks out every
    // wall tile it shares with existing floor, so it opens straight onto it.
    private void FillVoids(Predungeon predungeon)
    {
        if (parameters.MinVoidRoomSize < 1)
            return;

        List<WallSpot> spots = FindWallSpots(predungeon);
        int floor = predungeon.CountFloor();

        for (int attempt = 0; attempt < parameters.FillVoidAttempts && spots.Count > 0 && floor < parameters.MinFloorTiles; attempt++)
        {
            WallSpot spot = spots[Random.Range(0, spots.Count)];
            if (TryGlueRoom(predungeon, spot))
            {
                spots = FindWallSpots(predungeon);
                floor = predungeon.CountFloor();
            }
        }
    }

    private static List<WallSpot> FindWallSpots(Predungeon predungeon)
    {
        List<RectInt> protectedRings = TemplateRings(predungeon);
        List<WallSpot> spots = new List<WallSpot>();

        for (int x = 0; x < predungeon.Width; x++)
        {
            for (int y = 0; y < predungeon.Height; y++)
            {
                Vector2Int cell = new Vector2Int(x, y);
                if (!predungeon.IsWall(cell) || protectedRings.Any(ring => ring.Contains(cell)))
                    continue;

                foreach (Vector2Int step in Steps)
                {
                    if (predungeon.IsFloor(cell - step) && predungeon.Get(cell + step) == PreTile.Solid)
                        spots.Add(new WallSpot { Cell = cell, Outward = step });
                }
            }
        }

        return spots;
    }

    // Tries a random size first, then shrinks towards the minimum until the room fits.
    private bool TryGlueRoom(Predungeon predungeon, WallSpot spot)
    {
        int min = parameters.MinVoidRoomSize;
        int width = Random.Range(min, Mathf.Max(min, parameters.MaxVoidRoomWidth) + 1);
        int depth = Random.Range(min, Mathf.Max(min, parameters.MaxVoidRoomDepth) + 1);
        Vector2Int along = new Vector2Int(Mathf.Abs(spot.Outward.y), Mathf.Abs(spot.Outward.x));

        while (true)
        {
            int offset = Random.Range(0, width);
            Vector2Int first = spot.Cell + spot.Outward - along * offset;
            Vector2Int last = spot.Cell + spot.Outward * depth + along * (width - 1 - offset);
            Vector2Int corner = Vector2Int.Min(first, last);
            RectInt rect = new RectInt(corner, Vector2Int.Max(first, last) - corner + Vector2Int.one);

            if (FitsVoid(predungeon, rect))
            {
                GlueRoom(predungeon, rect);
                return true;
            }

            if (width == min && depth == min)
                return false;
            width = Mathf.Max(min, width - 1);
            depth = Mathf.Max(min, depth - 1);
        }
    }

    // The room must be untouched rock inside the border, its ring may hold walls but
    // no floor, and it must stay clear of treasure rooms' walls.
    private static bool FitsVoid(Predungeon predungeon, RectInt rect)
    {
        int border = Predungeon.Border;
        if (rect.xMin < border || rect.yMin < border || rect.xMax > predungeon.Width - border || rect.yMax > predungeon.Height - border)
            return false;

        if (!predungeon.IsSolid(rect))
            return false;

        RectInt ring = Inflate(rect, 1);
        foreach (Vector2Int cell in ring.allPositionsWithin)
        {
            if (!rect.Contains(cell) && predungeon.IsFloor(cell))
                return false;
        }

        return !TemplateRings(predungeon).Any(protectedRing => protectedRing.Overlaps(ring));
    }

    private static void GlueRoom(Predungeon predungeon, RectInt rect)
    {
        int index = predungeon.Rooms.Count;
        predungeon.CarveRect(rect);
        predungeon.Rooms.Add(new PreRoom(rect));

        // Knock out each wall tile of the ring with floor on its far side. Corners are
        // left standing, since they only touch floor diagonally.
        PreCorridor opening = new PreCorridor { StartRoom = index };
        foreach (Vector2Int cell in Inflate(rect, 1).allPositionsWithin)
        {
            bool left = cell.x == rect.xMin - 1, right = cell.x == rect.xMax;
            bool below = cell.y == rect.yMin - 1, above = cell.y == rect.yMax;
            if ((left || right) == (below || above))
                continue; // Inside the room, or a corner.

            Vector2Int outward = left ? Vector2Int.left : right ? Vector2Int.right : below ? Vector2Int.down : Vector2Int.up;
            if (predungeon.IsWall(cell) && predungeon.IsFloor(cell + outward) && predungeon.Carve(cell))
                opening.Cells.Add(cell);
        }

        if (opening.Cells.Count > 0)
            predungeon.Corridors.Add(opening);

        predungeon.WallAround(rect);
    }

    // Wall rings fill voids must leave alone: treasure-shaped rooms and sealed-room candidates.
    private static List<RectInt> TemplateRings(Predungeon predungeon)
    {
        return predungeon.Rooms.Where(room => room.TreasureTemplate >= 0 || room.Sealed).Select(room => Inflate(room.Rect, 1)).ToList();
    }

    // Marks every ordinary room big enough to fight in with one or two doorways as a candidate.
    // Hallways are all drawn by now, and fill voids keeps off the candidates' walls, so their
    // doorways stay as counted. Draws nothing, and marks nothing when no sealed room is wanted.
    private void MarkSealedCandidates(Predungeon predungeon)
    {
        if (parameters.SealedRoomCount <= 0)
            return;

        int min = parameters.SealedRoomMinSize;
        foreach (PreRoom room in predungeon.Rooms)
        {
            int doorways = Doorways(predungeon, room.Rect);
            room.Sealed = room.TreasureTemplate < 0 && room.Rect.width >= min && room.Rect.height >= min
                && doorways >= 1 && doorways <= 2;
        }
    }

    // Runs of floor just outside the room's sides; corners only touch floor diagonally.
    public static int Doorways(Predungeon predungeon, RectInt rect)
    {
        int runs = 0;
        for (int side = 0; side < 4; side++)
        {
            bool vertical = side < 2;
            int first = vertical ? rect.yMin : rect.xMin;
            int end = vertical ? rect.yMax : rect.xMax;
            int fixedCell = side == 0 ? rect.xMin - 1 : side == 1 ? rect.xMax : side == 2 ? rect.yMin - 1 : rect.yMax;
            bool inRun = false;
            for (int cell = first; cell < end; cell++)
            {
                Vector2Int outside = vertical ? new Vector2Int(fixedCell, cell) : new Vector2Int(cell, fixedCell);
                bool opening = predungeon.IsFloor(outside);
                if (opening && !inRun)
                    runs++;
                inRun = opening;
            }
        }

        return runs;
    }

    // Seals up to SealedRoomCount candidates, two-doorway rooms first, keeping only those the level can be
    // finished without (Skippable): a sealed room is a side challenge, or the gate to an optional
    // branch, never on the way to the exit or a key. The spawn and exit are never sealed. Returns the count.
    private int ChooseSealedRooms(Predungeon predungeon)
    {
        if (parameters.SealedRoomCount <= 0)
            return 0;

        List<PreRoom> rooms = predungeon.Rooms;
        List<int> candidates = Enumerable.Range(0, rooms.Count)
            .Where(i => rooms[i].Sealed && i != predungeon.SpawnRoom && i != predungeon.BossRoom).ToList();
        foreach (PreRoom room in rooms)
            room.Sealed = false;

        Shuffle(candidates);
        // Rooms with an entrance and a separate exit first; dead ends only when those run out.
        // OrderBy is stable, so each group keeps its shuffled order.
        candidates = candidates.OrderBy(i => Doorways(predungeon, rooms[i].Rect) == 2 ? 0 : 1).ToList();
        predungeon.LinkRooms();
        HashSet<int> chosen = new HashSet<int>();
        foreach (int candidate in candidates)
        {
            if (chosen.Count >= parameters.SealedRoomCount)
                break;
            chosen.Add(candidate);
            if (!Skippable(predungeon, chosen))
                chosen.Remove(candidate);
        }

        foreach (int room in chosen)
            rooms[room].Sealed = true;
        return chosen.Count;
    }

    // The level can be finished without entering a blocked room: the exit is reachable from the spawn,
    // and so are enough ordinary rooms for every exit key (RoomRoleAssigner never puts a key in or
    // behind a sealed room). Rooms behind a sealed room form an optional branch.
    private bool Skippable(Predungeon predungeon, HashSet<int> blocked)
    {
        if (!Reached(predungeon, blocked)[predungeon.BossRoom])
            return false;
        // Keys are never placed behind the exit either.
        bool[] seen = Reached(predungeon, new HashSet<int>(blocked) { predungeon.BossRoom });
        int keyRooms = Enumerable.Range(0, seen.Length).Count(i => seen[i] && i != predungeon.SpawnRoom
            && predungeon.Rooms[i].TreasureTemplate < 0);
        return keyRooms >= parameters.ExitKeyCount;
    }

    // Rooms reachable from the spawn without entering a blocked room.
    private static bool[] Reached(Predungeon predungeon, HashSet<int> blocked)
    {
        bool[] seen = new bool[predungeon.Rooms.Count];
        Queue<int> open = new Queue<int>();
        seen[predungeon.SpawnRoom] = true;
        open.Enqueue(predungeon.SpawnRoom);
        while (open.Count > 0)
        {
            int room = open.Dequeue();
            foreach (int next in predungeon.RoomLinks[room])
            {
                if (seen[next] || blocked.Contains(next))
                    continue;
                seen[next] = true;
                open.Enqueue(next);
            }
        }

        return seen;
    }

    private static RectInt Inflate(RectInt rect, int by)
    {
        return new RectInt(rect.x - by, rect.y - by, rect.width + 2 * by, rect.height + 2 * by);
    }

    // Every floor tile can be walked to from the first room.
    private static bool IsConnected(Predungeon predungeon)
    {
        Vector2Int start = predungeon.Rooms[0].MidPoints[0];
        bool[,] reached = predungeon.Reachable(start);
        int count = 0;
        foreach (bool cell in reached)
        {
            if (cell)
                count++;
        }

        return count == predungeon.CountFloor();
    }

    // The boss gets the largest room that is not treasure-shaped, and the player starts
    // in the ordinary room farthest from it.
    private static void ChooseBossAndSpawn(Predungeon predungeon)
    {
        List<PreRoom> rooms = predungeon.Rooms;
        List<int> pool = Enumerable.Range(0, rooms.Count).Where(i => rooms[i].TreasureTemplate < 0).ToList();
        if (pool.Count == 0)
            pool = Enumerable.Range(0, rooms.Count).ToList();

        int largest = pool.Max(i => rooms[i].Rect.width * rooms[i].Rect.height);
        List<int> candidates = pool.Where(i => rooms[i].Rect.width * rooms[i].Rect.height == largest).ToList();
        predungeon.BossRoom = candidates[Random.Range(0, candidates.Count)];

        Vector2 bossCentre = rooms[predungeon.BossRoom].Rect.center;
        predungeon.SpawnRoom = pool.Count > 1
            ? pool.Where(i => i != predungeon.BossRoom).OrderByDescending(i => (rooms[i].Rect.center - bossCentre).sqrMagnitude).First()
            : predungeon.FarthestRoomFrom(predungeon.BossRoom);
    }

    // A treasure template index, or -1 for an ordinary room. Draws nothing when there
    // are no templates.
    private int RollTreasureTemplate()
    {
        if (treasureRoomSizes.Count == 0 || parameters.TreasureRoomChance <= 0f)
            return -1;

        if (Random.Range(0f, 1f) >= parameters.TreasureRoomChance)
            return -1;

        int template = Random.Range(0, treasureRoomSizes.Count);
        Vector2Int size = treasureRoomSizes[template];
        return size.x > 0 && size.y > 0 ? template : -1;
    }

    // Templates are authored with their doorway on a wall along x, so a room entered
    // along x is turned a quarter and its width and height swap.
    private Vector2Int TemplateFootprint(int template, bool enteredAlongX)
    {
        Vector2Int size = treasureRoomSizes[template];
        return enteredAlongX ? new Vector2Int(size.y, size.x) : size;
    }

    private static void Shuffle(List<int> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
