using System.Collections.Generic;
using FishNet;
using FishNet.Connection;
using UnityEngine;

// Server-side rules for the golf bots in a lobby: how many there may be, what they are called, and spawning one.
// A bot is an ordinary NetworkPlayer owned by the host with IsBot set before it spawns.
public static class GolfBots
{
    // Each bot takes a name no one in the lobby is using, so there must be at least MaxBots names.
    static readonly string[] BotNames = { "Putts McCoy", "Jeremy Irons", "Wedge Stevenson", "Carl Driver" };
    public const int MaxBots = 3;

    // One colour per name, so a bot looks the same in every game it plays.
    static readonly Color[] BotBallColors =
    {
        new Color(1f, 0.55f, 0.1f),
        new Color(0.6f, 0.3f, 1f),
        new Color(0.2f, 0.85f, 0.85f),
        new Color(1f, 0.4f, 0.7f),
    };

    // Whether the host may add another bot now. Bots take no Steam lobby seat, but every golfer counts towards
    // the game's own player limit.
    public static bool CanAddBot(int botCount, int playerCount)
    {
        if (GolfLobbySettings.instance == null || GolfLobbySettings.instance.HasGameStarted)
            return false;
        if (botCount >= MaxBots)
            return false;
        return playerCount < GolfLobbySettings.instance.MaxNumberOfPlayers;
    }

    // Server only. The bot is owned by the host's own connection. It takes the preferred name if that is still
    // free, which keeps a bot's name when its lobby moves to a new host, and otherwise a random free one.
    public static bool TryAddBot(GolfBotDifficulty difficulty, string preferredName = null)
    {
        NetworkConnection hostConnection = FindHostConnection();
        if (hostConnection == null)
            return false;
        GameplayManagerTopDownGolf gameplayManager = GameplayManagerTopDownGolf.instance;
        if (gameplayManager == null || !gameplayManager.IsServerInitialized)
            return false;

        IList<NetworkPlayer> players = gameplayManager.NetworkPlayersServer;
        if (!CanAddBot(CountBots(players), players.Count))
            return false;
        int nameIndex = PickFreeName(players, preferredName);
        if (nameIndex < 0)
            return false;

        GameModePlayerSpawner spawner = InstanceFinder.NetworkManager != null ? InstanceFinder.NetworkManager.GetComponentInChildren<GameModePlayerSpawner>() : null;
        if (spawner == null)
        {
            Debug.LogWarning("GolfBots: no GameModePlayerSpawner on the network manager, so no bot was added.");
            return false;
        }
        return spawner.SpawnGolfBot(hostConnection, BotNames[nameIndex], BotBallColors[nameIndex % BotBallColors.Length], difficulty) != null;
    }

    public static GolfBotDifficulty NextDifficulty(GolfBotDifficulty difficulty)
    {
        switch (difficulty)
        {
            case GolfBotDifficulty.Easy: return GolfBotDifficulty.Medium;
            case GolfBotDifficulty.Medium: return GolfBotDifficulty.Hard;
            default: return GolfBotDifficulty.Easy;
        }
    }
    public static string DifficultyLabel(GolfBotDifficulty difficulty)
    {
        switch (difficulty)
        {
            case GolfBotDifficulty.Easy: return "EASY";
            case GolfBotDifficulty.Hard: return "HARD";
            default: return "MEDIUM";
        }
    }

    static NetworkConnection FindHostConnection()
    {
        if (InstanceFinder.ServerManager == null || !InstanceFinder.ServerManager.Started)
            return null;
        foreach (NetworkConnection connection in InstanceFinder.ServerManager.Clients.Values)
        {
            if (connection != null && connection.IsHost)
                return connection;
        }
        return null;
    }
    public static int CountBots(IList<NetworkPlayer> players)
    {
        int count = 0;
        foreach (NetworkPlayer player in players)
        {
            if (player != null && player.IsBot)
                count++;
        }
        return count;
    }

    // The index of a name no player in the lobby is using: the preferred one if it is free, otherwise a random
    // free one. -1 when every name is taken.
    static int PickFreeName(IList<NetworkPlayer> players, string preferredName)
    {
        List<int> free = new List<int>(BotNames.Length);
        for (int i = 0; i < BotNames.Length; i++)
        {
            if (IsNameTaken(players, BotNames[i]))
                continue;
            if (BotNames[i] == preferredName)
                return i;
            free.Add(i);
        }
        if (free.Count == 0)
            return -1;
        return free[Random.Range(0, free.Count)];
    }
    static bool IsNameTaken(IList<NetworkPlayer> players, string name)
    {
        foreach (NetworkPlayer player in players)
        {
            if (player != null && player.PlayerName == name)
                return true;
        }
        return false;
    }
}
