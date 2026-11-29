using System;
using UnityEngine;

// Mirrors qa_framework's QAAction contract: per-axis movement clamped to
// [-1, 1], boolean attack/interact, and a nonnegative ability slot.
[Serializable]
public struct QaAction
{
    public readonly float MoveX;
    public readonly float MoveY;
    public readonly bool Attack;
    public readonly bool Interact;
    public readonly int Ability;

    // Ability slot 1 holds the shield up. The QA host still advertises no ability
    // slots, so trained models always send 0 and never block.
    public const int BlockAbility = 1;
    public bool Block => Ability == BlockAbility;

    public QaAction(float moveX, float moveY, bool attack, bool interact, int ability)
    {
        MoveX = Mathf.Clamp(moveX, -1f, 1f);
        MoveY = Mathf.Clamp(moveY, -1f, 1f);
        Attack = attack;
        Interact = interact;
        Ability = Mathf.Max(0, ability);
    }

    public static QaAction Noop => new QaAction(0f, 0f, false, false, 0);
}
