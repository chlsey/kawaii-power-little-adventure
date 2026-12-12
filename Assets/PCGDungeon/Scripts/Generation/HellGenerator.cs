using UnityEngine;

// A short chain of large arenas. The U-shaped four-room arrangement keeps each
// connection only HallwayLength tiles long; there are no dangling cross corridors.
public sealed class HellGenerator : IPredungeonGenerator
{
    private readonly HellParameters parameters;
    public HellGenerator(HellParameters parameters) { this.parameters = parameters; }

    public Predungeon Generate()
    {
        int grid = parameters.GridSize;
        int count = parameters.RoomCount;
        int gap = parameters.HallwayLength;
        if (grid < 24 || grid > 128 || count < 2 || count > 4 || gap < 1 || gap > 3
            || parameters.MinRoomSize < 6 || parameters.MaxRoomSize < parameters.MinRoomSize
            || parameters.MaxRoomSize * 2 + gap + Predungeon.Border * 2 > grid
            || parameters.DoorwayWidth < 1 || parameters.DoorwayWidth > 3) return null;
        int size = Random.Range(parameters.MinRoomSize, parameters.MaxRoomSize + 1);
        int width = 2 * size + gap;
        int height = count > 2 ? width : size;
        int originX = (grid - width) / 2;
        int originY = (grid - height) / 2;
        bool flipX = Random.Range(0, 2) != 0;
        bool flipY = Random.Range(0, 2) != 0;
        Vector2Int[] positions = { Vector2Int.zero, Vector2Int.right, Vector2Int.one, Vector2Int.up };
        var plan = new Predungeon(grid, grid);
        for (int i = 0; i < count; i++)
        {
            Vector2Int position = positions[i] * (size + gap);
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
