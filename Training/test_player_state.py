"""Tests for player_state.py."""

import pytest

import player_state as ps


def evidence(step=0.4, steps=10, damage=0.0, attacks=0, exit=True):
    """A straight walk of `steps` steps, each `step` units long."""
    return {"spawn": {"x": 0.0, "y": 0.0, "z": 0.0},
            "movement": [{"position": {"x": step * (i + 1), "y": 5.0, "z": 0.0}} for i in range(steps)],
            "damage_taken": damage, "enemy_attacks_started": attacks, "reached_exit": exit, "steps": steps}


# distance per step over full-speed distance, height ignored; nothing played -> no round
def test_measure():
    played = ps.measure(evidence(step=0.2, steps=10, damage=2.0, attacks=4))
    assert played.move_rate == pytest.approx(0.5)
    assert (played.damage, played.enemy_attacks, played.cleared, played.steps) == (2.0, 4, True, 10)
    assert ps.measure({**evidence(), "movement": [], "steps": 0}) is None


# fresh player -> unknown features at 0, history -1
def test_fresh_state():
    assert ps.Player("p").state().tolist() == [0.0, 0.0, 0.0, -1.0]


# median pace, pooled hit rate, clear fraction, partial history
def test_state_features():
    player = ps.Player("p", window=4)
    player.record(evidence(step=0.4, damage=1.0, attacks=2))
    player.record(evidence(step=0.2, damage=0.0, attacks=0, exit=False))
    player.record(evidence(step=0.3, damage=1.0, attacks=2))
    move, hit, clear, history = player.state()
    assert move == pytest.approx(2 * 0.75 - 1)  # median of 1, 0.5, 0.75
    assert hit == pytest.approx(2 * 0.5 - 1)    # 2 damage over 4 attacks
    assert clear == pytest.approx(2 * (2 / 3) - 1)
    assert history == pytest.approx(2 * 0.75 - 1)


# only the last `window` rounds count; a level with no steps is not a round
def test_window_and_failed_levels():
    player = ps.Player("p", window=2)
    player.record(evidence(step=0.04, exit=False))
    player.record(evidence(step=0.4))
    player.record(evidence(step=0.4))
    assert player.record({**evidence(), "movement": [], "steps": 0}) is None
    assert len(player.rounds) == 3
    assert player.state().tolist() == pytest.approx([1.0, 0.0, 1.0, 1.0])


# features clip to [-1, 1]
def test_clipping():
    player = ps.Player("p", window=1)
    player.record(evidence(step=0.6, damage=5.0, attacks=1))
    assert player.state().tolist() == pytest.approx([1.0, 1.0, 1.0, 1.0])


# grid x copies, profile entry matches what CatacombsTrial reads
def test_population():
    players = ps.population({"history_rounds": 3, "copies": 2, "reaction_seconds": [0.0, 0.6],
                             "move_speed_scale": [1.0, 0.5]})
    assert len(players) == 8 and len({p.id for p in players}) == 8
    assert players[1].profile() == {"id": "r0-s0.5-c0", "reaction_seconds": 0.0, "move_speed_scale": 0.5}
    assert all(p.window == 3 for p in players)
    assert ps.states(players).shape == (8, ps.STATE_SIZE)
