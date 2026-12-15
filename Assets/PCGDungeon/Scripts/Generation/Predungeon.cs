using System.Collections.Generic;
using UnityEngine;

// Stage one's output: what each tile is, before any tile prefab is chosen.
// The grid starts entirely solid and generators carve floor out of it;
// Generator.BuildTiles then turns the result into room and corridor objects.
public enum PreTile : byte
{
    // Untouched rock.
    Solid,
    Floor,
    // Rock a generator has marked as a room's or hallway's wall, for layouts whose
    // rules need to know where walls are (e.g. gluing new rooms onto an existing
    // wall). Not walkable, like Solid. Generators that never write it get the same
    // walls as before, since stage two still puts walls next to every floor tile.
    Wall
}

public class PreRoom
{
    public RectInt Rect;
    // Spine rooms are the large open rooms a cathedral is built around.
    public bool IsSpine;
    // Set by RoomRoleAssigner once the layout is final.
    public RoomType Role = RoomType.Normal;
    // Index into the treasure room templates when the room was carved to one's
    // fixed shape, else -1. Only these rooms can become treasure rooms.
    public int TreasureTemplate = -1;
    // Points out of the room through its doorway, toward the room it budded from,
    // so stage two can turn a template to face it. Zero for rooms that did not bud.
    public Vector2Int EntrySide;
    // A Catacombs or Cathedral room whose doorways close behind the player until its challenge is
    // beaten: an optional arena, or a puzzle set room (SetPuzzle).
    public bool Sealed;
    // A puzzle set room: fixed size and a lever on LeverCell, off every straight line through its
    // doorways. In the Catacombs, exactly two 1-tile doorways on opposite sides. Always Sealed too.
    public bool SetPuzzle;
    public Vector2Int LeverCell;

    // The tiles corridors start and end on: one tile for an odd tile count and two
    // for an even one, as close to the centre as the grid allows.
    public List<Vector2Int> MidPoints = new List<Vector2Int>();

    public PreRoom(RectInt rect)
    {
        Rect = rect;

        int centreX = rect.x + rect.width / 2;
        int centreY = rect.y + rect.height / 2;
        MidPoints.Add(new Vector2Int(centreX, centreY));

        if (rect.width % 2 == 0)
            MidPoints.Add(new Vector2Int(centreX - 1, centreY));
        else if (rect.height % 2 == 0)
            MidPoints.Add(new Vector2Int(centreX, centreY - 1));
    }
}

public enum PreFeatureKind
{
    Column,
    Arch
}

// A decoration the layout asks for. Positions are in tile coordinates, where
// tile centres are whole numbers, so an arch between two tiles sits on a half.
public class PreFeature
{
    public PreFeatureKind Kind;
    public Vector2 Position;
    // The room that owns the tile it stands on.
    public int Room;

    // Arches only: how many tiles it spans, and whether it spans along the x axis.
    public int Span = 1;
    public bool AlongX;

    // The tiles it stands over.
    public IEnumerable<Vector2Int> Cells
    {
        get
        {
            int count = Kind == PreFeatureKind.Arch ? Span : 1;
            for (int i = 0; i < count; i++)
            {
                float offset = i - (count - 1) / 2f;
                Vector2 centre = Position + (AlongX ? new Vector2(offset, 0) : new Vector2(0, offset));
                yield return new Vector2Int(Mathf.RoundToInt(centre.x), Mathf.RoundToInt(centre.y));
            }
        }
    }
}

// The floor one corridor carved, leaving out tiles that were already walkable.
public class PreCorridor
{
    public int StartRoom;
    public List<Vector2Int> Cells = new List<Vector2Int>();
}

public class Predungeon
{
    // Walls reach up to two tiles past a floor tile, so floor stays off the grid edge.
    public const int Border = 3;

    private static readonly Vector2Int[] Steps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

