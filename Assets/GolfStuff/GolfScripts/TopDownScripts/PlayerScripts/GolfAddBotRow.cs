using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The host's "+ ADD BOT" row in the golf lobby's player list, with a button that picks the difficulty the next bot
// gets.
public class GolfAddBotRow : MonoBehaviour
{
    [SerializeField] private Button _addButton;
    [SerializeField] private Button _difficultyButton;
    [SerializeField] private TextMeshProUGUI _difficultyText;

    public void Bind(System.Action addBot, System.Action cycleDifficulty)
    {
        _addButton.onClick.RemoveAllListeners();
        _addButton.onClick.AddListener(() => addBot());
        _difficultyButton.onClick.RemoveAllListeners();
        _difficultyButton.onClick.AddListener(() => cycleDifficulty());
    }
    public void SetDifficultyLabel(string label)
    {
        _difficultyText.text = label;
    }
}
