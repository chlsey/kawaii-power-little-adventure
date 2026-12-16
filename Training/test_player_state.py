"""Tests for player_state.py."""

import pytest

import player_state as ps


def evidence(step=0.4, steps=10, damage=0.0, threatened=0.0, kills=0, engaged=0, seen=0, visited=5, rooms=10,
             chests_opened=0, chests=0, shortest=0.0, walked=0.0, par=0.0, puzzle=0.0, health=None, items=0,
             available=0, entered=0, arenas_cleared=0, died=False, place="", exit=True):
    """A straight walk of `steps` steps, each `step` units long."""
    record = {"spawn": {"x": 0.0, "y": 0.0, "z": 0.0},
              "movement": [{"position": {"x": step * (i + 1), "y": 5.0, "z": 0.0}} for i in range(steps)],
              "damage_taken": damage, "damage_threatened": threatened, "enemy_attacks_started": 0,
              "enemies_killed": kills, "enemies_engaged": engaged, "enemies_seen": seen,
              "rooms_visited": visited, "room_count": rooms, "chests_opened": chests_opened, "chests_spawned": chests,
              "path_shortest": shortest, "path_walked": walked, "puzzle_par_seconds": par, "puzzle_seconds": puzzle,
              "treasure_collected": items, "loot_spawned": available,
              "arenas_entered": entered, "arenas_cleared": arenas_cleared, "death_place": place,
              "end_reason": "death" if died else "exit" if exit else "timeout",
              "reached_exit": exit and not died, "steps": steps}
    if health is not None:
        record["health_left_fraction"] = health
    return record


def state_of(*records, window=4):
    player = ps.Player("p", window=window)
    for record in records:
        player.record(record)
    return dict(zip(ps.STATE_FEATURES, player.state()))


def test_feature_list():
    assert ps.STATE_SIZE == 20 and len(set(ps.STATE_FEATURES)) == 20 and ps.STATE_FEATURES[-1] == "history"


# distance per step over full-speed distance, height ignored; nothing played -> no round
def test_measure():
    played = ps.measure(evidence(step=0.2, steps=10, damage=2.0, threatened=4.0, kills=3, engaged=5, seen=6, visited=4,
                                 rooms=8, chests_opened=1, chests=2, shortest=30.0, walked=60.0, par=10.0, puzzle=25.0,
                                 health=0.8, items=2, available=5, entered=2, arenas_cleared=1))
    assert played.move_rate == pytest.approx(0.5)
    assert (played.damage, played.damage_threatened, played.kills, played.enemies_engaged, played.enemies_seen) == (2.0, 4.0, 3, 5, 6)
    assert (played.rooms_visited, played.rooms, played.chests_opened, played.chests) == (4, 8, 1, 2)
    assert (played.path_shortest, played.path_walked, played.puzzle_par_seconds, played.puzzle_seconds) == (30.0, 60.0, 10.0, 25.0)
    assert (played.health_left, played.items_collected, played.items) == (0.8, 2, 5)
    assert (played.arenas_entered, played.arenas_cleared, played.death_place, played.cleared) == (2, 1, "", True)
    assert ps.measure({**evidence(), "movement": [], "steps": 0}) is None


# evidence from older trials: each attack threatened 1, health from damage, an unplaced death was in a room
def test_measure_older_evidence():
    old = {key: value for key, value in evidence(damage=4.0).items()
           if key not in ("damage_threatened", "death_place")}
    played = ps.measure({**old, "enemy_attacks_started": 3})
    assert played.damage_threatened == 3.0 and played.health_left == pytest.approx(0.6)
    assert ps.measure({**old, "end_reason": "death", "reached_exit": False}).death_place == "room"


# zero health is kept, not replaced by the fallback
def test_measure_keeps_zero_health():
    assert ps.measure(evidence(health=0.0, died=True, place="arena")).health_left == 0.0


# fresh player -> unknown features at 0, history -1
def test_fresh_state():
    assert ps.Player("p").state().tolist() == [0.0] * (ps.STATE_SIZE - 1) + [-1.0]


# pooled rates over the window, means where a rate is per level, cleared levels only for health
def test_rates():
    state = state_of(
        evidence(step=0.4, damage=1.0, threatened=2.0, kills=2, engaged=4, seen=4, visited=5, chests_opened=1, chests=2,
                 shortest=20.0, walked=40.0, par=10.0, puzzle=10.0, health=0.9, items=1, available=4, entered=1,
                 arenas_cleared=1),
        evidence(step=0.2, exit=False, visited=2, seen=4, entered=1, chests=2, available=4),
        evidence(step=0.3, damage=1.0, threatened=2.0, kills=1, visited=8, shortest=10.0, walked=20.0, par=10.0,
                 puzzle=30.0, health=0.5, items=1))
    expected = {
        "move_rate": 0.75,          # median of 1, 0.5, 0.75
        "hit_rate": 0.5,            # 2 damage over 4 threatened
        "kill_rate": 0.75,          # 3 kills over 4 engaged
        "fight_rate": 0.5,          # 4 engaged over 8 seen
        "exploration": 0.5,         # mean of 0.5, 0.2, 0.8
        "chest_rate": 0.25,         # 1 of 4
        "path_efficiency": 0.5,     # 30 of 60
        "puzzle_speed": 0.5,        # par 20 over 40 s
        "health_at_exit": 0.7,      # cleared levels: 0.9, 0.5
        "item_use": 0.25,           # 2 of 8
        "arena_clear": 0.5,         # 1 of 2
        "clear_rate": 2 / 3,
        "history": 0.75,
    }
    for name, value in expected.items():
        assert state[name] == pytest.approx(2 * value - 1), name