    public readonly int Width;
    public readonly int Height;
    public readonly List<PreRoom> Rooms = new List<PreRoom>();
    public readonly List<PreCorridor> Corridors = new List<PreCorridor>();
    public readonly List<PreFeature> Features = new List<PreFeature>();

    // Doorway tiles a locked exit room needs doors on, set by RoomRoleAssigner when
    // the exit needs a key. Empty when it does not.
    public readonly List<Vector2Int> ExitEntrances = new List<Vector2Int>();

    public int BossRoom = -1;
    // The room farthest from the boss room, or -1 when there is only one room.
    public int SpawnRoom = -1;

    private readonly PreTile[,] tiles;

    // The rooms each room can walk to directly, built by LinkRooms: floor joins
    // them without passing through a third room.
    public List<int>[] RoomLinks { get; private set; }

    public Predungeon(int width, int height)
    {
        Width = width;
        Height = height;
        tiles = new PreTile[width, height];
    }

    public bool InBounds(Vector2Int cell)
    {
        return cell.x >= 0 && cell.x < Width && cell.y >= 0 && cell.y < Height;
    }

    // Outside the grid reads as Solid.
    public PreTile Get(Vector2Int cell)
    {
        return InBounds(cell) ? tiles[cell.x, cell.y] : PreTile.Solid;
    }

    public void Set(Vector2Int cell, PreTile tile)
    {
        tiles[cell.x, cell.y] = tile;
    }

    public bool IsFloor(Vector2Int cell)
    {
        return Get(cell) == PreTile.Floor;
    }

    public bool IsWall(Vector2Int cell)
    {
        return Get(cell) == PreTile.Wall;
    }

    // True if every tile of the rect (the part inside the grid) is untouched rock:
    // nothing carved or walled there yet.
    public bool IsSolid(RectInt rect)
    {
        for (int x = Mathf.Max(rect.xMin, 0); x < Mathf.Min(rect.xMax, Width); x++)
        {
            for (int y = Mathf.Max(rect.yMin, 0); y < Mathf.Min(rect.yMax, Height); y++)
            {
                if (tiles[x, y] != PreTile.Solid)
                    return false;
            }
        }

        return true;
    }

    public void CarveRect(RectInt rect)
    {
        for (int x = rect.xMin; x < rect.xMax; x++)
        {
            for (int y = rect.yMin; y < rect.yMax; y++)
                tiles[x, y] = PreTile.Floor;
        }
    }

    public int CountFloor()
    {
        return Count(PreTile.Floor);
    }

    public int Count(PreTile kind)
    {
        int count = 0;
        foreach (PreTile tile in tiles)
        {
            if (tile == kind)
                count++;
        }

        return count;
    }

    // Marks the ring of tiles around rect as wall, leaving floor alone so an existing
    // opening through the ring stays open.
    public void WallAround(RectInt rect)
    {
        for (int x = rect.xMin - 1; x <= rect.xMax; x++)
        {
            for (int y = rect.yMin - 1; y <= rect.yMax; y++)
            {
                Vector2Int cell = new Vector2Int(x, y);
                bool ring = x == rect.xMin - 1 || x == rect.xMax || y == rect.yMin - 1 || y == rect.yMax;
                if (ring && InBounds(cell) && tiles[x, y] == PreTile.Solid)
                    tiles[x, y] = PreTile.Wall;
            }
        }
    }

    // Marks every solid tile touching floor, diagonals included, as wall: the same
    // tiles stage two puts wall models on.
    public void WallOffFloor()
    {
        List<Vector2Int> walls = new List<Vector2Int>();
        for (int x = 0; x < Width; x++)
        {
            for (int y = 0; y < Height; y++)
            {
                if (tiles[x, y] == PreTile.Solid && TouchesFloor(new Vector2Int(x, y)))
                    walls.Add(new Vector2Int(x, y));
            }
        }

        foreach (Vector2Int cell in walls)
            tiles[cell.x, cell.y] = PreTile.Wall;
    }

