using System;
using UnityEngine;

[Serializable]
public class HellParameters
{
    public int GridSize = 32;
    [Range(2, 4)] public int RoomCount = 4;
    public int MinRoomSize = 10;
    public int MaxRoomSize = 12;
    [Range(1, 3)] public int HallwayLength = 2;
    [Range(1, 3)] public int DoorwayWidth = 2;
}
