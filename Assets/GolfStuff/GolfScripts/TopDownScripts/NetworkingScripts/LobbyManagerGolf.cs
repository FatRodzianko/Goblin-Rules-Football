using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using System.Linq;
using TMPro;
using UnityEngine.EventSystems;
using System;
using Steamworks;

public class LobbyManagerGolf : MonoBehaviour
{
    public static LobbyManagerGolf instance;
    [SerializeField] EventSystem eventSystem;

    [Header("Lobby Player List UI")]
    [SerializeField] GameObject _lobbyPlayersPanel;
    [SerializeField] GameObject _lobbyListContent;
    [SerializeField] List<GolfPlayerListItem> _lobbyPlayerListItems = new List<GolfPlayerListItem>();
    // The host's Add Bot row. It is not a player, so it is kept out of _lobbyPlayerListItems and below every row.
    GameObject _addBotRow;

    // Raised whenever a row is added or removed, so the host's Add Bot button can follow the count.
    public event Action LobbyPlayersChanged;
    public int PlayerCount => _lobbyPlayerListItems.Count;
    public int BotCount
    {
        get
        {
            int count = 0;
            foreach (GolfPlayerListItem item in _lobbyPlayerListItems)
            {
                if (item != null && item.IsBot)
                    count++;
            }
            return count;
        }
    }

    private void Awake()
    {
        MakeInstance();
    }
    void MakeInstance()
    {
        if (instance == null)
            instance = this;
        else if (instance != this)
            Destroy(gameObject);
    }
    // Start is called before the first frame update
    void Start()
    {
        // A drop-in goes straight into a hole with no lobby step, so showing the list here would only
        // put it on screen until the player spawns and HideUIStuff runs.
        _lobbyPlayersPanel.SetActive(!MapMakerDropInSession.IsActive);
    }

    // Update is called once per frame
    void Update()
    {
        
    }
    public void AddLobbyPlayerListItem(GameObject newPlayerListItem)
    {
        GolfPlayerListItem playerListItem = newPlayerListItem.GetComponent<GolfPlayerListItem>();
        if (!_lobbyPlayerListItems.Contains(playerListItem))
            _lobbyPlayerListItems.Add(playerListItem);
        newPlayerListItem.transform.SetParent(this._lobbyListContent.transform, false);
        newPlayerListItem.GetComponent<RectTransform>().localScale = new Vector3(1f, 1f, 1f);
        if (_addBotRow != null)
            _addBotRow.transform.SetAsLastSibling();
        LobbyPlayersChanged?.Invoke();
    }
    public void PlaceAddBotRow(GameObject addBotRow)
    {
        _addBotRow = addBotRow;
        addBotRow.transform.SetParent(_lobbyListContent.transform, false);
        addBotRow.transform.SetAsLastSibling();
    }
    public void RemoveLobbyPlayerListItem(GameObject newPlayerListItem)
    {
        // When the session ends, Unity can destroy the row before the player that owns it stops; drop the dead entry.
        if (newPlayerListItem == null)
        {
            _lobbyPlayerListItems.RemoveAll(item => item == null);
            LobbyPlayersChanged?.Invoke();
            return;
        }
        try
        {
            GolfPlayerListItem playerListItem = newPlayerListItem.GetComponent<GolfPlayerListItem>();
            if (_lobbyPlayerListItems.Contains(playerListItem))
                _lobbyPlayerListItems.Remove(playerListItem);

            Destroy(newPlayerListItem);
            LobbyPlayersChanged?.Invoke();
        }
        catch (Exception e)
        {
            Debug.Log("RemoveLobbyPlayerListItem: error removing object from list??? Error: " + e);
        }
        
    }
    public void HideUIStuff()
    {
        _lobbyPlayersPanel.SetActive(false);
    }
}
