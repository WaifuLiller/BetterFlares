using BepInEx;
using BepInEx.Bootstrap;

namespace BetterFlares
{
    // Another mod by its id, from the list BepInEx keeps of what is loaded (ScriptEngine enters its own there too).
    // One look-up in a dictionary: nothing in the game is searched.
    internal static class OtherMods
    {
        // Null when it is not there, still loading, or already taken out.
        internal static BaseUnityPlugin Get(string guid)
        {
            if (!Chainloader.PluginInfos.TryGetValue(guid, out PluginInfo info)) return null;
            BaseUnityPlugin plugin = info.Instance;
            return plugin != null ? plugin : null;
        }
    }
}
