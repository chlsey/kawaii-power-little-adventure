using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Stage one of the cathedral, after Diablo's: a spine of large rooms joined by a
// wide corridor, then smaller rooms recursively budded off them until the level
// is big enough. A budded room may instead become an arena or a puzzle set room,
// sealed behind the player until its challenge is beaten. Creates no GameObjects.
public class CathedralGenerator : IPredungeonGenerator
{
    private enum SealedKind { None, Arena, Puzzle }

    // Chance that a budded room which has space becomes a sealed room, while more are wanted.
    // Below 1 so they spread through the level instead of filling the first branch.
    private const float SealedChance = 0.35f;

    private readonly CathedralParameters parameters;
    // Treasure room template sizes, x along the doorway wall. Empty carves none.
    private readonly IReadOnlyList<Vector2Int> treasureRoomSizes;
    private readonly int treasureRoomsWanted;
    private int arenasBudded, puzzlesBudded;

    public CathedralGenerator(CathedralParameters parameters, IReadOnlyList<Vector2Int> treasureRoomSizes = null, int treasureRoomsWanted = 0)
    {
        this.parameters = parameters;
        this.treasureRoomSizes = treasureRoomSizes ?? new List<Vector2Int>();
        this.treasureRoomsWanted = treasureRoomsWanted;
    }

    private bool WantsSealed => parameters.ArenaRoomCount > 0 || parameters.PuzzleRoomCount > 0;

    // Null when the spine does not fit the grid or no attempt reached MinWalkableTiles.
    // Layouts with fewer treasure-shaped rooms, arenas or puzzle rooms than wanted are
    // retried, falling back to the first otherwise good one (the one with the most sealed
    // rooms when any are wanted), so asking for too many never fails the dungeon.
    public Predungeon Generate()
    {
        if (parameters.BudSizes == null || parameters.BudSizes.Length == 0)
            return null;

        Predungeon fallback = null;
        int fallbackSealed = 0;
        for (int attempt = 0; attempt < parameters.MaxAttempts; attempt++)
        {
            Predungeon predungeon = new Predungeon(parameters.GridWidth, parameters.GridHeight);
            arenasBudded = puzzlesBudded = 0;

            bool spineAlongX = parameters.SpineAxis == SpineAxis.X
                || (parameters.SpineAxis == SpineAxis.Random && Random.Range(0, 2) == 0);

            // A spine that does not fit will not fit on a retry either.
            if (!PlaceSpine(predungeon, spineAlongX))
                return null;

            // Spine rooms are the first rooms, so budding adds to the list as it goes.
            int spineRooms = predungeon.Rooms.Count;
            for (int i = 0; i < spineRooms; i++)
                Bud(predungeon, i, !spineAlongX);

            if (predungeon.CountFloor() < parameters.MinWalkableTiles)
                continue;

            int puzzles = PlaceLevers(predungeon);
            ChooseBossAndSpawn(predungeon);
            int arenas = KeepSkippableArenas(predungeon);
            if (predungeon.Rooms.Count(room => room.TreasureTemplate >= 0) >= treasureRoomsWanted
                && arenas >= parameters.ArenaRoomCount && puzzles >= parameters.PuzzleRoomCount)
                return predungeon;

            if (fallback == null || arenas + puzzles > fallbackSealed)
            {
                fallback = predungeon;
                fallbackSealed = arenas + puzzles;
            }
        }

        if (fallback != null && WantsSealed && fallbackSealed < parameters.ArenaRoomCount + parameters.PuzzleRoomCount)
            Debug.LogWarning($"Cathedral: only {fallbackSealed} of {parameters.ArenaRoomCount} arenas and {parameters.PuzzleRoomCount} puzzle rooms fit in {parameters.MaxAttempts} attempts.");
        return fallback;
    }

    // Two large rooms and the hall between them, laid end to end and centred on the
    // grid. They share edges with no wall, so they read as one dumbbell-shaped space.
    private bool PlaceSpine(Predungeon predungeon, bool alongX)
    {
        int alongLength = alongX ? predungeon.Width : predungeon.Height;
        int acrossLength = alongX ? predungeon.Height : predungeon.Width;
        int size = parameters.SpineRoomSize;
        int hallLength = parameters.SpineCorridorLength;
        int hallWidth = Mathf.Clamp(parameters.SpineCorridorWidth, 1, size);
        int border = Predungeon.Border;

        int total = 2 * size + hallLength;
        if (total > alongLength - 2 * border || size > acrossLength - 2 * border)
            return false;

        int along = (alongLength - total) / 2;
        int across = (acrossLength - size) / 2;

        AddSpineRoom(predungeon, alongX, along, across, size, size);
        AddSpineRoom(predungeon, alongX, along + size, across + (size - hallWidth) / 2, hallLength, hallWidth);
        AddSpineRoom(predungeon, alongX, along + size + hallLength, across, size, size);

        AddColumns(predungeon, 0);
        AddColumns(predungeon, 2);
        AddColonnade(predungeon, 1, alongX);

        return true;
    }

