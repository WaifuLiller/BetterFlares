using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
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

        internal readonly Dictionary<string, Shader> Shaders = new Dictionary<string, Shader>();   // by the name in the shader
        internal readonly Dictionary<string, byte[]> Data = new Dictionary<string, byte[]>();      // by file name without .gz

        private IFlareLook Make()
        {
            if (Shaders.ContainsKey("BetterFlares/RibbonSmoke") && Data.ContainsKey("ribbon")) return new RibbonLook(Shaders, Data);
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
            unpacking = Task.Run(() =>
            {
                foreach (string n in typeof(FlareAssets).Assembly.GetManifestResourceNames())
                {
                    if (!n.StartsWith(Prefix, StringComparison.Ordinal) || !n.EndsWith(".gz", StringComparison.Ordinal)) continue;
                    using Stream s = typeof(FlareAssets).Assembly.GetManifestResourceStream(n);
                    using var z = new GZipStream(s, CompressionMode.Decompress);
                    using var m = new MemoryStream();
                    z.CopyTo(m);
                    Data[n.Substring(Prefix.Length, n.Length - Prefix.Length - 3)] = m.ToArray();
                }
            });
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
