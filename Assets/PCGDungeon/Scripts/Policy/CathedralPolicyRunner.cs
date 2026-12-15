using Kcccr.UnityReinforcementLearning;
using UnityEngine;

// Chooses the next Cathedral level's parameters from the player's recent rounds with the trained
// PCG model (Assets/DemoModels/PCGCathedralPhase1). Record each finished round, then call Decide.
// The player state is the Catacombs one: its measures describe the player, not the level.
public class CathedralPolicyRunner : MonoBehaviour
{
    public enum PolicyMode { Settings, Trained }

    [SerializeField] private PolicyMode mode = PolicyMode.Trained;
    [SerializeField] private GenerationSettings generationSettings;
    [SerializeField] private RlModelRunner modelRunner;
    [SerializeField, Min(1)] private int historyRounds = CatacombsPlayerState.DefaultWindow;

    private CatacombsPlayerState player;

    public CatacombsPlayerState Player => player ??= new CatacombsPlayerState(historyRounds);
    public float[] LastObservation { get; private set; }
    public float[] LastAction { get; private set; }
    public PcgGenerationParameters Parameters { get; private set; }

    public void Record(CatacombsRound round) => Player.Record(round);

    public PcgGenerationParameters Decide(int seed)
    {
        LastObservation = Player.Observe();
        LastAction = mode == PolicyMode.Trained
            ? CathedralPolicyMapping.ExpandTrained(modelRunner.Predict(LastObservation))
            : new float[CathedralPolicyMapping.ActionSize]; // all zero: the settings asset's level
        Parameters = CathedralPolicyMapping.Parameters(seed, LastAction, generationSettings);
        return Parameters;
    }
}
