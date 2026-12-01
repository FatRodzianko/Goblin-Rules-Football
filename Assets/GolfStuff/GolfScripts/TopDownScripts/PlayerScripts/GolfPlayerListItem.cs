using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Steamworks;
using TMPro;

public class GolfPlayerListItem : MonoBehaviour
{
    public string PlayerName;
    public int ConnectionId;
    public bool isPlayerReady;
    public ulong playerSteamId;
    private bool avatarRetrieved;

    [SerializeField] private TextMeshProUGUI PlayerNameText;
    [SerializeField] private TextMeshProUGUI PlayerReadyStatus;
    [SerializeField] private RawImage playerAvatar;
    [SerializeField] Color readyColor;
    [SerializeField] Color notReadyColor;
    [SerializeField] private Image _ballColorIcon;
    // Shown in the avatar slot for a bot, which has no Steam account to fetch one from. playerAvatar is a RawImage, so
    // this is the sprite's texture rather than the sprite.
    [SerializeField] private Texture _botAvatar;
    // Shown only on the host's rows for bots, in the ready status's place.
    [SerializeField] private Button _removeBotButton;
    // Shown only on the host's rows for bots, before the kick button: cycles the bot's difficulty.
    [SerializeField] private Button _botDifficultyButton;
    [SerializeField] private TextMeshProUGUI _botDifficultyText;
    // The host's bot rows: the two buttons' widths. The name takes what is left of the row.
    const float HostBotDifficultyWidth = 45f;
    const float HostBotKickWidth = 35f;
    public bool IsBot { get; private set; }

    public GameObject localNetworkPlayerObject;
    public NetworkPlayer localNetworkPlayerScript;

    private bool isLocalPlayerFoundYet = false;

    protected Callback<AvatarImageLoaded_t> avatarImageLoaded;

    // Start is called before the first frame update
    void Start()
    {
        avatarImageLoaded = Callback<AvatarImageLoaded_t>.Create(OnAvatarImageLoaded);
    }

    // Update is called once per frame
    void Update()
    {
        
    }
    public void UpdatePlayerItemReadyStatus(bool playerReady)
    {
        isPlayerReady = playerReady;
        // A bot's row shows its difficulty here instead.
        if (IsBot)
            return;
        if (playerReady)
        {
            PlayerReadyStatus.text = "Ready";
            PlayerReadyStatus.color = readyColor;
        }
        else
        {
            PlayerReadyStatus.text = "Not Ready";
            PlayerReadyStatus.color = notReadyColor;
        }
    }
    public void GetPlayerAvatar()
    {
        // GetLargeFriendAvatar throws when Steam isn't running, and a solo golf session has no Steam id anyway.
        if (!SteamManager.Initialized || playerSteamId == 0)
            return;
        Debug.Log("GetPlayerAvatar: with player with steam id of: " + playerSteamId.ToString());
        int imageId = SteamFriends.GetLargeFriendAvatar((CSteamID)playerSteamId);

        if (imageId == -1)
        {
            Debug.Log("GetPlayerAvatar: Avatar not in cache. Will need to download from steam.");
            return;
        }

        playerAvatar.texture = GetSteamImageAsTexture(imageId);
    }
    private Texture2D GetSteamImageAsTexture(int iImage)
    {
        Debug.Log("Executing GetSteamImageAsTexture for player: " + this.PlayerName);
        Texture2D texture = null;

        bool isValid = SteamUtils.GetImageSize(iImage, out uint width, out uint height);
        if (isValid)
        {
            Debug.Log("GetSteamImageAsTexture: Image size is valid?");
            byte[] image = new byte[width * height * 4];

            isValid = SteamUtils.GetImageRGBA(iImage, image, (int)(width * height * 4));

            if (isValid)
            {
                Debug.Log("GetSteamImageAsTexture: Image size is valid for GetImageRBGA?");
                texture = new Texture2D((int)width, (int)height, TextureFormat.RGBA32, false, true);
                texture.LoadRawTextureData(image);
                texture.Apply();
            }
        }
        avatarRetrieved = true;
        return texture;
    }
    private void OnAvatarImageLoaded(AvatarImageLoaded_t callback)
    {
        if (callback.m_steamID.m_SteamID == playerSteamId)
        {
            Debug.Log("OnAvatarImageLoaded: Avatar downloaded from steam.");
            playerAvatar.texture = GetSteamImageAsTexture(callback.m_iImage);
        }
        else
        {
            return;
        }
    }
    public void UpdateColorIcon(Color newColor)
    {
        _ballColorIcon.color = newColor;
    }
    // Marks this row as a bot's. The remove and change-difficulty actions are passed only on the host, which owns the
    // bots: its rows get a difficulty button and the kick button where the ready status was, and everyone else's rows
    // show the difficulty in the status's place, since a bot is always ready.
    public void ShowAsBot(System.Action removeBot, System.Action cycleDifficulty)
    {
        IsBot = true;
        if (playerAvatar != null)
        {
            playerAvatar.texture = _botAvatar;
            playerAvatar.enabled = _botAvatar != null;
            // The prefab flips the avatar vertically because Steam hands its images back upside down. The bot icon is
            // an ordinary sprite, so it goes back the right way up.
            Vector3 scale = playerAvatar.transform.localScale;
            scale.y = Mathf.Abs(scale.y);
            playerAvatar.transform.localScale = scale;
        }
        bool canRemove = removeBot != null && _removeBotButton != null;
        if (_removeBotButton != null)
        {
            _removeBotButton.onClick.RemoveAllListeners();
            if (canRemove)
                _removeBotButton.onClick.AddListener(() => removeBot());
            _removeBotButton.gameObject.SetActive(canRemove);
        }
        bool canChangeDifficulty = cycleDifficulty != null && _botDifficultyButton != null;
        if (_botDifficultyButton != null)
        {
            _botDifficultyButton.onClick.RemoveAllListeners();
            if (canChangeDifficulty)
                _botDifficultyButton.onClick.AddListener(() => cycleDifficulty());
            _botDifficultyButton.gameObject.SetActive(canChangeDifficulty);
        }
        PlayerReadyStatus.gameObject.SetActive(!canRemove);
        PlayerReadyStatus.color = readyColor;
        if (canRemove && canChangeDifficulty)
            FitHostBotRow();
    }
    // Shows a bot's difficulty: on its button for the host, in the status's place for everyone else.
    public void SetBotDifficultyLabel(string label)
    {
        if (!IsBot)
            return;
        if (_botDifficultyText != null)
            _botDifficultyText.text = label;
        PlayerReadyStatus.text = label;
    }
    // The host's bot rows hold two buttons where everyone else's hold one, so the name gives up the room for it.
    void FitHostBotRow()
    {
        SetWidth(_botDifficultyButton.transform, HostBotDifficultyWidth);
        SetWidth(_removeBotButton.transform, HostBotKickWidth);
        RectTransform row = (RectTransform)transform;
        float others = 0f;
        foreach (RectTransform child in row)
        {
            if (child.gameObject.activeSelf && child != PlayerNameText.rectTransform)
                others += child.sizeDelta.x;
        }
        SetWidth(PlayerNameText.transform, Mathf.Max(0f, row.sizeDelta.x - others));
    }
    static void SetWidth(Transform target, float width)
    {
        RectTransform rect = (RectTransform)target;
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
    }
    public void UpdatePlayerName(string playerName)
    {
        PlayerName = playerName;
        PlayerNameText.text = playerName;
    }
}
