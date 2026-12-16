using System.Text;
using UnityEngine;

// Minimal on-screen readout for playtesting: health, equipment, active powerups
// and a count of awake enemies. Installs itself in any scene that has a
// PcgDungeonManager, so it never needs to be added by hand.
public sealed class PlayerHud : MonoBehaviour
{
    private const float PickupMessageSeconds = 3f;
    private const float EnemyRefreshSeconds = 0.5f;
    // The HUD is laid out for this screen height and scaled up past it.
    private const float ReferenceScreenHeight = 720f;

    [SerializeField] private float hudScale = 1.25f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<PlayerConditionedDemo>() == null && FindFirstObjectByType<PcgDungeonManager>() != null && FindFirstObjectByType<PlayerHud>() == null)
            new GameObject("PlayerHud").AddComponent<PlayerHud>();
    }

    private QaPlayerController player;
    private QaExitZone exit;
    // Any one exit door; they lock and unlock together. Refreshed with the enemy list.
    private ExitLock exitLock;
    private GUIStyle style;
    private EnemyBrain[] enemies = new EnemyBrain[0];
    private float nextEnemyRefresh;

    private void OnGUI()
    {
        if (FindFirstObjectByType<PlayerConditionedDemo>() != null) return;
        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { fontSize = 18, wordWrap = false };
            style.normal.textColor = Color.white;
        }

        if (player == null)
            player = FindFirstObjectByType<QaPlayerController>();

        string text = player == null ? "HUD: no QaPlayerController in the scene (press R)" : Describe();
        int lines = text.Split('\n').Length;

        // Grows with the window, so the HUD stays readable on large or high-DPI screens.
        float scale = Mathf.Max(1f, Screen.height / ReferenceScreenHeight) * hudScale;
        Matrix4x4 previousMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        GUI.Box(new Rect(10, 10, 580, 14 + lines * 26), GUIContent.none);
        GUI.Label(new Rect(20, 16, 560, lines * 26), text, style);
        GUI.matrix = previousMatrix;
    }

    private string Describe()
    {
        var text = new StringBuilder();

        string status = player.IsDead ? "   DEAD - press R"
            : player.Metrics.Completed ? "   LEVEL CLEARED - press R"
            : !player.EpisodeActive ? "   (no QA episode - press R)"
            : player.IsBlocking ? "   BLOCKING" : "";
        text.AppendLine($"HP {player.Health:0.#} / {player.MaxHealth:0.#}{status}");
        BossRoomEncounter[] arenas = FindObjectsByType<BossRoomEncounter>(FindObjectsSortMode.None);
        if (arenas.Length > 0)
        {
            int cleared = 0, remaining = 0;
            foreach (BossRoomEncounter arena in arenas)
            {
                if (arena.IsCleared) cleared++;
                if (arena.State == BossRoomEncounter.EncounterState.Fighting) remaining += arena.RemainingBosses;
            }
            text.AppendLine($"Hell: {cleared}/{arenas.Length} arenas cleared | Bosses left: {remaining}");
            text.AppendLine("Space: attack | Tab: player/bot mode | R: restart");
        }

        PlayerEquipment equipment = player.Equipment;
        WeaponDefinition weapon = equipment.Weapon;
        text.AppendLine(weapon != null
            ? $"Weapon: {weapon.DisplayName} (dmg {weapon.Damage:0.#}, range {weapon.Range:0.#}, {weapon.CooldownSeconds:0.#}s)"
            : "Weapon: none");

        ShieldDefinition shield = equipment.Shield;
        text.AppendLine(shield != null
            ? $"Shield: {shield.DisplayName} (-{shield.DamageReduction * 100f:0}% dmg, Q block {equipment.ShieldDurability:0.#}/{shield.BlockCapacity:0.#})"
            : "Shield: none");

        string powerups = string.Join(", ", equipment.DescribeActivePowerups());
        text.AppendLine($"Powerups: {(powerups.Length > 0 ? powerups : "none")}");

        if (Time.time - player.LastPickupTime < PickupMessageSeconds && !string.IsNullOrEmpty(player.LastPickupName))
            text.AppendLine($"Picked up: {player.LastPickupName}");

        text.AppendLine(DescribeEnemies());
        text.Append(DescribeExit());
        return text.ToString();
    }

    private string DescribeExit()
    {
        if (exit == null)
            exit = FindFirstObjectByType<QaExitZone>();
        if (exit == null)
            return "Exit: none";

        float distance = Vector3.Distance(player.transform.position, exit.transform.position);
        ExitKeyGate gate = exit.GetComponent<ExitKeyGate>();
        if (gate != null && gate.IsLocked)
            return $"Exit: {distance:0} m (locked - keys {gate.KeysHeld}/{gate.RequiredKeys})";

        if (exitLock != null && exitLock.IsLocked)
        {
            return player.Equipment.HasExitKey
                ? $"Exit: {distance:0} m (locked - press E on its door, you have the key)"
                : $"Exit: {distance:0} m (locked - find the key)";
        }

        return exit.RequireInteract ? $"Exit: {distance:0} m (press E on it)" : $"Exit: {distance:0} m";
    }

    // Shows how many enemies exist and how many have noticed the player, to spot enemies that never wake up.
    private string DescribeEnemies()
    {
        if (Time.unscaledTime >= nextEnemyRefresh)
        {
            enemies = FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None);
            if (exitLock == null)
                exitLock = FindFirstObjectByType<ExitLock>();
            nextEnemyRefresh = Time.unscaledTime + EnemyRefreshSeconds;
        }

        int awake = 0;
        foreach (EnemyBrain enemy in enemies)
        {
            if (enemy != null && enemy.StateName != "Idle")
                awake++;
        }

        return $"Enemies: {enemies.Length} ({awake} chasing or attacking)";
    }
}
