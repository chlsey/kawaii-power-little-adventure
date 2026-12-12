using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

// Integration checks run inside HellLevelVerification's Play Mode scene.
public static class HellCoverVerification
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Verify()
    {
        Generator generator = UnityEngine.Object.FindFirstObjectByType<Generator>();
        HellSettings settings = generator.GenerationSettings.generation.hell;
        foreach (Room room in generator.GetComponentsInChildren<Room>())
        {
            BreakableCover[] crates = room.GetComponentsInChildren<BreakableCover>();
            Check(crates.Length == settings.coverCratesPerRoom, "Missing arena cover crates.");
            foreach (BreakableCover crate in crates)
            {
                Check((crate.transform.position - room.transform.position).sqrMagnitude >= 4f, "Cover blocks arena centre.");
                foreach (GameObject gate in room.GetComponent<BossRoomEncounter>().Barriers)
                    Check(Vector3.Distance(crate.transform.position, gate.transform.position) >= 2f, "Cover blocks entrance.");
            }
        }
        string[] names = { "AshImpChampion", "CinderBruteChampion", "EmberCasterChampion", "HellWarden" };
        int[] expected = { 6, 2, 3, 1 };
        for (int kind = 0; kind < names.Length; kind++)
        {
            GameObject arena = Arena(out QaPlayerController player);
            BreakableCover cover = Cover(settings, arena.transform, new Vector3(1000, 0, 2));
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HellLevelSetup.EnemyFolder + "/" + names[kind] + ".prefab");
            GameObject enemy = UnityEngine.Object.Instantiate(prefab, new Vector3(1000, 0, kind == 2 ? 5f : 3.2f), Quaternion.identity, arena.transform);
            EnemyBrain brain = enemy.GetComponent<EnemyBrain>();
            brain.enabled = false;
            typeof(EnemyBrain).GetField("player", Private).SetValue(brain, player);
            Physics.SyncTransforms();
            // This branch's QA perception (ModelSensorTarget: Wall / LevelEnd only) has no cover class; main's ray check does not apply.
            int strikes = 0;
            MethodInfo step = typeof(EnemyBrain).GetMethod("FixedUpdate", Private);
            MethodInfo shotStep = typeof(EnemyProjectile).GetMethod("FixedUpdate", Private);
            for (int tick = 0; tick < 1200 && !cover.IsBroken; tick++)
            {
                float previous = cover.Health;
                step.Invoke(brain, null);
                foreach (EnemyProjectile shot in arena.GetComponentsInChildren<EnemyProjectile>()) shotStep.Invoke(shot, null);
                if (cover.Health < previous) strikes++;
                Check(player.Health == player.MaxHealth, "Enemy damaged the player through intact cover.");
            }
            Check(cover.IsBroken && strikes == expected[kind], names[kind] + " took " + strikes + " hits instead of " + expected[kind]);
            Check(!cover.GetComponent<Collider>().enabled, "Broken cover still blocks the room.");
            brain.enabled = false;
            foreach (EnemyProjectile shot in arena.GetComponentsInChildren<EnemyProjectile>()) shot.Cancel();
            Teleport(player, new Vector3(1000, 0.15f, 1));
            for (int tick = 0; tick < 6; tick++) player.ApplyAction(new QaAction(0, 1, false, false, 0));
            Check(player.transform.position.z > 2.6f, "Player cannot walk through destroyed cover.");
            Debug.Log($"HELL COVER PASS: {names[kind]} destroys crate in {strikes} attacks; player protected, path reopens.");
            UnityEngine.Object.DestroyImmediate(arena);
        }
        VerifyPlayerAttack(settings);
    }

    private static void VerifyPlayerAttack(HellSettings settings)
    {
        GameObject arena = Arena(out QaPlayerController player);
        BreakableCover crate = Cover(settings, arena.transform, new Vector3(1000, 0, 1));
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HellLevelSetup.EnemyFolder + "/AshImpChampion.prefab");
        GameObject enemy = UnityEngine.Object.Instantiate(prefab, new Vector3(1000, 0, 1.8f), Quaternion.identity, arena.transform);
        enemy.GetComponent<EnemyBrain>().enabled = false;
        float health = enemy.GetComponent<QaEnemy>().Health;
        Physics.SyncTransforms();
        player.ApplyAction(new QaAction(0, 0, true, false, 0));
        Check(crate.Health == 5f, "Player cannot damage the crate with Space attack.");
        Check(enemy.GetComponent<QaEnemy>().Health == health, "Player attack hits enemies through cover.");
        for (int swing = 0; swing < 5; swing++) player.ApplyAction(new QaAction(0, 0, true, false, 0));
        Check(crate.IsBroken, "Player cannot destroy cover.");
        UnityEngine.Object.DestroyImmediate(arena);
    }

    private static GameObject Arena(out QaPlayerController player)
    {
        var arena = new GameObject("Cover test arena");
        var actor = new GameObject("Cover test player");
        actor.transform.SetParent(arena.transform);
        player = actor.AddComponent<QaPlayerController>();
        CharacterController body = actor.GetComponent<CharacterController>();
        body.radius = 0.3f; body.height = 1.6f; body.center = Vector3.up * 0.8f;
        GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.SetParent(arena.transform);
        floor.transform.position = new Vector3(1000, 0, 2);
        floor.transform.localScale = new Vector3(12, 0.2f, 12);
        Teleport(player, new Vector3(1000, 0.15f, 0));
        return arena;
    }

    private static BreakableCover Cover(HellSettings settings, Transform parent, Vector3 position)
    {
        return UnityEngine.Object.Instantiate(settings.coverCratePrefab, position, Quaternion.identity, parent).GetComponent<BreakableCover>();
    }

    private static void Teleport(QaPlayerController player, Vector3 position)
    {
        CharacterController body = player.GetComponent<CharacterController>();
        body.enabled = false; player.transform.position = position; body.enabled = true;
        player.BeginTest();
        Physics.SyncTransforms();
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