    private bool TouchesFloor(Vector2Int cell)
    {
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                if ((dx != 0 || dy != 0) && IsFloor(cell + new Vector2Int(dx, dy)))
                    return true;
            }
        }

        return false;
    }

    // One character per tile, in the classic roguelike style: ' ' solid, '.' floor,
    // '#' wall. The first line is the top of the map (highest y), so it reads like the
    // scene seen from above. For logs and tests; the grid stays the real data.
    public const char SolidChar = ' ';
    public const char FloorChar = '.';
    public const char WallChar = '#';

    public string ToAscii()
    {
        var text = new System.Text.StringBuilder((Width + 1) * Height);
        for (int y = Height - 1; y >= 0; y--)
        {
            for (int x = 0; x < Width; x++)
                text.Append(ToChar(tiles[x, y]));
            if (y > 0)
                text.Append('\n');
        }

        return text.ToString();
    }

    // Reads a map written by ToAscii. Short lines are padded with solid rock; rooms,
    // corridors and roles are not part of the text and start empty.
    public static Predungeon FromAscii(string ascii)
    {
        string[] lines = ascii.Replace("\r", "").Split('\n');
        int width = 0;
        foreach (string line in lines)
            width = Mathf.Max(width, line.Length);

        Predungeon predungeon = new Predungeon(width, lines.Length);
        for (int row = 0; row < lines.Length; row++)
        {
            int y = lines.Length - 1 - row;
            for (int x = 0; x < lines[row].Length; x++)
                predungeon.tiles[x, y] = FromChar(lines[row][x]);
        }

        return predungeon;
    }

    private static char ToChar(PreTile tile)
    {
        switch (tile)
        {
            case PreTile.Floor: return FloorChar;
            case PreTile.Wall: return WallChar;
            default: return SolidChar;
        }
    }

    private static PreTile FromChar(char c)
    {
        switch (c)
        {
            case FloorChar: return PreTile.Floor;
            case WallChar: return PreTile.Wall;
            case SolidChar: return PreTile.Solid;
            default: throw new System.FormatException($"'{c}' is not a predungeon tile.");
        }
    }

    // The room whose centre is farthest from the given room's, or -1 if there is no other room.
    public int FarthestRoomFrom(int room)
    {
        int farthest = -1;
        float farthestDistance = 0f;

        for (int other = 0; other < Rooms.Count; other++)
        {
            float distance = (Rooms[room].Rect.center - Rooms[other].Rect.center).sqrMagnitude;
            if (other != room && distance > farthestDistance)
            {
                farthestDistance = distance;
                farthest = other;
            }
        }

        return farthest;
    }

    // Returns whether the tile was solid or wall, i.e. whether carving it changed
    // anything. Carving a wall opens a way through it.
    public bool Carve(Vector2Int cell)
    {
        if (tiles[cell.x, cell.y] == PreTile.Floor)
            return false;

        tiles[cell.x, cell.y] = PreTile.Floor;
        return true;
    }

    // Every floor tile connected to start by 4-neighbour steps.
    public bool[,] Reachable(Vector2Int start)
    {
        bool[,] seen = new bool[Width, Height];
        Stack<Vector2Int> open = new Stack<Vector2Int>();
        seen[start.x, start.y] = true;
        open.Push(start);

        while (open.Count > 0)
        {
            Vector2Int cell = open.Pop();
            foreach (Vector2Int step in Steps)
            {
                Vector2Int next = cell + step;
                if (IsFloor(next) && !seen[next.x, next.y])
                {
                    seen[next.x, next.y] = true;
                    open.Push(next);
                }
            }
        }

        return seen;
    }

    // Floods out of each room through non-room floor (corridors and doorways) and
    // links it to every room the flood touches. Rooms that share an edge, like the
    // cathedral spine, link directly. Call once the layout is final.
    public void LinkRooms()
    {
        int[,] owner = new int[Width, Height];
        for (int x = 0; x < Width; x++)
        {
            for (int y = 0; y < Height; y++)
                owner[x, y] = -1;
        }

        for (int room = 0; room < Rooms.Count; room++)
        {
            foreach (Vector2Int cell in Rooms[room].Rect.allPositionsWithin)
                owner[cell.x, cell.y] = room;
        }

        RoomLinks = new List<int>[Rooms.Count];
        for (int room = 0; room < Rooms.Count; room++)
        {
            RoomLinks[room] = new List<int>();
            bool[,] seen = new bool[Width, Height];
            Stack<Vector2Int> open = new Stack<Vector2Int>();

            foreach (Vector2Int cell in Rooms[room].Rect.allPositionsWithin)
            {
                seen[cell.x, cell.y] = true;
                open.Push(cell);
            }

            while (open.Count > 0)
            {
                Vector2Int cell = open.Pop();
                foreach (Vector2Int step in Steps)
                {
                    Vector2Int next = cell + step;
                    if (!IsFloor(next) || seen[next.x, next.y])
                        continue;

                    seen[next.x, next.y] = true;
                    int other = owner[next.x, next.y];
                    if (other < 0)
                        open.Push(next);
                    else if (!RoomLinks[room].Contains(other))
                        RoomLinks[room].Add(other);
                }
            }
        }
    }

    // The floor tiles just outside room that can be reached from start without walking
    // through room: every way in from the rest of the level. Ways in from rooms only
    // reachable through room itself are left out, since they sit behind the same door.
    public List<Vector2Int> OuterEntrances(int room, int start)
    {
        RectInt rect = Rooms[room].Rect;
        bool[,] seen = new bool[Width, Height];
        Stack<Vector2Int> open = new Stack<Vector2Int>();
        Vector2Int origin = Rooms[start].MidPoints[0];
        seen[origin.x, origin.y] = true;
        open.Push(origin);

        List<Vector2Int> entrances = new List<Vector2Int>();
        while (open.Count > 0)
        {
            Vector2Int cell = open.Pop();
            bool touchesRoom = false;

            foreach (Vector2Int step in Steps)
            {
                Vector2Int next = cell + step;
                if (rect.Contains(next))
                {
                    touchesRoom = true;
                    continue;
                }

                if (IsFloor(next) && !seen[next.x, next.y])
                {
                    seen[next.x, next.y] = true;
                    open.Push(next);
                }
            }

            if (touchesRoom)
                entrances.Add(cell);
        }

        return entrances;
    }

    // How many rooms away each room is from start along RoomLinks, or -1 if it cannot
    // be reached. Paths may not pass through blocked, e.g. a room behind a locked door.
    public int[] RoomHops(int start, ICollection<int> blocked)
    {
        if (RoomLinks == null)
            LinkRooms();

        int[] hops = new int[Rooms.Count];
        for (int i = 0; i < hops.Length; i++)
            hops[i] = -1;

        Queue<int> open = new Queue<int>();
        hops[start] = 0;
        open.Enqueue(start);
        while (open.Count > 0)
        {
            int room = open.Dequeue();
            foreach (int next in RoomLinks[room])
            {
                if (hops[next] >= 0 || blocked.Contains(next))
                    continue;
                hops[next] = hops[room] + 1;
                open.Enqueue(next);
            }
        }

        return hops;
    }

    public int[] RoomHops(int start, int blocked = -1)
    {
        if (RoomLinks == null)
            LinkRooms();

        int[] hops = new int[Rooms.Count];
        for (int i = 0; i < hops.Length; i++)
            hops[i] = -1;

        Queue<int> open = new Queue<int>();
        hops[start] = 0;
        open.Enqueue(start);

        while (open.Count > 0)
        {
            int room = open.Dequeue();
            foreach (int next in RoomLinks[room])
            {
                if (hops[next] >= 0 || next == blocked)
                    continue;

                hops[next] = hops[room] + 1;
                open.Enqueue(next);
            }
        }

        return hops;
    }
}
