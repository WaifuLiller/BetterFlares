using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx;
using UnityEngine;

namespace BetterFlares
{
    // The shaders (Assets\flares.bundle) and baked data (Assets\*.gz) inside this DLL. The data is unpacked beside the
    // game; the renderer is made once all of it is there. Anything that fails leaves the game's own look.
    internal sealed class FlareAssets
    {
        private const string Prefix = "BetterFlares.look.";
        private AssetBundle bundle;
        private Stream stream;
        private Task unpacking;
        private Task<Dictionary<string, byte[]>> small;

        internal readonly Dictionary<string, Shader> Shaders = new Dictionary<string, Shader>();   // by the name in the shader
        internal readonly Dictionary<string, byte[]> Data = new Dictionary<string, byte[]>();      // by file name without .gz

        private IFlareLook Make()
        {
            if (Shaders.ContainsKey("BetterFlares/RibbonSmoke") && Data.ContainsKey("ribbon")) return new TwoFlares(new RibbonLook(Shaders, Data));
            return null;
        }

        internal void Load()
        {
            stream = Open("flares.bundle");
            if (stream != null)
            {
                bundle = AssetBundle.LoadFromStream(stream);   // the stream must outlive the bundle
                if (bundle == null) throw new InvalidDataException("the shaders cannot be read");
                foreach (Shader s in bundle.LoadAllAssets<Shader>())
                {
                    if (!s.isSupported) throw new NotSupportedException(s.name + " is not supported on " + SystemInfo.graphicsDeviceType);
                    Shaders[s.name] = s;
                }
            }
            unpacking = Task.Run(() => Unpack(Data, null));
        }

        private static void Unpack(Dictionary<string, byte[]> into, string without)
        {
            foreach (string n in typeof(FlareAssets).Assembly.GetManifestResourceNames())
            {
                if (!n.StartsWith(Prefix, StringComparison.Ordinal) || !n.EndsWith(".gz", StringComparison.Ordinal)) continue;
                string name = n.Substring(Prefix.Length, n.Length - Prefix.Length - 3);
                if (name == without) continue;
                into[name] = Unzip(typeof(FlareAssets).Assembly.GetManifestResourceStream(n));
            }
        }

        private static byte[] Unzip(Stream s)
        {
            using (s)
            using (var z = new GZipStream(s, CompressionMode.Decompress))
            using (var m = new MemoryStream())
            {
                z.CopyTo(m);
                return m.ToArray();
            }
        }

        // The Black Hawk mod carries the data of its own flare, so that this one stays small. It hands it over by a method on its plugin class:
        // public static Stream BetterFlaresData(), the file still gzipped, or null. Neither mod needs the other.
        private const string Handover = "BetterFlaresData";
        private static readonly string[] BlackHawkMods = { "local.mh60", "local.uh60" };     // the second up to its 1.2.9
        private float askAgain;
        private bool saidNone;

        internal static MethodInfo Giver(Type plugin)
        {
            MethodInfo m = plugin.GetMethod(Handover, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            return m != null && typeof(Stream).IsAssignableFrom(m.ReturnType) ? m : null;
        }

        // ScriptEngine hides the object its plugins sit on, and Unity's ordinary searches pass over hidden objects: this one does not.
        internal static MethodInfo FindGiver()
        {
            foreach (BaseUnityPlugin plugin in Resources.FindObjectsOfTypeAll<BaseUnityPlugin>())
            {
                if (Array.IndexOf(BlackHawkMods, plugin.Info?.Metadata?.GUID) < 0) continue;
                MethodInfo giver = Giver(plugin.GetType());
                if (giver != null) return giver;
            }
            return null;
        }

        // Unpacked beside the game, and made only in a game that has that helicopter. Ask again until it is there.
        internal void AddSmall(TwoFlares look)
        {
            if (small == null)
            {
                if (Time.unscaledTime < askAgain) return;
                askAgain = Time.unscaledTime + 10f;           // an older Black Hawk has none: it may be replaced while the game runs
                MethodInfo giver = FindGiver();
                if (giver == null)
                {
                    if (!saidNone) Plugin.Log.LogInfo("No flare data found in the Black Hawk mod: it drops the usual flares for now.");
                    saidNone = true;
                    return;
                }
                small = Task.Run(() =>
                {
                    var given = (Stream)giver.Invoke(null, null);
                    if (given == null) return null;
                    var d = new Dictionary<string, byte[]>();
                    Unpack(d, "ribbon");
                    d["ribbon"] = Unzip(given);
                    return d;
                });
                return;
            }
            if (!small.IsCompleted) return;
            Task<Dictionary<string, byte[]>> done = small;
            small = null;
            Dictionary<string, byte[]> data = done.GetAwaiter().GetResult();
            if (data != null) look.Add(new RibbonLook(Shaders, data));
        }

        // True once there is an answer; look stays null when there is nothing to draw with.
        internal bool Finish(out IFlareLook look)
        {
            look = null;
            if (unpacking == null || !unpacking.IsCompleted) return false;
            Task done = unpacking;
            unpacking = null;
            if (done.IsFaulted) throw done.Exception.GetBaseException();
            look = Make();
            Data.Clear();
            return true;
        }

        internal void Release()
        {
            try { unpacking?.Wait(3000); } catch (Exception) { }
            unpacking = null;
            try { small?.Wait(3000); } catch (Exception) { }
            small = null;
            Shaders.Clear();
            Data.Clear();
            if (bundle != null) bundle.Unload(true);
            bundle = null;
            stream?.Dispose();
            stream = null;
        }

        private static Stream Open(string name) => typeof(FlareAssets).Assembly.GetManifestResourceStream(Prefix + name);
    }
}
