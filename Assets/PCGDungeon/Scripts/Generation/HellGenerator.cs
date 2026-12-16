using UnityEngine;

// A short chain of large arenas. The U-shaped four-room arrangement keeps each
// connection only HallwayLength tiles long; there are no dangling cross corridors.
// More than four rooms continue the U as a two-wide serpentine (rows alternate direction).
public sealed class HellGenerator : IPredungeonGenerator
{
    public const int MaxRooms = 8;
    private readonly HellParameters parameters;
    public HellGenerator(HellParameters parameters) { this.parameters = parameters; }

    // Room i's cell in the two-wide serpentine: (0,0) (1,0) (1,1) (0,1) (0,2) (1,2) ... The first four
    // are today's U.
    public static Vector2Int Cell(int i)
    {
        int row = i / 2;
        int column = row % 2 == 0 ? i % 2 : 1 - i % 2;
        return new Vector2Int(column, row);
    }

    // The grid that holds `count` rooms of up to `maxRoomSize`, with the border.
    public static int RequiredGrid(int count, int maxRoomSize, int gap)
    {
        int rows = (count + 1) / 2;
        int width = 2 * maxRoomSize + gap;
        int height = rows * maxRoomSize + (rows - 1) * gap;
        return Mathf.Max(width, height) + Predungeon.Border * 2;
    }

    public Predungeon Generate()
    {
        int grid = parameters.GridSize;
        int count = parameters.RoomCount;
        int gap = parameters.HallwayLength;
        if (grid < 24 || grid > 128 || count < 2 || count > MaxRooms || gap < 1 || gap > 3
            || parameters.MinRoomSize < 6 || parameters.MaxRoomSize < parameters.MinRoomSize
            || parameters.DoorwayWidth < 1 || parameters.DoorwayWidth > 3) return null;
        // Today's four-room levels must fit the given grid; longer chains grow it.
        if (count <= 4 && parameters.MaxRoomSize * 2 + gap + Predungeon.Border * 2 > grid) return null;
        grid = Mathf.Max(grid, RequiredGrid(count, parameters.MaxRoomSize, gap));
        int size = Random.Range(parameters.MinRoomSize, parameters.MaxRoomSize + 1);
        int rows = (count + 1) / 2;
        int width = 2 * size + gap;
        int height = count > 2 ? rows * size + (rows - 1) * gap : size;
        int originX = (grid - width) / 2;
        int originY = (grid - height) / 2;
        bool flipX = Random.Range(0, 2) != 0;
        bool flipY = Random.Range(0, 2) != 0;
        var plan = new Predungeon(grid, grid);
        for (int i = 0; i < count; i++)
        {
            Vector2Int position = Cell(i) * (size + gap);
            var rect = new RectInt(originX + position.x, originY + position.y, size, size);
            if (flipX) rect.x = grid - rect.xMax;
            if (flipY) rect.y = grid - rect.yMax;
            plan.CarveRect(rect);
            plan.Rooms.Add(new PreRoom(rect));
        }
        for (int i = 1; i < count; i++)
        {
            RectInt a = plan.Rooms[i - 1].Rect;
            RectInt b = plan.Rooms[i].Rect;
            int doorWidth = Mathf.Min(parameters.DoorwayWidth, size - 2);
            RectInt passage;
            if (a.y == b.y)
                passage = new RectInt(Mathf.Min(a.xMax, b.xMax), a.y + (size - doorWidth) / 2, gap, doorWidth);
            else
                passage = new RectInt(a.x + (size - doorWidth) / 2, Mathf.Min(a.yMax, b.yMax), doorWidth, gap);
            var corridor = new PreCorridor { StartRoom = i - 1 };
            foreach (Vector2Int cell in passage.allPositionsWithin)
            {
                plan.Carve(cell);
                corridor.Cells.Add(cell);
            }
            plan.Corridors.Add(corridor);
        }
        plan.SpawnRoom = 0;
        plan.BossRoom = count - 1;
        plan.WallOffFloor();
        return plan;
    }
}
