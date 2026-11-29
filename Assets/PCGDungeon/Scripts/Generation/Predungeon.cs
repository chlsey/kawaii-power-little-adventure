using System.Collections.Generic;
using UnityEngine;

// Stage one's output: which tiles are walkable, before any tile prefab is chosen.
// The grid starts entirely solid and generators carve floor out of it;
// Generator.BuildTiles then turns the result into room and corridor objects.
public enum PreTile : byte
{
    Solid,
    Floor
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

    public bool IsFloor(Vector2Int cell)
    {
        return cell.x >= 0 && cell.x < Width && cell.y >= 0 && cell.y < Height
            && tiles[cell.x, cell.y] == PreTile.Floor;
    }

    // True if no tile of the rect (the part inside the grid) is floor yet.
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
        int count = 0;
        foreach (PreTile tile in tiles)
        {
            if (tile == PreTile.Floor)
                count++;
        }

        return count;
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

    // Returns whether the tile was solid, i.e. whether carving it changed anything.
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
