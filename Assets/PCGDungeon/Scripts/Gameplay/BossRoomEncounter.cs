using System.Collections.Generic;
using UnityEngine;

// Shared room encounter: enter fully, seal the entrances, defeat the bosses, reopen.
// With several waves, each wave spawns when the previous one is dead; the room reopens after the last.
public sealed class BossRoomEncounter : MonoBehaviour
{
    public enum EncounterState { Waiting, Fighting, Cleared }
    public EncounterState State { get; private set; }
    public bool IsCleared => State == EncounterState.Cleared;
    // Monsters per wave.
    public int RequiredEnemyCount => bossCount;
    public int Waves => waves;
    public int WavesSpawned { get; private set; }
    public IReadOnlyList<GameObject> Barriers => barriers;
    // Every monster spawned so far, all waves (and any placed in the room before it started).
    public IReadOnlyList<QaEnemy> Bosses => bosses;
    public int RemainingBosses
    {
        get
        {
            int count = 0;
            foreach (QaEnemy boss in bosses) if (boss != null && boss.Health > 0f) count++;
            return count;
        }
    }
    private readonly List<GameObject> barriers = new List<GameObject>();
    private readonly List<QaEnemy> bosses = new List<QaEnemy>();
    private readonly List<Vector3> spawnTiles = new List<Vector3>();
    private GameObject[] prefabs;
    private int bossCount;
    private int waves = 1;
    private float windupScale = 1f;
    private float bossHealth;
    private float healthScale = 1f;
    private Bounds entryBounds;
    private QaPlayerController player;

    // windupScale multiplies each spawned boss's attack windup (Catacombs EnemyWindupScale).
    // bossHealth above 0 replaces each spawned boss's prefab health; healthScale then multiplies it.
    // Waves after the first spawn `count` monsters each, continuing through `bossPrefabs` in order.
    public void Setup(Room room, GameObject[] bossPrefabs, int count, List<GameObject> gates, float windupScale = 1f,
        float bossHealth = 0f, int waves = 1, float healthScale = 1f)
    {
        this.windupScale = windupScale;
        this.bossHealth = bossHealth;
        this.healthScale = healthScale;
        this.waves = Mathf.Max(1, waves);
        prefabs = bossPrefabs;
        bossCount = Mathf.Max(1, count);
        entryBounds = new Bounds(room.transform.position, new Vector3(room.GeneratedSize.x - 3f, 8f, room.GeneratedSize.y - 3f));
        barriers.AddRange(gates);
        bosses.AddRange(room.GetComponentsInChildren<QaEnemy>());
        foreach (QaEnemy boss in bosses)
        {
            EnemyBrain brain = boss.GetComponent<EnemyBrain>();
            if (brain != null) brain.enabled = false;
        }
        BreakableCover[] cover = room.GetComponentsInChildren<BreakableCover>();
        foreach (Transform child in room.transform)
        {
            if (!child.CompareTag("Floor") || !entryBounds.Contains(child.position)) continue;
            bool blocked = false;
            foreach (BreakableCover crate in cover) if (crate.DistanceFrom(child.position) < 0.7f) blocked = true;
            if (!blocked) spawnTiles.Add(child.position);
        }
    }

    private void FixedUpdate()
    {
        if (State == EncounterState.Cleared) return;
        if (State == EncounterState.Fighting)
        {
            if (RemainingBosses > 0) return;
            if (WavesSpawned < waves) SpawnWave(bosses.Count + bossCount);
            else Clear();
            return;
        }
        if (player == null) player = FindFirstObjectByType<QaPlayerController>();
        TryActivate(player);
    }

    public bool TryActivate(QaPlayerController actor)
    {
        if (State != EncounterState.Waiting || actor == null || actor.IsDead || !actor.EpisodeActive) return false;
        Vector3 position = actor.transform.position;
        if (!entryBounds.Contains(new Vector3(position.x, entryBounds.center.y, position.z))) return false;
        player = actor;
        State = EncounterState.Fighting;
        foreach (GameObject barrier in barriers) barrier.SetActive(true);
        // The first wave includes anything placed in the room beforehand (the Hell Warden).
        SpawnWave(bossCount);
        return true;
    }

    // Spawns until `total` monsters have been spawned, each on the free tile farthest from the player and
    // the living monsters, then wakes them.
    private void SpawnWave(int total)
    {
        WavesSpawned++;
        Vector3 position = player != null ? player.transform.position : transform.position;
        var available = new List<Vector3>(spawnTiles);
        int first = bosses.Count;
        while (bosses.Count < total)
        {
            GameObject prefab = prefabs[bosses.Count % prefabs.Length];
            Vector3 best = transform.position;
            float bestDistance = -1f;
            foreach (Vector3 tile in available)
            {
                float distance = (tile - position).sqrMagnitude;
                foreach (QaEnemy boss in bosses)
                    if (boss != null && boss.Health > 0f) distance = Mathf.Min(distance, (tile - boss.transform.position).sqrMagnitude);
                if (distance > bestDistance) { best = tile; bestDistance = distance; }
            }
            available.Remove(best);
            GameObject instance = Instantiate(prefab, best + Vector3.up * prefab.transform.position.y, Quaternion.identity, transform);
            instance.name = prefab.name;
            if (!Mathf.Approximately(windupScale, 1f) && instance.TryGetComponent(out EnemyBrain spawnedBrain))
                spawnedBrain.ScaleWindup(windupScale);
            QaEnemy spawned = instance.GetComponent<QaEnemy>();
            if (spawned != null)
            {
                if (bossHealth > 0f) spawned.SetHealth(bossHealth);
                if (!Mathf.Approximately(healthScale, 1f)) spawned.SetHealth(spawned.Health * healthScale);
            }
            bosses.Add(spawned);
        }
        // The first wave also wakes the monsters placed before the encounter started.
        for (int i = WavesSpawned == 1 ? 0 : first; i < bosses.Count; i++)
        {
            EnemyBrain brain = bosses[i] != null ? bosses[i].GetComponent<EnemyBrain>() : null;
            if (brain != null) brain.enabled = true;
        }
        Physics.SyncTransforms();
    }

    private void Clear()
    {
        State = EncounterState.Cleared;
        player?.ReportArenaCleared();
        foreach (GameObject barrier in barriers) if (barrier != null) barrier.SetActive(false);
        foreach (EnemyProjectile shot in GetComponentsInChildren<EnemyProjectile>()) shot.Cancel();
        Physics.SyncTransforms();
    }
}
