using Kcccr.UnityReinforcementLearning;
using UnityEngine;

// Chooses the next Hell level's parameters from the player's recent rounds with the trained
// PCG model (Training/pcg-hell-prelim.yaml; preliminary model in Assets/DemoModels/PCGHellPrelim). Record each finished round, then call Decide.
// The player state is the Catacombs one: its measures describe the player, not the level.
public class HellPolicyRunner : MonoBehaviour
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
            ? HellPolicyMapping.ExpandTrained(modelRunner.Predict(LastObservation))
            : new float[HellPolicyMapping.ActionSize]; // all zero: the settings asset's level
        Parameters = HellPolicyMapping.Parameters(seed, LastAction, generationSettings);
        return Parameters;
    }
}
