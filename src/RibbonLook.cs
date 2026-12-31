using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace BetterFlares
{
    // Flares drawn as smoke tubes along their real path, filled with simulated smoke, plus a simulated burning head.
    // Positions are kept in the moving air (map position minus how far the wind has carried it), so old smoke drifts
    // without touching its data: each finished stretch of trail is sent to the graphics card once.
    internal sealed class RibbonLook : IFlareLook, IFlareLookExtras
    {
        // Looks, in the units of the light passed to Draw (sunlit white is about the sun's colour).
        internal float CoreGain = 60f, FlameGain = 34f, FlameWide = 1.05f, FlameLong = 1f, GlowGain = 2.5f, SparkGain = 14f, LightPower = 24f, SmokeGain = 1f, SmokeLife = 20f, Steps = 1f;
        // Another kind of flare, with data of its own: how wide its trail is against the shader's own figure, how much smoke it gives, how long that
        // stays, and how near it counts when it is as far away as other smoke. As they stand here: the flare that every aircraft drops.
        internal float Width = 1f, Smoke = 1f, Lasts = 1f, Nearer = 0.998f;
        internal bool Shreds;     // its smoke is torn to shreds at once in the rough air by a helicopter, and gone sooner
        internal Color FlareTint = new Color(1f, 0.52f, 0.2f);

        internal Camera Only = null;                       // for tests: draw in this camera alone
        private float brightness = 1f;
        private bool clouds;

        private const int MaxTrails = 2048, MaxDone = 24576, MostDone = 12000, Buckets = 2048, Sparks = 20, Bits = 30, Threads = 60, MostPops = 32;
        private const float MostSmoke = 60f, LongestStretch = 9f, TurnCos = 0.985f, LongestTime = 0.36f, LoadAtOneMetrePerSecond = 162f, Rise = 1.5f;

        [StructLayout(LayoutKind.Sequential)]
        private struct Seg
        {
            public Vector3 P0; public float B0; public Vector3 P1; public float B1; public Vector3 N0; public float S0; public Vector3 N1; public float S1;
            public Vector3 A0; public float M0; public Vector3 A1; public float M1; public float Seed, Id, Wide, Spare; public float T0, T1, Pad0, Pad1;    // T: how torn the smoke is at both ends, 0 to 1
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Head { public Vector3 P; public float Power; public Vector3 Axis; public float Speed; public float Seed, Age, Heat, Size; public Vector3 From; public float Clear; public Vector3 Thrown; public float Pop; public Vector3 Plane; public float Launched; }

        private struct Trail { public bool Used, Launched; public Seg Live; public Vector3 Air, From, Thrown, Plane; public int Id, Chain; public float Heat, Speed, Born, Load, Clear, ClearGoal, Fine, Pop; public int Last; }

        private readonly Trail[] trails = new Trail[MaxTrails];
        private readonly Stack<int> free = new Stack<int>();
        private readonly Dictionary<int, int> slotOf = new Dictionary<int, int>();
        private readonly int[] owner = new int[MaxDone];      // whose a finished stretch is; -1 while it fades, 0 once gone
        private int lastId;
        private readonly List<int> burning = new List<int>(MaxTrails);
        private readonly Seg[] live = new Seg[MaxTrails], done = new Seg[MaxDone];
        private readonly Vector3[] mid = new Vector3[MaxDone];
        private int first, count, sentTo;                     // ring of finished stretches
        private readonly Head[] heads = new Head[MaxTrails];
        private readonly uint[] slotToHead = new uint[MaxTrails];
        private readonly uint[] item = new uint[MaxDone + 2 * MaxTrails], order = new uint[MaxDone + 2 * MaxTrails];
        private readonly ushort[] key = new ushort[MaxDone + 2 * MaxTrails];
        private readonly int[] bucket = new int[Buckets + 1];
        private readonly ComputeBuffer segBuffer, headBuffer, slotBuffer, orderBuffer, sunBuffer;
        private readonly SmokeShade shade3 = new SmokeShade();
        private readonly Vector2[] sunNow = new Vector2[MaxDone], sunGoal = new Vector2[MaxDone]; private readonly SunIn[] sunSend = new SunIn[MaxTrails + MaxDone];
        private readonly float[] left = new float[MaxDone];   // 1, and down to 0 when its trail is dropped
        private Task shading; 
        private float[][] bend;                               // the long bends of the shader's _Wander, for Cull
        private readonly float[] thick = new float[6 * Tiles * Tiles];
        private const int Tiles = 24;
        private readonly Texture3D smoke, shade, flame;
        private readonly Texture2D wander;
        private readonly Material smokeMaterial, glowMaterial, popMaterial;
        private readonly int crumbs; private readonly ComputeBuffer popInfo, popTrack;
        private readonly float[] pops = new float[MostPops];
        private Vector3 anchor, drift;
        private bool anchored;
        private float clock;

        internal int Stretches => count;

        internal RibbonLook(IDictionary<string, Shader> shaders, IDictionary<string, byte[]> data)
        {
            smokeMaterial = new Material(shaders["BetterFlares/RibbonSmoke"]) { hideFlags = HideFlags.HideAndDontSave };
            glowMaterial = new Material(shaders["BetterFlares/RibbonGlow"]) { hideFlags = HideFlags.HideAndDontSave };
            byte[] file = data["ribbon"];
            using (var r = new BinaryReader(new MemoryStream(file, false)))
            {
                if (r.ReadInt32() != 0x52494243) throw new InvalidDataException("not a ribbon file");
                int ages = r.ReadInt32(), along = r.ReadInt32(), n = r.ReadInt32(), fz = r.ReadInt32(), fn = r.ReadInt32(); r.ReadInt32(); int shadeAlong = r.ReadInt32();
                float half = r.ReadSingle(), shadeScale = r.ReadSingle(), fps = r.ReadSingle(), period = r.ReadSingle();
                float[] F(int k) { var a = new float[k]; for (int i = 0; i < k; i++) a[i] = r.ReadSingle(); return a; }
                float[] age = F(ages), scale = F(ages), scale2 = F(ages), repeat = F(ages), repeat2 = F(ages), fm = F(16);
                var info = new Vector4[ages * 2];
                for (int i = 0; i < ages; i++) { info[i] = new Vector4(age[i], scale[i], repeat[i]); info[ages + i] = new Vector4(age[i], scale2[i], repeat2[i]); }
                smokeMaterial.SetVectorArray("_SmokeAge", info);
                smokeMaterial.SetVector("_BakeInfo", new Vector4(half, shadeScale, fps, period));
                smokeMaterial.SetVectorArray("_FlameBox", new[] { new Vector4(fm[0], fm[1], fm[2], fm[3]), new Vector4(fm[4], fm[5], fm[6], fm[7]), new Vector4(fm[8], fm[9], fm[10], fm[11]), new Vector4(fm[12], fm[13], fm[14], fm[15]) });
                smoke = Volume(file, r, along, n * 4, n * 4, TextureFormat.BC4, 5, true);
                shade = Volume(file, r, shadeAlong, n * 2, n * 2, TextureFormat.RGBA32, 3, true);
                flame = Volume(file, r, fz, fn * 4, fn * 32, TextureFormat.BC5, 4, false);
            }
            smokeMaterial.SetTexture("_Smoke", smoke); smokeMaterial.SetTexture("_Shade", shade); smokeMaterial.SetTexture("_Flame", flame);
            if (data.TryGetValue("wake", out byte[] air)) wake = new FlareWake(air);
            wander = Wander(); smokeMaterial.SetTexture("_Wander", wander);
            segBuffer = new ComputeBuffer(MaxTrails + MaxDone, Marshal.SizeOf(typeof(Seg)));
            headBuffer = new ComputeBuffer(MaxTrails, Marshal.SizeOf(typeof(Head)));
            slotBuffer = new ComputeBuffer(MaxTrails, 4);
            orderBuffer = new ComputeBuffer(order.Length, 4);
            sunBuffer = new ComputeBuffer(MaxTrails + MaxDone, 20);
            smokeMaterial.SetBuffer("_Segs", segBuffer); smokeMaterial.SetBuffer("_Heads", headBuffer); smokeMaterial.SetBuffer("_SlotToHead", slotBuffer); smokeMaterial.SetBuffer("_Order", orderBuffer); smokeMaterial.SetBuffer("_SunIn", sunBuffer);
            glowMaterial.SetBuffer("_Heads", headBuffer); glowMaterial.SetInt("_PerHead", 2 + Sparks + Bits); glowMaterial.SetInt("_Sparks", Sparks);
            popMaterial = new Material(glowMaterial) { hideFlags = HideFlags.HideAndDontSave }; popMaterial.SetBuffer("_Heads", headBuffer); popMaterial.SetInt("_PerHead", 0); 
            if (data.TryGetValue("pop", out byte[] sparks))
            {
                using var p = new BinaryReader(new MemoryStream(sparks, false)); if (p.ReadInt32() != 0x53504F50) throw new InvalidDataException("not a pop file");
                int bursts = p.ReadInt32(), grains = p.ReadInt32(), moments = p.ReadInt32(); float seconds = p.ReadSingle(); int n = bursts * grains;
                popInfo = new ComputeBuffer(n, 16); popInfo.SetData(p.ReadBytes(n * 16)); popTrack = new ComputeBuffer(n * moments, 8); popTrack.SetData(p.ReadBytes(n * moments * 8));
                foreach (Material m in new[] { popMaterial, glowMaterial })    // both, as they share a shader
                {
                    m.SetBuffer("_PopInfo", popInfo); m.SetBuffer("_PopTrack", popTrack); m.SetVector("_PopSize", new Vector4(bursts, grains, moments, seconds));
                    m.SetTexture("_Smoke", smoke); m.SetVector("_BakeInfo", smokeMaterial.GetVector("_BakeInfo"));
                }
                crumbs = grains + Threads * 8; popMaterial.SetInt("_Crumbs", crumbs);
            }
            Clear();
        }

        private static Texture3D Volume(byte[] file, BinaryReader r, int w, int h, int d, TextureFormat format, int mips, bool wrap)
        {
            int length = r.ReadInt32(), at = (int)r.BaseStream.Position;
            r.BaseStream.Position += length;
            var t = new Texture3D(w, h, d, GraphicsFormatUtility.GetGraphicsFormat(format, false), TextureCreationFlags.MipChain, mips) { filterMode = FilterMode.Trilinear, wrapModeU = wrap ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, wrapModeV = TextureWrapMode.Clamp, wrapModeW = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            for (int m = 0; m < mips; m++)
            {
                t.SetPixelData(file, m, at);
                int texels = (w >> m) * (h >> m) * (d >> m);
                at += format == TextureFormat.BC4 ? texels / 2 : format == TextureFormat.BC5 ? texels : texels * 4;
            }
            t.Apply(false, true);
            return t;
        }

        // Smooth random curves that bend the trails: in row 0 short and medium bends, in row 1 long bends and thick and thin stretches.
        private Texture2D Wander()
        {
            const int W = 2048;
            var px = new Color[W * 2]; var rnd = new System.Random(11);
            float[] Curve(int points)
            {
                var v = new float[points]; for (int i = 0; i < points; i++) v[i] = (float)rnd.NextDouble() * 2f - 1f;
                var a = new float[W];
                for (int i = 0; i < W; i++)
                {
                    float x = (float)i / W * points; int j = (int)x; float f = x - j;
                    float p0 = v[(j + points - 1) % points], p1 = v[j % points], p2 = v[(j + 1) % points], p3 = v[(j + 2) % points];
                    a[i] = Mathf.Clamp(0.5f * (2f * p1 + (p2 - p0) * f + (2f * p0 - 5f * p1 + 4f * p2 - p3) * f * f + (3f * p1 - p0 - 3f * p2 + p3) * f * f * f), -1f, 1f);
                }
                return a;
            }
            for (int row = 0; row < 2; row++)
            {
                int near = row == 0 ? 430 : 53, wide = row == 0 ? 157 : 97;    // points along 600 m
                float[] x = Curve(near), y = Curve(near), z = Curve(wide), w = Curve(wide);
                if (row == 1) bend = new[] { x, y, z, w };
                for (int i = 0; i < W; i++) px[row * W + i] = new Color(x[i] * 0.5f + 0.5f, y[i] * 0.5f + 0.5f, z[i] * 0.5f + 0.5f, w[i] * 0.5f + 0.5f);
            }
            var t = new Texture2D(W, 2, TextureFormat.RGBAHalf, false, true) { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            t.SetPixels(px); t.Apply(false, true);
            return t;
        }

        private static Vector3 Across(Vector3 n, Vector3 old)
        {
            Vector3 a = old - n * Vector3.Dot(n, old);
            if (a.sqrMagnitude < 1e-4f) a = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right);
            return a.normalized;
        }

        public int Begin(Vector3 pos, Vector3 vel, float burnTime, float seed)
        {
            Catch();
            if (free.Count == 0) return -1;
            if (!anchored) { anchor = pos; anchored = true; }
            int slot = free.Pop();
            Vector3 n = vel.sqrMagnitude > 0.01f ? vel.normalized : Vector3.down;
            seed = Mathf.Repeat(Mathf.Sin(seed * 12.9898f + 1f) * 4375.8545f, 1f);
            float other = Mathf.Repeat(seed * 61.7f, 1f);
            ref Trail t = ref trails[slot];
            t = new Trail { Used = true, Id = ++lastId, Air = vel, Thrown = vel, Speed = vel.magnitude, Born = clock, Load = Mathf.Lerp(0.6f, 1.45f, other) * Smoke, Clear = 1f, ClearGoal = 1f, Fine = LongestStretch, Last = -1, Chain = -1 };
            t.Live.P0 = t.Live.P1 = t.From = pos - anchor - drift; t.Live.N0 = t.Live.N1 = n; t.Live.A0 = t.Live.A1 = Across(n, Vector3.up);
            t.Live.B0 = t.Live.B1 = clock; t.Live.S0 = t.Live.S1 = seed * 300f; t.Live.M0 = t.Live.M1 = 0f; t.Live.Seed = seed; t.Live.Id = slot; t.Live.Wide = Mathf.Lerp(0.75f, 1.3f, Mathf.Repeat(seed * 23.3f, 1f)) * Width;
            burning.Add(slot);
            slotOf[t.Id] = slot;
            return t.Id;
        }

        public void Move(int id, Vector3 pos, Vector3 airVel, float heat, float dt)
        {
            Catch();
            if (!slotOf.TryGetValue(id, out int slot)) return;
            ref Trail t = ref trails[slot];
            Vector3 p = pos - anchor - drift, path = airVel - Vector3.up * Rise;    // hot smoke rises away from the flare
            float speed = path.magnitude, air = airVel.magnitude, now = clock + dt;
            Vector3 n = path / speed;
            if (!(speed > 0.01f)) n = t.Live.N1;
            if (Vector3.Dot(n, t.Live.N1) < 0.7f) { Finish(ref t); t.Chain = -1; t.Live.N0 = n; t.Live.A0 = Across(n, t.Live.A0); }   // hit something: a new piece of trail
            float step = (p - t.Live.P1).magnitude;
            t.Live.P1 = p; t.Live.B1 = now; t.Live.S1 += Mathf.Max(step, Rise * dt); t.Live.N1 = n; t.Live.A1 = Across(n, t.Live.A0);
            t.Live.M1 = LoadAtOneMetrePerSecond / Mathf.Max(air, 14f) * t.Load * Mathf.Sqrt(Mathf.Clamp01(heat));
            t.Air = airVel; t.Speed = air; t.Heat = heat;
            if (t.Live.S1 - t.Live.S0 > (t.Live.M0 > 0f ? t.Fine : Mathf.Min(t.Fine, 3f)) || now - t.Live.B0 > LongestTime || Vector3.Dot(n, t.Live.N0) < TurnCos) Finish(ref t);
        }

        private void Finish(ref Trail t)
        {
            if (t.Live.S1 - t.Live.S0 > 0.02f)
            {
                if (count == MaxDone) Forget();
                int i = (first + count++) % MaxDone;
                hidden[i] = false; left[i] = 1f; done[i] = t.Live; done0[i] = new SmokeShade.Piece { P0 = t.Live.P0, P1 = t.Live.P1, B0 = t.Live.B0, B1 = t.Live.B1, Load = 0.5f * (t.Live.M0 + t.Live.M1) }; mid[i] = (t.Live.P0 + t.Live.P1) * 0.5f; owner[i] = t.Id;
                float shade = t.Last >= 0 ? sunNow[t.Last].y : 1f; sunNow[i] = sunGoal[i] = new Vector2(shade, shade); Join(ref t, i); t.Last = i;
                lit[i] = litNow[i] = before[i] >= 0 ? litNow[before[i]] : 1f; unseen[i] = true; fresh.Enqueue(i);
            }
            t.Live.P0 = t.Live.P1; t.Live.N0 = t.Live.N1; t.Live.A0 = t.Live.A1; t.Live.B0 = t.Live.B1; t.Live.S0 = t.Live.S1; t.Live.M0 = t.Live.M1;
        }

        public void End(int id)
        {
            Catch();
            if (!slotOf.TryGetValue(id, out int slot)) return;
            trails[slot].Live.M1 = 0f;
            Finish(ref trails[slot]);
            trails[slot].Used = false;
            slotOf.Remove(id);
            burning.Remove(slot);
            free.Push(slot);
        }

        public void Tune(float smokeAmount, float smokeSeconds, float bright, bool volumetricClouds)
        {
            SmokeGain = smokeAmount; SmokeLife = Mathf.Clamp(smokeSeconds * Lasts, 1f, MostSmoke); brightness = bright; clouds = volumetricClouds;
        }

        public void Launch(int id, Vector3 planeVel, Vector3 thrown, float pop)
        {
            Catch();
            if (!slotOf.TryGetValue(id, out int slot)) return;
            ref Trail t = ref trails[slot];
            t.Launched = true; t.Pop = pop; t.Plane = planeVel; t.Thrown = planeVel + thrown * 0.6f;
        }

        public void Drop(int id)
        {
            End(id);
            for (int k = 0, i = first; k < count; k++) { if (owner[i] == id) owner[i] = -1; if (++i == MaxDone) i = 0; }    // fades within two seconds
        }

        public void Draw(Camera cam, Vector3 mapToWorld, Vector3 wind, in FlareLight light, float now, float dt)
        {
            Catch(); clock += dt;
            while (count > 0 && (owner[first] == 0 || clock - done[first].B1 > SmokeLife)) Forget();
            if (count == 0 && burning.Count == 0) { Clear(); clock = 0f; return; }
            Transform ct = cam.transform; Vector3 eye = ct.position;
            Vector3 off = new Vector3((float)((double)anchor.x + mapToWorld.x + drift.x), (float)((double)anchor.y + mapToWorld.y + drift.y), (float)((double)anchor.z + mapToWorld.z + drift.z));

            // Too much of it: the oldest smoke of all fades, so that new flares never have to go without.
            for (int k = count - MostDone, i = first; k > 0; k--) { if (owner[i] > 0) owner[i] = -1; if (++i == MaxDone) i = 0; }
            // Stretches finished since the last frame
            int end = (first + count) % MaxDone;
            if (sentTo != end)
            {
                if (end > sentTo) segBuffer.SetData(done, sentTo, MaxTrails + sentTo, end - sentTo);
                else { segBuffer.SetData(done, sentTo, MaxTrails + sentTo, MaxDone - sentTo); if (end > 0) segBuffer.SetData(done, 0, MaxTrails, end); }
                sentTo = end;
            }
            if (stirHi >= stirLo) segBuffer.SetData(done, stirLo, MaxTrails + stirLo, stirHi - stirLo + 1);
            stirLo = int.MaxValue; stirHi = -1;

            Vector3 look = off - eye;
            int items = 0, alight = burning.Count, popping = 0;
            Cull(eye - off, alight);
            bool skip = cullValid && (eye - off - cullEyeNow).sqrMagnitude < 15f * 15f;    // a new view starts with everything
            Array.Clear(bucket, 0, bucket.Length);
            for (int i = 0; i < slotToHead.Length; i++) slotToHead[i] = 0xffffffffu;
            for (int h = 0; h < alight; h++)
            {
                int id = burning[h]; ref Trail t = ref trails[id];
                float age = clock - t.Born, seed = t.Live.Seed;
                float flicker = 1f + 0.14f * (Mathf.PerlinNoise(clock * 14f, seed * 91f) - 0.5f) + 0.14f * (Mathf.PerlinNoise(clock * 27f, seed * 57f + 9f) - 0.5f);
                float heat = Mathf.Clamp01(t.Heat) * Mathf.Clamp01(age / 0.12f + 0.15f) * (1f + 0.1f * Mathf.Exp(-age * 4f)) * flicker;
                Vector3 axis = -t.Air + Vector3.up * 5f; axis = axis.sqrMagnitude > 0.01f ? axis.normalized : Vector3.up;
                ref Head o = ref heads[h];
                o.P = t.Live.P1; o.Power = LightPower * brightness * heat * heat; o.Axis = axis; o.Speed = t.Speed; o.Seed = seed; o.Age = age; o.Heat = heat;
                if (t.Launched) o.Power *= 0.7f + 4.3f * Mathf.Exp(-age / 1.1f);    // as Blaze in RibbonCommon.cginc
                o.Pop = t.Pop; if (t.Pop > 0f && age < 1f) { if (popping < MostPops) pops[popping++] = h; o.Power *= 1f + 2f * t.Pop * Mathf.Exp(-age * 14f); }
                o.Size = 0.3f + 0.7f * Mathf.Clamp01(heat); o.From = t.From; o.Thrown = t.Thrown; o.Plane = t.Plane; o.Launched = t.Launched ? 1f : 0f; o.Clear = t.Clear = Mathf.Lerp(t.Clear, t.ClearGoal, 1f - Mathf.Exp(-dt * 8f));
                slotToHead[id] = (uint)h; live[h] = t.Live;
                Add(ref items, (uint)h | 0x80000000u, (t.Live.P1 + axis + look).sqrMagnitude);
                Add(ref items, (uint)h, ((t.Live.P0 + t.Live.P1) * 0.5f + look).sqrMagnitude);
            }
            for (int k = 0, i = first; k < count; k++)
            {
                float x = mid[i].x + look.x, y = mid[i].y + look.y, z = mid[i].z + look.z;
                if (owner[i] != 0 && !(skip && hidden[i])) Add(ref items, (uint)(MaxTrails + i), x * x + y * y + z * z);
                if (++i == MaxDone) i = 0;
            }
            // Far to near, by distance to half a percent
            for (int b = 1; b <= Buckets; b++) bucket[b] += bucket[b - 1];
            for (int i = 0; i < items; i++) order[bucket[key[i]]++] = item[i];
            Shown = items;
            if (dt > 0f && light.Sun.maxColorComponent > 0.001f) LookAtSun(mapToWorld, off, light.ToSun.normalized, dt);
            Shade(light.ToSun, alight, dt);

            if (alight > 0) { segBuffer.SetData(live, 0, 0, alight); headBuffer.SetData(heads, 0, 0, alight); }
            slotBuffer.SetData(slotToHead);
            if (items > 0) orderBuffer.SetData(order, 0, 0, items);
            Set(smokeMaterial, off, light, alight);
            smokeMaterial.SetFloat("_SmokeGain", SmokeGain); smokeMaterial.SetFloat("_Life", SmokeLife); smokeMaterial.SetFloat("_Steps", Steps * Mathf.Lerp(1f, 0.3f, (count - 300f) / 1800f)); smokeMaterial.SetFloat("_FlameWide", FlameWide); smokeMaterial.SetFloat("_FlameLong", FlameLong);
            var bounds = new Bounds(eye, Vector3.one * 100000f);
            Slabs(eye, ct.forward);
            if (alight > 0)
            {
                Set(glowMaterial, off, light, alight);
                Graphics.DrawProcedural(glowMaterial, bounds, MeshTopology.Triangles, 6, alight * (2 + Sparks + Bits), Only, null, ShadowCastingMode.Off, false, 0);
            }
            if (popping > 0 && crumbs > 0)
            {
                Set(popMaterial, off, light, alight); popMaterial.SetFloatArray("_Pops", pops);
                Graphics.DrawProcedural(popMaterial, bounds, MeshTopology.Triangles, 6, popping * crumbs, Only, null, ShadowCastingMode.Off, false, 0);
            }
            if (dt > 0f) Send(dt);
            drift += wind * dt;    // for the next frame's positions, which arrive before its Draw
        }

        // Unity sorts whole draws by the distance to their middle, so in one draw all of this smoke would count as nearest and lie over
        // explosions and columns that stand before it. It goes out in slabs, each two hundredths deeper than the one before (with thicker
        // ones a trail close to a column flashed as you flew up to it), each at a middle of its own
        // that never moves, so that no two swap places from one frame to the next. Afterwards bucket[k] is where key k ends.
        // The middles are a hair nearer than those of Missile Smoke, so that two slabs of the same depth always keep the same order.
        private const int SlabKeys = 4;
        private readonly MaterialPropertyBlock slabProps = new MaterialPropertyBlock();
        internal int Draws;
        private void Slabs(Vector3 eye, Vector3 ahead)
        {
            Draws = 0;
            for (int from = 0, slab = 0; slab < Buckets / SlabKeys; slab++)
            {
                int to = bucket[(slab + 1) * SlabKeys - 1];
                if (to == from) continue;
                FloatBits b; b.F = 0f; b.I = (Buckets - 1 - (slab * SlabKeys + SlabKeys / 2) + (127 << 6)) << 17;     // Add(), backwards
                slabProps.SetInt(FirstId, from);
                Graphics.DrawProcedural(smokeMaterial, new Bounds(eye + ahead * (Mathf.Sqrt(b.F) * Nearer), Vector3.one * 100000f), MeshTopology.Triangles, 36, to - from, Only, slabProps, ShadowCastingMode.Off, false, 0);
                from = to; Draws++;
            }
        }
        private static readonly int FirstId = Shader.PropertyToID("_First");

        // ---- The wake of planes. A point of a trail is the far end of a stretch; the near end belongs to the stretch before
        // it, except for the first one of all, whose point is kept at MaxDone + its number.
        private readonly FlareWake wake; private readonly FlareRotor rotors = new FlareRotor();
        private readonly int[] before = new int[MaxDone], after = new int[MaxDone];
        private readonly byte[] inWake = new byte[2 * MaxDone]; private readonly float[] where = new float[2 * MaxDone], carried = new float[2 * MaxDone], load = new float[2 * MaxDone], length = new float[MaxDone], torn = new float[2 * MaxDone];
        private readonly Vector3[] air = new Vector3[2 * MaxDone], normal = new Vector3[2 * MaxDone];
        private readonly Vector3[] pull = new Vector3[MaxDone], goal = new Vector3[MaxDone]; private readonly float[] tears = new float[2 * MaxDone];    // worked out every few frames, applied in every one, or the smoke would flicker
        private int stirLo = int.MaxValue, stirHi = -1, turn;

        public void Plane(int key, Vector3 pos, Vector3 airVel, Vector3 lift, float mass, float span, float density, float strength, Vector3[] engines = null, float[] thrust = null, int count = 0, float rotor = 0f)
        {
            Catch();
            if (wake == null || !anchored) return;
            wake.Strength = strength;
            if (strength > 0f) wake.Fly(key, pos - anchor - drift, airVel, lift, mass, span, density, clock, engines, thrust, count, rotor);
        }

        public void Rotor(Vector3 pos, Vector3 up, float radius, float thrust, Vector3 airVel, float density, float ground, float strength)
        {
            Catch();
            if (wake == null || !anchored || !(strength > 0f)) return;
            wake.Strength = strength; Vector3 at = pos - anchor - drift; if (Shreds) rotors.Beat(at, radius, airVel); rotors.Turn(at, up, radius, thrust, airVel, density, at.y - (pos.y - ground), strength);
        }

        private void Join(ref Trail t, int i)
        {
            before[i] = t.Chain; after[i] = -1; length[i] = Mathf.Max((done[i].P1 - done[i].P0).magnitude, 0.01f);
            if (t.Chain >= 0) after[t.Chain] = i; else Point(MaxDone + i, done[i].P0, done[i].N0, done[i].M0);
            Point(i, done[i].P1, done[i].N1, done[i].M1); t.Chain = i;
            t.Fine = inWake[i] == 0 ? LongestStretch : wake.Fine(inWake[i], where[i], done[i].P1, done[i].N1, LongestStretch);
            if (rotors.Any && rotors.Near(done[i].P1)) t.Fine = Mathf.Min(t.Fine, Shreds ? 1f : 2f);
        }

        private void Point(int n, Vector3 p, Vector3 dir, float smokeThere)
        {
            inWake[n] = 0; carried[n] = 0f; air[n] = Vector3.zero; normal[n] = dir; load[n] = smokeThere; torn[n] = tears[n] = 0f; if (n < MaxDone) pull[n] = goal[n] = Vector3.zero;
            if (wake != null && wake.Strength > 0f) wake.Find(p, ref inWake[n], ref where[n]);
        }

        private const float MergeAt = 0.1f;

        // Do the planes through the ends of these stretches cross inside the smoke? 0: well outside it, 1: in it.
        private static float Crossed(in Seg g, float wide)
        {
            float l = (g.P1 - g.P0).magnitude, reach = (g.N1 - g.N0).magnitude * wide * 1.5f;
            return Mathf.Clamp01((reach / Mathf.Max(l, 0.01f) - 0.08f) * 6f);
        }

        // Two stretches pushed together until they are much shorter than their smoke is wide become one: b goes, i reaches back over it.
        private void Merge(int b, int i)
        {
            ref Seg o = ref done[b]; ref Seg g = ref done[i]; int a = before[b], n = MaxDone + i, m = MaxDone + b;
            g.P0 = o.P0; g.N0 = o.N0; g.A0 = o.A0; g.B0 = o.B0; g.S0 = o.S0; g.M0 = o.M0; g.T0 = o.T0; g.Pad0 = o.Pad0; length[i] += length[b];
            done0[i].P0 = o.P0; done0[i].B0 = o.B0; mid[i] = (g.P0 + g.P1) * 0.5f; before[i] = a;
            if (a >= 0) after[a] = i;
            else { inWake[n] = inWake[m]; where[n] = where[m]; carried[n] = carried[m]; load[n] = load[m]; torn[n] = torn[m]; tears[n] = tears[m]; air[n] = air[m]; normal[n] = normal[m]; }
            before[b] = after[b] = -1; owner[b] = 0; done0[b].Load = 0f;
        }

        // The oldest stretch goes; the next of its trail keeps the point between them.
        private void Forget()
        {
            int i = first, j = after[i];
            if (j >= 0) { before[j] = -1; int n = MaxDone + j; inWake[n] = inWake[i]; where[n] = where[i]; carried[n] = carried[i]; load[n] = load[i]; torn[n] = torn[i]; tears[n] = tears[i]; air[n] = air[i]; normal[n] = normal[i]; }
            first = (first + 1) % MaxDone; count--;
        }

        // Carries the smoke along with the air behind the planes. The air is asked for a quarter of the points each frame, an eighth of the old ones;
        // all of them move in every frame.
        private void Stir(float dt)
        {
            stirLo = int.MaxValue; stirHi = -1;
            if (wake == null || dt <= 0f || wake.Strength <= 0f || !wake.Any && !rotors.Any) return;
            wake.Begin(); turn++; float e8 = 1f - Mathf.Exp(-8f * dt), e6 = 1f - Mathf.Exp(-6f * dt);
            for (int k = 0, i = first; k < count; k++, i = i + 1 == MaxDone ? 0 : i + 1)
            {
                if (owner[i] == 0) continue;
                int b = before[i]; ref Seg g = ref done[i]; int every = air[i].sqrMagnitude > 16f ? 2 : clock - g.B1 > 3f ? 8 : 4; bool now = ((i + turn) & (every - 1)) == 0, moved = false;
                if (b >= 0) { if (carried[b] > 0f) { g.P0 = done[b].P1; moved = true; } }
                else if (Carry(MaxDone + i, ref g.P0, dt, now, every)) moved = true;
                if (Carry(i, ref g.P1, dt, now, every)) moved = true;
                if (torn[i] > 0.05f) { g.P1 += pull[i] * dt; if (goal[i] != Vector3.zero) { Vector3 v = Vector3.Lerp(g.N1, goal[i], e8); if (v.sqrMagnitude > 0.02f) g.N1 = v.normalized; } }
                g.T1 = torn[i]; if (b >= 0) { g.T0 = torn[b]; g.N0 = done[b].N1; } else g.T0 = torn[MaxDone + i];
                // Where they do, the two stretches fade into each other: as much on one side as on the other.
                if (b >= 0 && torn[b] > 0.01f) { ref Seg o = ref done[b]; float wide = Wide(clock - o.B1, torn[b]), to = Mathf.Max(Crossed(o, wide), Crossed(g, wide)); o.Pad1 = g.Pad0 = Mathf.Lerp(o.Pad1, to, e6); }
                if (!moved) continue;
                if (now && b >= 0 && torn[b] > 0.05f)
                {   // torn smoke is wide and soft: its sharp kinks even out
                    float gap = (g.P1 - done[b].P0).magnitude * 0.5f, wide = Wide(clock - done[b].B1, torn[b]);
                    if (gap < MergeAt * wide && torn[b] > 0.3f && torn[i] > 0.3f && after[i] >= 0) { Merge(b, i); b = before[i]; if (b < 0) { stirLo = Mathf.Min(stirLo, i); stirHi = Mathf.Max(stirHi, i); continue; } }
                    ref Seg o = ref done[b];
                    // the more so where they lie much closer together than the smoke is wide
                    float even = 2.5f + 35f * Mathf.Clamp01(wide / Mathf.Max(gap, 0.05f) - 0.6f);
                    float time = every * dt; pull[b] = ((o.P0 + g.P1) * 0.5f - o.P1) * ((1f - Mathf.Exp(-even * torn[b] * time)) / time);
                }
                mid[i] = (g.P0 + g.P1) * 0.5f; done0[i].P0 = g.P0; done0[i].P1 = g.P1;
                if (now) { if (b >= 0) Bend(b, i, ref done[b], ref g); else End0(i, ref g); }
                if (i < stirLo) stirLo = i; if (i > stirHi) stirHi = i; if (now && b >= 0) { if (b < stirLo) stirLo = b; if (b > stirHi) stirHi = b; }
            }
            foreach (int slot in burning)
            {
                ref Trail t = ref trails[slot]; int b = t.Chain; if (b < 0 || carried[b] <= 0f) continue;
                t.Live.P0 = done[b].P1; Bend(b, -1, ref done[b], ref t.Live); if (b < stirLo) stirLo = b; if (b > stirHi) stirHi = b;
            }
        }

        // The air's work on the smoke is done beside the game, between the end of one Draw and the first call of the next frame, so the
        // smoke shows it one frame later. Taken up by whoever comes first: another processor core, or the game itself when it needs the
        // answer and nobody has begun. Every way in from outside that touches the smoke must Catch() first.
        private sealed class Turn { internal int Taken; internal float Dt; }    // one for each frame: a late worker must not take the next frame's
        private Task stirring; private Turn turnNow;
        internal double WaitMs; internal int Waits, Inline;

        private void Send(float dt)
        {
            if (wake == null || wake.Strength <= 0f || !wake.Any && !rotors.Any) { rotors.Clear(); return; }
            Turn job = turnNow = new Turn { Dt = dt };
            stirring = Task.Run(() => { if (System.Threading.Interlocked.Exchange(ref job.Taken, 1) == 0) Stir(job.Dt); });
        }

        private void Catch()
        {
            if (stirring == null) return;
            Task t = stirring; stirring = null;
            try
            {
                if (System.Threading.Interlocked.Exchange(ref turnNow.Taken, 1) == 0) { Inline++; Stir(turnNow.Dt); return; }     // not begun yet: here, as before
                if (!t.IsCompleted)
                {
                    long from = System.Diagnostics.Stopwatch.GetTimestamp();
                    try { t.Wait(); } catch (AggregateException) { }
                    WaitMs += (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; Waits++;
                }
                if (t.IsFaulted) throw t.Exception.GetBaseException();
            }
            finally { rotors.Clear(); }
        }

        private bool Carry(int n, ref Vector3 p, float dt, bool now, int every)
        {
            if (wake.Sweeps > 0 && wake.Swept(p, ref inWake[n], ref where[n])) now = true;
            bool blown = rotors.Any && rotors.Near(p);
            if (inWake[n] == 0 && !blown) { air[n] = Vector3.zero; tears[n] = 0f; return carried[n] > 0f; }
            if (now)
            {
                if (inWake[n] == 0) air[n] = Vector3.zero;
                else if (!wake.Air(inWake[n], where[n], p + air[n] * (0.5f * every * dt), clock, out air[n])) inWake[n] = 0;
                if (Shreds) air[n] *= 0.25f;     // a rotor's wake is many small swirls, not the two large ones of a wing
                float flow = air[n].magnitude, tear = 0f;
                if (inWake[n] != 0)
                {
                    float rate = wake.Churn(inWake[n], where[n], p, clock, out Vector3 toss); air[n] += toss;
                    tear = rate;
                }
                if (blown) { tear += rotors.Air(p, clock, out Vector3 wash); air[n] += wash; if (Shreds) { tear += 9f * rotors.Shred(p, clock, out Vector3 toss); air[n] += toss; } flow = air[n].magnitude; }
                tears[n] = tear;
                carried[n] += flow * every * dt;
            }
            if (tears[n] > 0f) torn[n] += (1f - torn[n]) * (1f - Mathf.Exp(-tears[n] * dt));
            if (Shreds && torn[n] > 0.05f) load[n] *= Mathf.Exp(-0.25f * torn[n] * dt);
            p += air[n] * dt;
            return carried[n] > 0f;
        }

        // The radius of the smoke, as the shader has it.
        private float Wide(float age, float torn) => Width * (0.15f + 0.65f * Mathf.Pow(Mathf.Max(age, 0.001f), 0.68f)) * (1f + 3.4f * torn);

        // The shared end of two stretches: turned to lie between them, and thinner where the air has drawn the trail out.
        private void Bend(int b, int i, ref Seg one, ref Seg two)
        {
            Vector3 d0 = one.P1 - one.P0, d1 = two.P1 - two.P0; float l0 = d0.magnitude, l1 = d1.magnitude; if (l0 < 0.01f) return;
            Vector3 n = d0 / l0; float was = length[b], now = l0; if (l1 > 0.05f) { n += d1 / l1; if (i >= 0) { was += length[i]; now += l1; } }
            if (i >= 0 && torn[b] > 0.05f)
            {   // Stretches shorter than the smoke is wide must be cut alike, or the cuts cross inside it: they follow the trail's course over that width.
                float wide = Wide(clock - one.B1, torn[b]); Vector3 from = one.P0, to = two.P1; int x = b, y = i, steps = 0;
                while (steps++ < 10 && (to - from).sqrMagnitude < 4f * wide * wide)
                {
                    if (x >= 0 && (x = before[x]) >= 0) from = done[x].P0; if (y >= 0 && (y = after[y]) >= 0) to = done[y].P1; if (x < 0 && y < 0) break;
                }
                Vector3 course = to - from; if (steps > 1 && course.sqrMagnitude > 0.1f * wide * wide) n = course.normalized * n.magnitude;
            }
            float share = Mathf.Clamp01(carried[b] * 0.7f); n = n.sqrMagnitude > 0.02f ? Vector3.Lerp(normal[b], n.normalized, share).normalized : one.N1; if (n.sqrMagnitude < 0.5f) n = one.N1;
            if (i >= 0 && torn[b] > 0.05f) { Vector3 even = n + (one.N0 + two.N1) * (5f * torn[b]); if (even.sqrMagnitude > 0.5f) n = even.normalized; }   // wide smoke: its cuts must not cross inside it
            float m = load[b] * Mathf.Min(was / now, 1.3f); if (torn[b] > 0.05f) { goal[b] = n; n = one.N1; } one.N1 = two.N0 = n; one.M1 = two.M0 = m; one.T1 = two.T0 = torn[b]; done0[b].Load = 0.5f * (one.M0 + m);
        }

        private void End0(int i, ref Seg g)
        {
            Vector3 d = g.P1 - g.P0; float l = d.magnitude; if (l < 0.01f) return; int n = MaxDone + i;
            Vector3 v = Vector3.Lerp(normal[n], d / l, Mathf.Clamp01(carried[n] * 0.7f)); if (v.sqrMagnitude > 0.02f) g.N0 = v.normalized; g.M0 = load[n] * Mathf.Min(length[i] / l, 1.3f); g.T0 = torn[n];
        }

        internal bool Culling = true;
        internal int Shown;

        private float Bend(int curve, float u)
        {
            u = (u - Mathf.Floor(u)) * 2048f - 0.5f; int i = Mathf.FloorToInt(u); float f = u - i; float[] c = bend[curve];
            return Mathf.Lerp(c[i & 2047], c[(i + 1) & 2047], f);
        }

        // Where the shader draws this point of old smoke: risen and bent (its Coarse).
        private Vector3 Moved(Vector3 p, float s, float seed, float age)
        {
            float a = s / 2400f + seed * 7.13f, b = s / 600f + seed * 3.77f, k14 = Mathf.Min(age / 14f, 1f), k5 = Mathf.Min(age / 5f, 1f), k12 = Mathf.Min(age / 12f, 1f);
            p.x += Bend(0, a) * 6f * k14 + Bend(0, b) * 1.6f * k5;
            p.y += Bend(2, a) * 2.5f * k12 + Bend(1, b) * 1.2f * k5 + 2.6f * (1f - Mathf.Exp(-age / 1.7f));
            p.z += Bend(1, a) * 6f * k14 + Bend(3, b) * 1.6f * k5;
            return p;
        }

        private static int Tile(Vector3 d)
        {
            float x = Mathf.Abs(d.x), y = Mathf.Abs(d.y), z = Mathf.Abs(d.z), m, u, v; int face;
            if (x >= y && x >= z) { m = x; u = d.y; v = d.z; face = d.x > 0f ? 0 : 1; }
            else if (y >= z) { m = y; u = d.x; v = d.z; face = d.y > 0f ? 2 : 3; }
            else { m = z; u = d.x; v = d.y; face = d.z > 0f ? 4 : 5; }
            m = 0.4999f * Tiles / Mathf.Max(m, 1e-6f);
            return (face * Tiles + (int)(v * m + 0.5f * Tiles)) * Tiles + (int)(u * m + 0.5f * Tiles);
        }

        // In a big salvo most smoke is behind other smoke. Beside the game, this goes from near to far, adds up how thick the
        // smoke is in every direction, and marks what can no longer be seen; the next frames leave that out. It works by
        // direction, not by screen, as two cameras draw. It also says how much of each burning head's glare gets through.
        private Task culling;
        private readonly bool[] hidden = new bool[MaxDone], hide = new bool[MaxDone];
        private readonly Vector3[] headAt = new Vector3[MaxTrails]; private readonly int[] headSlot = new int[MaxTrails], headId = new int[MaxTrails]; private readonly float[] headClear = new float[MaxTrails];
        private readonly int[] cullOrder = new int[MaxDone + MaxTrails], cullItem = new int[MaxDone + MaxTrails], cullBucket = new int[Buckets + 1]; private readonly ushort[] cullKey = new ushort[MaxDone + MaxTrails];
        private Vector3 cullEye, cullEyeNow; private int cullFirst, cullCount, cullHeads; private bool cullValid;

        // Eye in the moving air. Takes up the last answer and asks the next question.
        private void Cull(Vector3 eye, int alight)
        {
            if (culling != null && !culling.IsCompleted) return;
            if (culling != null)
            {
                if (culling.IsFaulted) throw culling.Exception.GetBaseException();
                for (int k = 0, i = cullFirst; k < cullCount; k++) { hidden[i] = hide[i]; if (++i == MaxDone) i = 0; }
                for (int h = 0; h < cullHeads; h++) if (trails[headSlot[h]].Used && trails[headSlot[h]].Id == headId[h]) trails[headSlot[h]].ClearGoal = headClear[h];
                cullEyeNow = cullEye; cullValid = true; culling = null;
            }
            if (!Culling || count < 300)
            {
                cullValid = false;
                for (int h = 0; h < alight; h++) trails[burning[h]].ClearGoal = 1f;
                return;
            }
            if (cullValid && clock >= cullAt && clock - cullAt < CullEvery) return;
            cullAt = clock; cullEye = eye; cullFirst = first; cullCount = count; cullHeads = alight;
            for (int h = 0; h < alight; h++) { int slot = burning[h]; headSlot[h] = slot; headId[h] = trails[slot].Id; headAt[h] = trails[slot].Live.P1; }
            float time = clock, gain = SmokeGain, life = SmokeLife, dense = Mathf.Clamp01((1f - Steps * Mathf.Lerp(1f, 0.3f, (count - 300f) / 1800f)) / 0.6f);
            culling = Task.Run(() => CullJob(-eye, time, gain, life, dense));
        }

        private void CullJob(Vector3 look, float time, float gain, float life, float dense)
        {
            const float Wide = 1.6f / Tiles;    // of a tile, in radians, about
            Array.Clear(thick, 0, thick.Length); Array.Clear(cullBucket, 0, cullBucket.Length);
            int n = 0;
            for (int k = 0, i = cullFirst; k < cullCount; k++) { hide[i] = false; if (owner[i] != 0) Sort((mid[i] + look).sqrMagnitude, i); if (++i == MaxDone) i = 0; }
            for (int h = 0; h < cullHeads; h++) Sort((headAt[h] + look).sqrMagnitude, -1 - h);
            for (int q = 1; q <= Buckets; q++) cullBucket[q] += cullBucket[q - 1];
            for (int i = 0; i < n; i++) cullOrder[cullBucket[cullKey[i]]++] = cullItem[i];
            for (int k = n - 1; k >= 0; k--)
            {
                int what = cullOrder[k];
                if (what < 0) { int h = -1 - what; headClear[h] = Mathf.Exp(-0.7f * thick[Tile(headAt[h] + look)]); continue; }
                ref Seg g = ref done[what];
                float age = Mathf.Max(time - 0.5f * (g.B0 + g.B1), 0f), left = Mathf.InverseLerp(life, life * 0.4f, age);
                left = left * left * (3f - 2f * left);
                float r = (0.15f + 0.65f * Mathf.Pow(Mathf.Max(age, 0.001f), 0.68f)) * g.Wide * (1f + 1.7f * (g.T0 + g.T1));
                Vector3 m = Moved((g.P0 + g.P1) * 0.5f, 0.5f * (g.S0 + g.S1), g.Seed, age) + look, along = (g.P1 - g.P0) * 0.5f;
                float d = m.magnitude + 0.01f, half = along.magnitude;
                if (d < r * 2f + half) continue;       // the camera is in it
                float tau = 0.5f * (g.M0 + g.M1) * gain * left / (2f * r) * (1f - 0.35f * (g.T0 + g.T1));    // torn smoke has gaps
                if (dense > 0f && d < 80f && age > 2f)     // the shader thins out the trails around the camera
                {
                    float x = Mathf.InverseLerp(25f, 80f, d), round = dense * (1f - x * x * (3f - 2f * x)) * Mathf.Min((age - 2f) / 3f, 1f);
                    tau *= Mathf.Repeat(g.Seed * 53.1f, 1f) < 0.5f ? 1f - round : 1f + 0.9f * round;
                }
                Vector3 to = m / d, side = Vector3.Cross(to, along); float sin = side.magnitude / Mathf.Max(half, 0.01f);
                side = sin > 0.05f ? side / (sin * half) : Vector3.Cross(to, Mathf.Abs(to.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                Vector3 up = Vector3.Cross(side, to); float a = r * 1.6f / d + Wide, b = (r * 1.6f + half * sin) / d + Wide;
                const float Enough = 5f;
                if (thick[Tile(to)] > Enough && thick[Tile(to + side * a)] > Enough && thick[Tile(to - side * a)] > Enough && thick[Tile(to + up * b)] > Enough && thick[Tile(to - up * b)] > Enough) { hide[what] = true; continue; }
                // The dense part of it, spread over the directions it covers
                float wa = 0.8f * r / d, wb = (0.8f * r + half * sin) / d; tau = Mathf.Min(tau / Mathf.Max(sin, 0.3f), 2.5f) * 0.7f;
                if (wa < Wide && wb < Wide) { thick[Tile(to)] += tau * wa * wb * 4f / (Wide * Wide); continue; }
                int na = Mathf.Clamp(Mathf.CeilToInt(2f * wa / Wide), 1, 16), nb = Mathf.Clamp(Mathf.CeilToInt(2f * wb / Wide), 1, 16);
                float share = tau * Mathf.Min((2f * wa / na) * (2f * wb / nb) / (Wide * Wide), 1f);
                for (int i = 0; i < na; i++) for (int j = 0; j < nb; j++) thick[Tile(to + side * (wa * ((2 * i + 1f) / na - 1f)) + up * (wb * ((2 * j + 1f) / nb - 1f)))] += share;
            }

            void Sort(float d2, int what)
            {
                FloatBits f; f.I = 0; f.F = d2; int k = Mathf.Clamp(Buckets - 1 - ((f.I >> 17) - (127 << 6)), 0, Buckets - 1);
                cullItem[n] = what; cullKey[n++] = (ushort)k; cullBucket[k + 1]++;
            }
        }

        // Shadows of mountains and buildings: can the end of each stretch see the sun? One ray each: new stretches first, then all
        // of them in turn, a few times a second. Never more than so many in a frame, so a big salvo is only slower to change.
        internal static int Ground;                           // the layers that throw shadows; 0: none
        internal static CloudShade Clouds;                    // and those of the clouds; null: none
        private const int MostRays = 100;
        private const float SunFar = 20000f, SunOften = 4f;   // m; times a second
        private readonly float[] lit = new float[MaxDone], litNow = new float[MaxDone];   // 1 in the sun, 0 in shadow: as last seen, and as shown
        private readonly bool[] unseen = new bool[MaxDone];
        private readonly Queue<int> fresh = new Queue<int>();
        private int nextRay;
        private Vector3? world;
        private float movedAt = -1f;

        private void LookAtSun(Vector3 mapToWorld, Vector3 off, Vector3 toSun, float dt)
        {
            // The game moves its whole world now and then; what the rays meet follows with the next step of the physics.
            if (world.HasValue && world.Value != mapToWorld) movedAt = Time.fixedTime;
            world = mapToWorld;
            if (Ground == 0 && Clouds == null || movedAt == Time.fixedTime || Clouds != null && !Clouds.Ready) return;
            int rays = 0, again = Mathf.Min(count, Mathf.CeilToInt(count * SunOften * dt));
            while (rays < MostRays && (fresh.Count > 0 || again > 0))
            {
                int i;
                if (fresh.Count > 0) i = fresh.Dequeue();
                else { again--; if (nextRay >= count) nextRay = 0; i = (first + nextRay++) % MaxDone; }
                if (owner[i] == 0) continue;
                rays++;
                Vector3 p = done[i].P1 + off; p.y += 1.5f;    // clear of the ground a flare lies on
                float sky = Clouds != null ? Clouds.At(p, mapToWorld) : 1f;
                lit[i] = sky > 0.01f && Ground != 0 && Physics.Raycast(p, toSun, SunFar, Ground, QueryTriggerInteraction.Ignore) ? 0f : sky;
                if (unseen[i]) { unseen[i] = false; litNow[i] = lit[i]; }
            }
        }

        // Trails shade each other: how much sun reaches both ends of every stretch, worked out beside the game a few times a second.
        private const float ShadeEvery = 0.1f, CullEvery = 0.03f; private float shadeAt = -9f, cullAt = -9f;     // seconds: not again in every frame
        private void Shade(Vector3 toSun, int alight, float dt)
        {
            if (shading == null || shading.IsCompleted)
            {
                if (shading != null && shading.IsFaulted) throw shading.Exception.GetBaseException();
                int from = first, many = count; float time = clock, gain = SmokeGain, life = SmokeLife; Vector3 sun = toSun;
                if (many > 60 && (clock - shadeAt >= ShadeEvery || clock < shadeAt)) { shadeAt = clock; shading = Task.Run(() => shade3.Run(done0, sunGoal, from, many, time, gain, life, sun)); }
            }
            float step = 1f - Mathf.Exp(-dt * 4f), soft = 1f - Mathf.Exp(-dt * 5f);
            int lo = int.MaxValue, hi = -1;
            for (int k = 0, i = first; k < count; k++)
            {
                Vector2 v = sunNow[i], w = sunGoal[i]; v.x += (w.x - v.x) * step; v.y += (w.y - v.y) * step; sunNow[i] = v;
                if (owner[i] < 0) { left[i] -= dt * 0.6f; if (left[i] <= 0f) { owner[i] = 0; done0[i].Load = 0f; } }
                litNow[i] += (lit[i] - litNow[i]) * soft; int b = before[i];
                sunSend[MaxTrails + i] = new SunIn { Sun = new Vector2(v.x * litNow[b >= 0 ? b : i], v.y * litNow[i]), Left = left[i], Open = v };
                if (i < lo) lo = i; if (i > hi) hi = i; if (++i == MaxDone) i = 0;
            }
            for (int h = 0; h < alight; h++) { int last = trails[burning[h]].Last; float open = last >= 0 ? sunNow[last].y : 1f, v = last >= 0 ? open * litNow[last] : 1f; sunSend[h] = new SunIn { Sun = new Vector2(v, v), Left = 1f, Open = new Vector2(open, open) }; }
            if (alight > 0) sunBuffer.SetData(sunSend, 0, 0, alight);
            if (hi >= lo) sunBuffer.SetData(sunSend, MaxTrails + lo, MaxTrails + lo, hi - lo + 1);
        }

        // As in RibbonSmoke.shader. Clouds and mountains take the sun away, but not the light of the sky as other smoke does.
        private struct SunIn { public Vector2 Sun; public float Left; public Vector2 Open; }

        private readonly SmokeShade.Piece[] done0 = new SmokeShade.Piece[MaxDone];

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits { [FieldOffset(0)] public float F; [FieldOffset(0)] public int I; }

        private void Add(ref int items, uint what, float d2)
        {
            FloatBits b; b.I = 0; b.F = d2;                         // the bits of a float are a logarithmic scale
            int k = Buckets - 1 - ((b.I >> 17) - (127 << 6));       // 64 steps for each doubling of the square, from 1 m
            if (k > Buckets - 1) k = Buckets - 1; else if (k < 0) k = 0;
            item[items] = what; key[items++] = (ushort)k; bucket[k + 1]++;
        }

        private void Set(Material m, Vector3 off, in FlareLight light, int alight)
        {
            m.SetVector("_World", off); m.SetFloat("_Clouds", clouds ? 1f : 0f); m.SetVector("_ToSun", light.ToSun);
            m.SetVector("_Sun", (Vector4)light.Sun); m.SetVector("_Sky", (Vector4)light.Sky); m.SetVector("_Ground", (Vector4)light.Ground); m.SetVector("_Haze", (Vector4)light.Haze); m.SetFloat("_HazeDensity", light.HazeDensity);
            m.SetVector("_FlareTint", (Vector4)FlareTint); m.SetFloat("_Clock", clock); m.SetInt("_HeadCount", alight);
            m.SetFloat("_CoreGain", CoreGain * brightness); m.SetFloat("_FlameGain", FlameGain * brightness); m.SetFloat("_GlowGain", GlowGain * brightness); m.SetFloat("_SparkGain", SparkGain * brightness);
        }

        public void Clear()
        {
            try { Catch(); } catch (Exception) { }
            stirLo = int.MaxValue; stirHi = -1; fresh.Clear(); nextRay = 0; world = null; movedAt = -1f;
            try { shading?.Wait(); } catch (Exception) { }
            shading = null;
            try { culling?.Wait(); } catch (Exception) { }
            culling = null; cullValid = false; wake?.Clear(); rotors.Clear();
            first = count = sentTo = 0; burning.Clear(); slotOf.Clear(); free.Clear(); anchored = false; drift = Vector3.zero;
            for (int i = MaxTrails - 1; i >= 0; i--) { trails[i] = default; free.Push(i); }
        }

        public void Dispose()
        {
            Clear();
            segBuffer?.Release(); headBuffer?.Release(); slotBuffer?.Release(); orderBuffer?.Release(); sunBuffer?.Release();
            popInfo?.Release(); popTrack?.Release();
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { smoke, shade, flame, wander, smokeMaterial, glowMaterial, popMaterial }) if (o != null) UnityEngine.Object.DestroyImmediate(o);
        }
    }

    // Smoke laid into a coarse box of cells whose third side points at the sun, added up from the sun's side.
    internal sealed class SmokeShade
    {
        internal struct Piece { public Vector3 P0; public float B0; public Vector3 P1; public float B1, Load; }
        private const int N = 96, D = 32;
        private readonly float[] cell = new float[(N + 1) * (N + 1) * D];

        internal void Run(Piece[] all, Vector2[] result, int first, int count, float clock, float gain, float life, Vector3 sun)
        {
            sun = sun.normalized;
            Vector3 a = Vector3.Cross(sun, Mathf.Abs(sun.y) < 0.9f ? Vector3.up : Vector3.right).normalized, b = Vector3.Cross(sun, a);
            int size = all.Length; Vector3 lo = Vector3.one * 1e9f, hi = -lo;
            for (int k = 0, i = first; k < count; k++) { Vector3 q = new Vector3(Vector3.Dot(all[i].P1, a), Vector3.Dot(all[i].P1, b), Vector3.Dot(all[i].P1, sun)); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); if (++i == size) i = 0; }
            lo -= Vector3.one * 12f; hi += Vector3.one * 12f;
            float g = Mathf.Max(Mathf.Max(hi.x - lo.x, hi.y - lo.y) / (N - 1), 3f), t = Mathf.Max((hi.z - lo.z) / (D - 1), 3f);
            Array.Clear(cell, 0, cell.Length);
            for (int k = 0, i = first; k < count; k++)
            {
                Piece p = all[i]; if (++i == size) i = 0;
                float left = Mathf.InverseLerp(life, life * 0.4f, clock - p.B1), mass = p.Load * gain * left * (p.P1 - p.P0).magnitude / (g * g);
                Vector3 m = (p.P0 + p.P1) * 0.5f; float x = (Vector3.Dot(m, a) - lo.x) / g, y = (Vector3.Dot(m, b) - lo.y) / g; int z = Mathf.Clamp((int)((Vector3.Dot(m, sun) - lo.z) / t), 0, D - 1);
                int xi = Mathf.Clamp((int)x, 0, N - 1), yi = Mathf.Clamp((int)y, 0, N - 1); x -= xi; y -= yi; int at = (z * (N + 1) + yi) * (N + 1) + xi;
                cell[at] += mass * (1 - x) * (1 - y); cell[at + 1] += mass * x * (1 - y); cell[at + N + 1] += mass * (1 - x) * y; cell[at + N + 2] += mass * x * y;
            }
            int layer = (N + 1) * (N + 1);
            for (int at = (D - 1) * layer - 1; at >= 0; at--) cell[at] += cell[at + layer];
            for (int k = 0, i = first; k < count; k++) { result[i] = new Vector2(At(all[i].P0), At(all[i].P1)); if (++i == size) i = 0; }

            float At(Vector3 p)
            {
                float x = Mathf.Clamp((Vector3.Dot(p, a) - lo.x) / g, 0f, N - 0.01f), y = Mathf.Clamp((Vector3.Dot(p, b) - lo.y) / g, 0f, N - 0.01f), z = (Vector3.Dot(p, sun) - lo.z) / t - 0.5f + 1f + 2f / t;   // from a little above, so that it does not shade itself
                int xi = (int)x, yi = (int)y, zi = Mathf.Max((int)z, 0); x -= xi; y -= yi; z = Mathf.Clamp01(z - zi); float sum = 0f;
                for (int s = 0; s < 2; s++)
                {
                    if (zi + s >= D) break;
                    int at = ((zi + s) * (N + 1) + yi) * (N + 1) + xi;
                    sum += (s == 0 ? 1 - z : z) * ((cell[at] * (1 - x) + cell[at + 1] * x) * (1 - y) + (cell[at + N + 1] * (1 - x) + cell[at + N + 2] * x) * y);
                }
                return Mathf.Lerp(0.2f, 1f, Mathf.Exp(-0.5f * sum));    // white smoke passes light on: never quite dark
            }
        }
    }
}
