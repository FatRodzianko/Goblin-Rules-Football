using FishNet;
using FishNet.Managing;

// FishNet's InstanceFinder logs "NetworkManager not found in any open scenes" on every lookup made while no
// NetworkManager exists, such as in a scene opened on its own. Code that polls for one each frame or GUI event
// asks here instead, which returns null quietly.
public static class ActiveNetworkManager
{
    public static NetworkManager Get()
    {
        return NetworkManager.Instances.Count > 0 ? InstanceFinder.NetworkManager : null;
    }
}