    // Four free-standing columns, mirrored about the room's centre.
    private void AddColumns(Predungeon predungeon, int roomIndex)
    {
        RectInt room = predungeon.Rooms[roomIndex].Rect;
        int inset = Mathf.Clamp(parameters.ColumnInset, 1, (Mathf.Min(room.width, room.height) - 1) / 2);
        HashSet<Vector2Int> cells = new HashSet<Vector2Int>
        {
            new Vector2Int(room.xMin + inset, room.yMin + inset),
            new Vector2Int(room.xMax - 1 - inset, room.yMin + inset),
            new Vector2Int(room.xMin + inset, room.yMax - 1 - inset),
            new Vector2Int(room.xMax - 1 - inset, room.yMax - 1 - inset)
        };

        foreach (Vector2Int cell in cells)
        {
            predungeon.Features.Add(new PreFeature
            {
                Kind = PreFeatureKind.Column,
                Position = new Vector2(cell.x, cell.y),
                Room = roomIndex
            });
        }
    }

    // Two rows of arches running the length of the hall, side by side with no gaps.
    private void AddColonnade(Predungeon predungeon, int hallIndex, bool alongX)
    {
        RectInt hall = predungeon.Rooms[hallIndex].Rect;
        int length = alongX ? hall.width : hall.height;
        int width = alongX ? hall.height : hall.width;
        int alongStart = alongX ? hall.xMin : hall.yMin;
        int acrossStart = alongX ? hall.yMin : hall.xMin;

        int span = Mathf.Max(1, parameters.ColonnadeSpacing);
        int inset = Mathf.Clamp(parameters.ColonnadeInset, 0, (width - 1) / 2);
        HashSet<int> rows = new HashSet<int> { acrossStart + inset, acrossStart + width - 1 - inset };

        for (int offset = 0; offset + span <= length; offset += span)
        {
            // The middle of the tiles the arch covers.
            float along = alongStart + offset + (span - 1) / 2f;

            foreach (int row in rows)
            {
                predungeon.Features.Add(new PreFeature
                {
                    Kind = PreFeatureKind.Arch,
                    Position = alongX ? new Vector2(along, row) : new Vector2(row, along),
                    Room = hallIndex,
                    Span = span,
                    AlongX = alongX
                });
            }
        }
    }

    private static void AddSpineRoom(Predungeon predungeon, bool alongX, int along, int across, int alongSize, int acrossSize)
    {
        RectInt rect = alongX
            ? new RectInt(along, across, alongSize, acrossSize)
            : new RectInt(across, along, acrossSize, alongSize);

        predungeon.CarveRect(rect);
        predungeon.Rooms.Add(new PreRoom(rect) { IsSpine = true });
    }

    // Diablo's L5roomGen, with a wall between rooms. Places a new room beyond the
    // middle of each end of the room along the current axis, when the space is free,
    // then buds from each room it added along the other axis. Each new room is
    // separated from its parent by one solid tile, with a doorway cut through it.
    // A new room may instead take a treasure template's shape, turned to face its parent,
    // or become a square arena or puzzle set room. Sealed rooms bud on like any other, so
    // the rooms beyond one form a branch the player reaches through it.
    private void Bud(Predungeon predungeon, int roomIndex, bool alongX)
    {
        RectInt room = predungeon.Rooms[roomIndex].Rect;

        if (Random.Range(0f, 1f) < parameters.AxisSwitchChance)
            alongX = !alongX;

        Vector2Int size = new Vector2Int(RandomBudSize(), RandomBudSize());
        List<int> added = new List<int>();

        for (int side = -1; side <= 1; side += 2)
        {
            int template = RollTreasureTemplate();
            SealedKind kind = template < 0 ? RollSealed() : SealedKind.None;
            Vector2Int budSize = template >= 0 ? TemplateFootprint(template, alongX)
                : kind == SealedKind.Arena ? Vector2Int.one * parameters.ArenaRoomSize
                : kind == SealedKind.Puzzle ? Vector2Int.one * PuzzleSize
                : size;
            RectInt rect = BudRect(room, alongX, side, budSize);

            // A template or sealed room too big for the space still leaves room for an ordinary bud.
            if ((template >= 0 || kind != SealedKind.None) && !Fits(predungeon, rect))
            {
                template = -1;
                kind = SealedKind.None;
                rect = BudRect(room, alongX, side, size);
            }

            if (!Fits(predungeon, rect))
                continue;

            added.Add(predungeon.Rooms.Count);
            predungeon.CarveRect(rect);
            predungeon.Rooms.Add(new PreRoom(rect)
            {
                TreasureTemplate = template,
                EntrySide = alongX ? new Vector2Int(-side, 0) : new Vector2Int(0, -side),
                Sealed = kind != SealedKind.None,
                SetPuzzle = kind == SealedKind.Puzzle,
            });
            if (kind == SealedKind.Arena) arenasBudded++;
            if (kind == SealedKind.Puzzle) puzzlesBudded++;
            CarveDoorway(predungeon, roomIndex, room, rect, alongX, side);
        }

        foreach (int index in added)
            Bud(predungeon, index, !alongX);
    }

