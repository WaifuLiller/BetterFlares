using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace BetterFlares
{
    // The game's own map of the shadows its clouds throw (the picture its sun shines through), read back around the camera a few
    // times a second, so that each piece of smoke gets the sun that reaches that place. It also holds what other mods paint into
    // the clouds, which the game's one figure for the whole map does not.
    internal sealed class CloudShade
    {
        private const int Dots = 96;                    // of the map, each way: some 15 km at 156 m a dot
        private const float Every = 0.2f, Old = 2f;     // seconds
        private readonly float[] sun = new float[Dots * Dots];
        private Look now, coming;
        private bool waiting, have;
        private float askedAt = -9f, gotAt = -9f, bottom, top = 1f;
        private int asks;

        private struct Look { public Matrix4x4 ToLamp; public Vector3 World; public Vector2 Offset, Size; public int X, Y, W, H, Wide, High; }

        internal bool On { get; private set; }          // there is a map to go by
        internal bool Ready => !On || have;

        // Every frame. map: the sun's picture, null for none. world: where the map's origin lies now. low, high: the heights the clouds fill, in the world.
        internal void Update(RenderTexture map, Transform lamp, Vector2 offset, Vector2 size, Vector3 world, Vector3 eye, float low, float high, float time)
        {
            On = map != null && lamp != null && size.x > 1f && size.y > 1f && SystemInfo.supportsAsyncGPUReadback;
            if (!On) { have = false; return; }
            bottom = low - world.y; top = Mathf.Max(high - world.y, bottom + 1f);
            if (time - gotAt > Old || time < gotAt) have = false;
            if (waiting && Mathf.Abs(time - askedAt) < Old || time - askedAt < Every && time >= askedAt) return;
            var l = new Look { ToLamp = lamp.worldToLocalMatrix, World = world, Offset = offset, Size = size, Wide = map.width, High = map.height, W = Mathf.Min(Dots, map.width), H = Mathf.Min(Dots, map.height) };
            Vector2 at = Place(l, eye);
            l.X = Mathf.Clamp((int)at.x - l.W / 2, 0, l.Wide - l.W); l.Y = Mathf.Clamp((int)at.y - l.H / 2, 0, l.High - l.H);
            coming = l; waiting = true; askedAt = time; int mine = ++asks;
            AsyncGPUReadback.Request(map, 0, l.X, l.W, l.Y, l.H, 0, 1, TextureFormat.RHalf, r => Got(r, mine));
        }

        private void Got(AsyncGPUReadbackRequest r, int which)
        {
            if (which != asks) return;                  // given up on, or forgotten since
            waiting = false;
            if (r.hasError) return;
            NativeArray<ushort> d = r.GetData<ushort>();
            if (d.Length < coming.W * coming.H) return;
            for (int i = 0; i < coming.W * coming.H; i++) sun[i] = Mathf.Clamp01(Mathf.HalfToFloat(d[i]));
            now = coming; have = true; gotAt = askedAt;
        }

        internal void Forget() { asks++; waiting = have = false; askedAt = gotAt = -9f; }

        private static Vector2 Place(in Look l, Vector3 p)
        {
            Vector3 q = l.ToLamp.MultiplyPoint3x4(p);
            return new Vector2((0.5f + (q.x - l.Offset.x) / l.Size.x) * l.Wide, (0.5f + (q.y - l.Offset.y) / l.Size.y) * l.High);
        }

        // How much of the sun reaches this place through the clouds, 0..1. In the clouds it comes back, and above them there is all of it.
        internal float At(Vector3 p, Vector3 world)
        {
            if (!On || !have) return 1f;
            float under = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(bottom, top, p.y - world.y));
            if (under <= 0f) return 1f;
            Vector2 at = Place(now, p - world + now.World);
            float x = Mathf.Clamp(at.x - 0.5f - now.X, 0f, now.W - 1.001f), y = Mathf.Clamp(at.y - 0.5f - now.Y, 0f, now.H - 1.001f);
            int i = (int)x, j = (int)y, k = j * now.W + i; x -= i; y -= j;
            float s = Mathf.Lerp(Mathf.Lerp(sun[k], sun[k + 1], x), Mathf.Lerp(sun[k + now.W], sun[k + now.W + 1], x), y);
            return Mathf.Lerp(1f, s, under);
        }
    }
}