# deaths split by place; with no deaths every share is unknown
def test_death_places():
    assert [state_of(evidence())[f"death_{p}"] for p in ps.DEATH_PLACES] == [0.0] * 4
    state = state_of(evidence(died=True, place="arena"), evidence(died=True, place="arena"),
                     evidence(died=True, place="hallway"), evidence(died=True, place="room"))
    assert state["death_arena"] == pytest.approx(0.0)       # 2 of 4 -> 0.5 -> 0
    assert state["death_hallway"] == pytest.approx(-0.5)    # 1 of 4
    assert state["death_puzzle"] == state["death_exit"] == pytest.approx(-1.0)


# trends: newer half minus older half, positive when the player got better
def test_trends():
    state = state_of(evidence(damage=2.0, threatened=2.0, kills=0, engaged=2, exit=False),
                     evidence(damage=2.0, threatened=2.0, kills=0, engaged=2, exit=False),
                     evidence(damage=0.0, threatened=2.0, kills=2, engaged=2),
                     evidence(damage=1.0, threatened=2.0, kills=1, engaged=2))
    assert state["trend_hit"] == pytest.approx(0.75)    # hit rate 1 -> 0.25
    assert state["trend_kill"] == pytest.approx(0.75)   # kill rate 0 -> 0.75
    assert state["trend_clear"] == pytest.approx(1.0)   # clear rate 0 -> 1
    one = state_of(evidence(damage=1.0, threatened=2.0))
    assert (one["trend_hit"], one["trend_kill"], one["trend_clear"]) == (0.0, 0.0, 0.0)


# no opportunity -> unknown (0), not 0%
def test_unknown_rates():
    state = state_of(evidence(rooms=0, visited=0), window=2)
    unknown = [name for name in ps.STATE_FEATURES if name not in ("move_rate", "health_at_exit", "clear_rate", "history")]
    assert [state[name] for name in unknown] == [0.0] * len(unknown)


# only the last `window` rounds count; a level with no steps is not a round
def test_window_and_failed_levels():
    player = ps.Player("p", window=2)
    player.record(evidence(step=0.04, exit=False))
    player.record(evidence(step=0.4))
    player.record(evidence(step=0.4))
    assert player.record({**evidence(), "movement": [], "steps": 0}) is None
    assert len(player.rounds) == 3
    state = dict(zip(ps.STATE_FEATURES, player.state()))
    assert (state["move_rate"], state["clear_rate"], state["history"]) == pytest.approx((1.0, 1.0, 1.0))


# features clip to [-1, 1] (kills of enemies that never engaged can exceed the engaged count)
def test_clipping():
    state = state_of(evidence(step=0.6, damage=5.0, threatened=1.0, kills=3, engaged=1, visited=12, rooms=10,
                              shortest=50.0, walked=40.0), window=1)
    assert [state[k] for k in ("move_rate", "hit_rate", "kill_rate", "exploration", "path_efficiency")] == pytest.approx([1.0] * 5)


# grid x copies, profile entry matches what CatacombsTrial reads
def test_population():
    players = ps.population({"history_rounds": 3, "copies": 2, "reaction_seconds": [0.0, 0.6],
                             "move_speed_scale": [1.0, 0.5]})
    assert len(players) == 8 and len({p.id for p in players}) == 8
    assert players[1].profile() == {"id": "r0-s0.5-c0", "reaction_seconds": 0.0, "move_speed_scale": 0.5}
    assert all(p.window == 3 for p in players)
    assert ps.states(players).shape == (8, ps.STATE_SIZE)


# the gameplay agent's evidence has no movement samples: the move rate comes from distance_walked / steps
def test_measure_from_distance_walked():
    evidence = {"movement": [], "distance_walked": 120.0, "steps": 400, "damage_taken": 2.0, "reached_exit": True,
                "end_reason": "exit", "enemies_killed": 3, "enemies_engaged": 4}
    played = ps.measure(evidence)
    assert played is not None and played.cleared and played.kills == 3
    assert played.move_rate == pytest.approx(120.0 / 400 / ps.FULL_SPEED_STEP)
    # a level that never started (generation failure: no steps) still says nothing about the player
    assert ps.measure({**evidence, "steps": 0}) is None