    private int PuzzleSize => Mathf.Max(5, parameters.PuzzleRoomSize);

    // Whether the next budded room should be sealed, and as what. Draws nothing once no more
    // are wanted, so levels without arenas or puzzle rooms keep their seeds.
    private SealedKind RollSealed()
    {
        bool arena = arenasBudded < parameters.ArenaRoomCount;
        bool puzzle = puzzlesBudded < parameters.PuzzleRoomCount;
        if (!arena && !puzzle)
            return SealedKind.None;
        if (Random.Range(0f, 1f) >= SealedChance)
            return SealedKind.None;
        if (arena && puzzle)
            return Random.Range(0, 2) == 0 ? SealedKind.Arena : SealedKind.Puzzle;
        return arena ? SealedKind.Arena : SealedKind.Puzzle;
    }

    // Once every room is budded, puts each puzzle room's lever one tile in from its walls and off every
    // row or column a doorway opens onto, so it never stands in the way through. A room with no such
    // tile becomes an ordinary room. Returns the puzzle rooms kept.
    private static int PlaceLevers(Predungeon predungeon)
    {
        int kept = 0;
        foreach (PreRoom room in predungeon.Rooms)
        {
            if (!room.SetPuzzle)
                continue;

            RectInt rect = room.Rect;
            HashSet<int> doorColumns = new HashSet<int>(), doorRows = new HashSet<int>();
            for (int x = rect.xMin; x < rect.xMax; x++)
            {
                if (predungeon.IsFloor(new Vector2Int(x, rect.yMin - 1)) || predungeon.IsFloor(new Vector2Int(x, rect.yMax)))
                    doorColumns.Add(x);
            }
            for (int y = rect.yMin; y < rect.yMax; y++)
            {
                if (predungeon.IsFloor(new Vector2Int(rect.xMin - 1, y)) || predungeon.IsFloor(new Vector2Int(rect.xMax, y)))
                    doorRows.Add(y);
            }

            List<Vector2Int> cells = new List<Vector2Int>();
            for (int x = rect.xMin + 1; x < rect.xMax - 1; x++)
            {
                for (int y = rect.yMin + 1; y < rect.yMax - 1; y++)
                {
                    bool innerRing = x == rect.xMin + 1 || x == rect.xMax - 2 || y == rect.yMin + 1 || y == rect.yMax - 2;
                    if (innerRing && !doorColumns.Contains(x) && !doorRows.Contains(y))
                        cells.Add(new Vector2Int(x, y));
                }
            }

            if (cells.Count == 0)
            {
                room.SetPuzzle = false;
                room.Sealed = false;
                continue;
            }

            room.LeverCell = cells[Random.Range(0, cells.Count)];
            kept++;
        }

        return kept;
    }

    // Keeps the arenas the level can be finished without, in budding order; the others become
    // ordinary rooms. Returns the arenas kept.
    private int KeepSkippableArenas(Predungeon predungeon)
    {
        List<PreRoom> rooms = predungeon.Rooms;
        List<int> arenas = Enumerable.Range(0, rooms.Count).Where(i => rooms[i].Sealed && !rooms[i].SetPuzzle).ToList();
        if (arenas.Count == 0)
            return 0;

        predungeon.LinkRooms();
        HashSet<int> kept = new HashSet<int>();
        foreach (int arena in arenas)
        {
            kept.Add(arena);
            if (Skippable(predungeon, kept))
                continue;
            kept.Remove(arena);
            rooms[arena].Sealed = false;
        }

        return kept.Count;
    }

    // The exit is reachable from the spawn without entering an arena, and so are enough rooms to hold
    // every exit key: RoomRoleAssigner never puts a key in a spine, sealed or treasure-shaped room,
    // nor in or behind an arena or the exit. Puzzle rooms count as open, since their lever opens them.
    private bool Skippable(Predungeon predungeon, HashSet<int> arenas)
    {
        if (predungeon.RoomHops(predungeon.SpawnRoom, arenas)[predungeon.BossRoom] < 0)
            return false;

        int[] hops = predungeon.RoomHops(predungeon.SpawnRoom, new HashSet<int>(arenas) { predungeon.BossRoom });
        List<PreRoom> rooms = predungeon.Rooms;
        int keyRooms = Enumerable.Range(0, rooms.Count).Count(i => hops[i] > 0
            && !rooms[i].IsSpine && !rooms[i].Sealed && rooms[i].TreasureTemplate < 0);
        return keyRooms >= parameters.ExitKeyCount;
    }

    // Cuts the wall tile between parent and child, across the middle of where they overlap.
    private void CarveDoorway(Predungeon predungeon, int parentIndex, RectInt parent, RectInt child, bool alongX, int side)
    {
        int overlapStart = alongX ? Mathf.Max(parent.yMin, child.yMin) : Mathf.Max(parent.xMin, child.xMin);
        int overlapEnd = alongX ? Mathf.Min(parent.yMax, child.yMax) : Mathf.Min(parent.xMax, child.xMax);
        int width = Mathf.Clamp(parameters.DoorwayWidth, 1, overlapEnd - overlapStart);
        int start = overlapStart + (overlapEnd - overlapStart - width) / 2;
        int wall = alongX
            ? (side < 0 ? parent.xMin - 1 : parent.xMax)
            : (side < 0 ? parent.yMin - 1 : parent.yMax);

        PreCorridor doorway = new PreCorridor { StartRoom = parentIndex };
        for (int i = 0; i < width; i++)
        {
            Vector2Int cell = alongX ? new Vector2Int(wall, start + i) : new Vector2Int(start + i, wall);
            if (predungeon.Carve(cell))
                doorway.Cells.Add(cell);
        }

        predungeon.Corridors.Add(doorway);
    }

    private int RandomBudSize()
    {
        return parameters.BudSizes[Random.Range(0, parameters.BudSizes.Length)];
    }

    // The room beyond the given end of the parent, centred on the parent's middle.
    private static RectInt BudRect(RectInt parent, bool alongX, int side, Vector2Int size)
    {
        return alongX
            ? new RectInt(side < 0 ? parent.xMin - 1 - size.x : parent.xMax + 1, parent.y + (parent.height - size.y) / 2, size.x, size.y)
            : new RectInt(parent.x + (parent.width - size.x) / 2, side < 0 ? parent.yMin - 1 - size.y : parent.yMax + 1, size.x, size.y);
    }

    // A treasure template index, or -1 for an ordinary room. Draws nothing when there
    // are no templates, so layouts without treasure rooms keep their seeds.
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

    // Templates are authored with their doorway on a wall along x, so a room budded
    // along x is turned a quarter and its width and height swap.
    private Vector2Int TemplateFootprint(int template, bool alongX)
    {
        Vector2Int size = treasureRoomSizes[template];
        return alongX ? new Vector2Int(size.y, size.x) : size;
    }

    // The room and a one-tile ring around it must be solid, so the only way in is its doorway.
    private static bool Fits(Predungeon predungeon, RectInt rect)
    {
        int border = Predungeon.Border;
        return rect.xMin >= border && rect.yMin >= border
            && rect.xMax <= predungeon.Width - border && rect.yMax <= predungeon.Height - border
            && predungeon.IsSolid(new RectInt(rect.x - 1, rect.y - 1, rect.width + 2, rect.height + 2));
    }

    // The boss gets the largest room that is not a spine room, since those stay open
    // set pieces; the player starts in the room farthest from it. Neither is ever a
    // sealed room.
    private static void ChooseBossAndSpawn(Predungeon predungeon)
    {
        List<PreRoom> rooms = predungeon.Rooms;
        List<int> pool = Enumerable.Range(0, rooms.Count).Where(i => !rooms[i].IsSpine && !rooms[i].Sealed).ToList();
        if (pool.Count == 0)
            pool = Enumerable.Range(0, rooms.Count).Where(i => !rooms[i].Sealed).ToList();

        int largest = pool.Max(i => rooms[i].Rect.width * rooms[i].Rect.height);
        List<int> candidates = pool.Where(i => rooms[i].Rect.width * rooms[i].Rect.height == largest).ToList();

        predungeon.BossRoom = candidates[Random.Range(0, candidates.Count)];
        predungeon.SpawnRoom = FarthestOpenRoom(predungeon, predungeon.BossRoom);
    }

    // Predungeon.FarthestRoomFrom, skipping sealed rooms: the same room when there are none.
    private static int FarthestOpenRoom(Predungeon predungeon, int room)
    {
        int farthest = -1;
        float farthestDistance = 0f;
        for (int other = 0; other < predungeon.Rooms.Count; other++)
        {
            float distance = (predungeon.Rooms[room].Rect.center - predungeon.Rooms[other].Rect.center).sqrMagnitude;
            if (other != room && !predungeon.Rooms[other].Sealed && distance > farthestDistance)
            {
                farthestDistance = distance;
                farthest = other;
            }
        }

        return farthest;
    }
}
