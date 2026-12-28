using System;
using System.IO;
using UnityEngine;

namespace BetterFlares
{
    // The air that planes leave behind: their wings shed a sheet of swirl that rolls up into two vortices at the tips and
    // sinks between them. How it rolls up was simulated once (Simulation/rollup.py) for a wing of span 1 and swirl 1, and is
    // scaled here by each plane's own span and lift. Positions are in the moving air, as RibbonLook keeps them.
    internal sealed class FlareWake
    {
        internal struct Station { public Vector3 P, F, U, R; public float Time, Swirl, Span; public Vector4 JetX, JetY, Push; }    // up to four engines: where, seen from behind, and thrust / (density * speed)

        private sealed class Track
        {
            internal int Key; internal bool Used; internal float Seen; internal int Total, Swept, First;    // stations are counted on for good, so that old smoke never mistakes a new wake for its own
            internal bool Empty => Total == First;
            internal int Oldest => Mathf.Max(First, Total - Kept + 1);
            internal void Renew() { if (Total > 0) Total += Kept + 1; First = Swept = Total; }
           
            internal readonly Station[] Ring = new Station[Kept];
        }

        internal const int Most = 8, Kept = 1024;
        private const float SideReach = 1.4f, HighReach = 0.9f;    // in spans
        private readonly Track[] tracks = new Track[Most];
        private readonly float[] times, sunk; private readonly short[] table; private readonly int ny, nz; private readonly float wide, high, unit;
        internal float Strength = 1f;

        internal FlareWake(byte[] file)
        {
            using var r = new BinaryReader(new MemoryStream(file, false));
            if (r.ReadInt32() != 0x454B4157) throw new InvalidDataException("not a wake file");
            int nt = r.ReadInt32(); nz = r.ReadInt32(); ny = r.ReadInt32(); wide = r.ReadSingle(); high = r.ReadSingle(); unit = r.ReadSingle();
            times = new float[nt]; sunk = new float[nt]; table = new short[nt * nz * ny * 2];
            for (int i = 0; i < nt; i++) times[i] = r.ReadSingle();
            for (int i = 0; i < nt; i++) sunk[i] = r.ReadSingle();
            Buffer.BlockCopy(file, (int)r.BaseStream.Position, table, 0, table.Length * 2);
            for (int i = 0; i < Most; i++) tracks[i] = new Track();
        }

        // rotor: for a helicopter flying fast, how much of its rotor's wash is a wake like a wing's by now.
        // Every frame that a plane flies near flares. lift: which way its wings push it, as long as the lift in m/s2 (9.81 in level flight).
        internal void Fly(int key, Vector3 pos, Vector3 airVel, Vector3 lift, float mass, float span, float density, float now, Vector3[] engines = null, float[] thrust = null, int count = 0, float rotor = 0f)
        {
            float speed = airVel.magnitude;
            if (speed < (rotor > 0f ? 25f : 35f) || span < 3f) return;
            Track t = null; int oldest = 0;
            for (int i = 0; i < Most; i++)
            {
                if (tracks[i].Used && tracks[i].Key == key) { t = tracks[i]; break; }
                if (!tracks[i].Used) { if (tracks[oldest].Used) oldest = i; }
                else if (tracks[oldest].Used && tracks[i].Seen < tracks[oldest].Seen) oldest = i;
            }
            if (t == null) { t = tracks[oldest]; if (t.Used && now - t.Seen < 20f) return; t.Used = true; t.Key = key; t.Renew(); }
            Vector3 f = airVel / speed; lift -= f * Vector3.Dot(lift, f); float g = lift.magnitude;
            Station last = !t.Empty ? t.Ring[(t.Total - 1) % Kept] : default;
            if (!t.Empty)
            {
                float far = Vector3.Dot(pos - last.P, last.F), gap = Mathf.Max(Mathf.Clamp(0.12f * span, 4f, 9f), speed * 0.025f);    // kept for 25 s at least
                if (now - t.Seen > 1f || (pos - last.P).sqrMagnitude > 160000f) t.Renew();     // lost sight of it: a new wake
                else if (far < gap) { t.Seen = now; return; }
            }
            t.Seen = now;
            // Lift = density * speed * swirl * distance between the vortices. No wing lifts more than about 1.8 of the air's own push.
            float swirl = Mathf.Min(mass * g / (Mathf.Max(density, 0.2f) * speed * 0.785f * span), 0.2f * speed * span) * (rotor > 0f ? rotor : Curl(span));
            Vector3 u = g > 0.5f ? lift / g : !t.Empty ? (last.U - f * Vector3.Dot(last.U, f)).normalized : Vector3.up;
            var s = new Station { P = pos, F = f, U = u, R = Vector3.Cross(u, f), Time = now, Swirl = swirl, Span = span };
            for (int i = 0; i < count; i++)
            {
                int j = i & 3; float push = Mathf.Clamp(thrust[i] / (Mathf.Max(density, 0.2f) * speed), 0f, 1500f), sum = s.Push[j] + push; if (push <= 0f) continue;    // more than four share
                s.JetX[j] += (Vector3.Dot(engines[i], s.R) - s.JetX[j]) * push / sum; s.JetY[j] += (Vector3.Dot(engines[i], s.U) - s.JetY[j]) * push / sum; s.Push[j] = sum;
            }
            if (t.Empty) { Station b = s; b.P -= f * (span + 20f); b.Time -= (span + 20f) / speed; t.Ring[t.Total++ % Kept] = b; }  // the dispensers may sit behind the wing
            t.Ring[t.Total++ % Kept] = s;
        }

        // Real wakes of small planes are tight and quickly torn up by their own exhaust: hardly a curl shows in their smoke.
        private static float Curl(float span) => Mathf.Lerp(0.25f, 1f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(18f, 42f, span)));

        // Does the newest stretch of any wake pass this point? Then this is the wake that it follows from now on.
        internal struct Sweep { public int Track, First; public Vector3 P0, F0, P1, F1; public float Reach2; }
        private readonly Sweep[] sweeps = new Sweep[64];
        internal int Sweeps { get; private set; }
        private float lowX, lowY, lowZ, highX, highY, highZ;    // a box around all the newest pieces: most smoke is nowhere near them

        internal void Begin()
        {
            Sweeps = 0; lowX = lowY = lowZ = float.MaxValue; highX = highY = highZ = float.MinValue;
            for (int i = 0; i < Most; i++)
            {
                Track t = tracks[i]; if (!t.Used) continue;
                for (int s = Mathf.Max(t.Swept, t.First + 1); s < t.Total && Sweeps < sweeps.Length; s++)
                {
                    ref Station a = ref t.Ring[(s - 1) % Kept]; ref Station b = ref t.Ring[s % Kept];
                    sweeps[Sweeps++] = new Sweep { Track = i, First = s - 1, P0 = a.P, F0 = a.F, P1 = b.P, F1 = b.F, Reach2 = 2f * b.Span * b.Span + (b.P - a.P).sqrMagnitude };
                    float far = Mathf.Sqrt((2f * b.Span * b.Span + (b.P - a.P).sqrMagnitude) * 1.3f) * 1.001f + 0.1f;
                    lowX = Mathf.Min(lowX, a.P.x - far); lowY = Mathf.Min(lowY, a.P.y - far); lowZ = Mathf.Min(lowZ, a.P.z - far); highX = Mathf.Max(highX, a.P.x + far); highY = Mathf.Max(highY, a.P.y + far); highZ = Mathf.Max(highZ, a.P.z + far);
                    t.Swept = s + 1;
                }
            }
        }

        // track: 1 and up, 0 for none.  at: which station, and how far on to the next.
        internal bool Swept(Vector3 p, ref byte track, ref float at)
        {
            if (p.x < lowX || p.x > highX || p.y < lowY || p.y > highY || p.z < lowZ || p.z > highZ) return false;
            bool found = false;
            for (int i = 0; i < Sweeps; i++)
            {
                ref Sweep s = ref sweeps[i]; Vector3 d = p - s.P0; if (d.sqrMagnitude > s.Reach2 * 1.3f) continue;
                float a = Vector3.Dot(d, s.F0), b = Vector3.Dot(s.P1 - p, s.F1); if (a < 0f || b <= 0f) continue;
                if (Near(s.Track, s.First + a / (a + b), p)) { track = (byte)(s.Track + 1); at = s.First + a / (a + b); found = true; }
            }
            return found;
        }

        // The same for a new point, which may lie anywhere along the wakes already there.
        internal void Find(Vector3 p, ref byte track, ref float at)
        {
            float newest = float.MinValue;
            for (int i = 0; i < Most; i++)
            {
                Track t = tracks[i]; if (!t.Used) continue;
                for (int s = t.Swept - 1; s > t.Oldest; s--)
                {
                    ref Station a = ref t.Ring[(s - 1) % Kept]; float x = Vector3.Dot(p - a.P, a.F); if (x < 0f) continue;
                    ref Station b = ref t.Ring[s % Kept]; float y = Vector3.Dot(b.P - p, b.F);
                    if (y > 0f && Near(i, s - 1 + x / (x + y), p)) { if (b.Time > newest) { newest = b.Time; track = (byte)(i + 1); at = s - 1 + x / (x + y); } break; }
                    if (y <= 0f && s == t.Swept - 1) break;    // still ahead of the wing: a sweep will find it
                }
            }
        }

        private bool Near(int track, float at, Vector3 p)
        {
            Station s = At(tracks[track], at); Vector3 d = p - s.P; float y = Vector3.Dot(d, s.R) / s.Span, z = Vector3.Dot(d, s.U) / s.Span;
            return Mathf.Abs(y) < SideReach && Mathf.Abs(z) < HighReach;
        }

        private static Station At(Track t, float at)
        {
            int i = Mathf.Clamp((int)at, t.Oldest, t.Total - 2); float f = Mathf.Clamp01(at - i);
            ref Station a = ref t.Ring[i % Kept]; ref Station b = ref t.Ring[(i + 1) % Kept];
            return new Station { P = a.P + (b.P - a.P) * f, F = a.F, U = a.U + (b.U - a.U) * f, R = a.R + (b.R - a.R) * f, Time = a.Time + (b.Time - a.Time) * f, Swirl = a.Swirl + (b.Swirl - a.Swirl) * f, Span = b.Span, JetX = b.JetX, JetY = b.JetY, Push = b.Push };
        }

        // How far apart, along a flare's path, points must lie for the vortices to bend its smoke smoothly.
        internal float Fine(byte track, float at, Vector3 p, Vector3 dir, float most)
        {
            Track t = tracks[track - 1]; if (!t.Used || at < t.Oldest || t.Total < t.First + 2) return most;
            Station s = At(t, at); Vector3 d = p - s.P; float y = Mathf.Abs(Vector3.Dot(d, s.R)) / s.Span, z = Mathf.Abs(Vector3.Dot(d, s.U)) / s.Span;
            if (y < 0.18f || y > 0.75f || z > 0.5f) return most;
            float along = Vector3.Dot(dir, s.F), across = Mathf.Sqrt(Mathf.Max(1f - along * along, 0f));
            return Mathf.Clamp(0.034f * s.Span / Mathf.Max(across, 0.05f), 1.5f, most);
        }

        // How the air moves there now, in m/s. False once the wake has died away or been forgotten.
        internal bool Air(byte track, float at, Vector3 p, float now, out Vector3 v)
        {
            v = Vector3.zero; Track t = tracks[track - 1];
            if (!t.Used || at < t.Oldest || t.Total < t.First + 2) return false;
            Station s = At(t, at); if (now - s.Time > 8f && s.Swirl * Strength < 1.2f * s.Span) return false;    // too weak by now to see
            float per = s.Swirl / (s.Span * s.Span), tau = Mathf.Max(now - s.Time, 0f) * per * Strength;
            int last = times.Length - 1; if (tau >= times[last]) return false;
            int i = tau < times[1] ? 0 : Mathf.Clamp(1 + (int)(Mathf.Log(tau / times[1], 2f) * 2f), 1, last - 1);
            float f = Mathf.Clamp01((tau - times[i]) / (times[i + 1] - times[i])), fade = (1f - Mathf.InverseLerp(2f, times[last], tau)) * Mathf.Clamp01((at - (t.Total - Kept + 1)) / 60f);
            Vector3 d = p - s.P; float y = Vector3.Dot(d, s.R) / s.Span, z = Vector3.Dot(d, s.U) / s.Span - (sunk[i] + (sunk[i + 1] - sunk[i]) * f), side = y < 0f ? -1f : 1f; y *= side;
            float vy, vz;
            if (y >= wide || z <= -high || z >= high) { vy = vz = 0f; Pair(y - 0.393f, z, 1f, ref vy, ref vz); Pair(y + 0.393f, z, -1f, ref vy, ref vz); }
            else
            {
                float gy = y / wide * (ny - 1), gz = (z + high) / (2f * high) * (nz - 1); int iy = Mathf.Min((int)gy, ny - 2), iz = Mathf.Min((int)gz, nz - 2); gy -= iy; gz -= iz;
                int k = ((i * nz + iz) * ny + iy) * 2, up = ny * 2, next = ny * nz * 2; float a = (1f - gy) * (1f - gz), b = gy * (1f - gz), c = (1f - gy) * gz, e = gy * gz; short[] q = table;
                float y0 = q[k] * a + q[k + 2] * b + q[k + up] * c + q[k + up + 2] * e, z0 = q[k + 1] * a + q[k + 3] * b + q[k + up + 1] * c + q[k + up + 3] * e; k += next;
                float y1 = q[k] * a + q[k + 2] * b + q[k + up] * c + q[k + up + 2] * e, z1 = q[k + 1] * a + q[k + 3] * b + q[k + up + 1] * c + q[k + up + 3] * e;
                vy = (y0 + (y1 - y0) * f) * unit; vz = (z0 + (z1 - z0) * f) * unit;
            }
            float m = s.Swirl / s.Span * Strength * fade; v = s.R * (vy * side * m) + s.U * (vz * m);
            return true;
        }

        // The exhaust of each engine: a jet that widens and slows as it takes in air, its push unchanged (thrust = push handed to the air
        // each second, spread over the way flown in it). It carries smoke backwards, tosses it about and tears it apart. toss: the air's
        // movement in it; the answer is how fast smoke is torn there, per second. The body behind the wings adds a little.
        internal float Churn(byte track, float at, Vector3 p, float now, out Vector3 toss)
        {
            toss = Vector3.zero; Track t = tracks[track - 1]; if (!t.Used || at < t.Oldest || t.Total < t.First + 2) return 0f;
            Station s = At(t, at); float age = Mathf.Max(now - s.Time, 0f); if (age > 6f) return 0f;
            Vector3 d = p - s.P; float a = Vector3.Dot(d, s.R), b = Vector3.Dot(d, s.U) + 0.2f * age * s.Swirl / s.Span * Strength, rate = 0f, shake = 0f;
            float body = 1.2f + 0.05f * s.Span; rate = 0.8f * Mathf.Exp(-(a * a + b * b) / (body * body)) / (1f + age / 0.3f);
            for (int i = 0; i < 4; i++)
            {
                float push = s.Push[i]; if (push < 1f) continue;
                float wide = Mathf.Pow(0.35f * push * age + 0.5f, 1f / 3f), x = a - s.JetX[i], y = b - s.JetY[i], off = (x * x + y * y) / (wide * wide); if (off > 5f) continue;
                float u = Mathf.Min(push / (3.1416f * wide * wide), 90f) * Mathf.Exp(-off);
                toss -= s.F * u; shake += 0.3f * u; rate += 0.7f * u / wide;
            }
            if (shake > 0.05f)
            {
                // Big lazy eddies with smaller ones on them, never the same twice.
                Vector3 q = p * 0.09f; float w = s.Time * 0.31f + now * 0.4f; toss += (Eddy(q, w) + 0.4f * Eddy(q * 2.3f, w + 9f)) * Mathf.Min(shake, 9f);
            }
            toss *= Mathf.Min(Strength, 1f); return Mathf.Min(rate, 7f) * Mathf.Min(Strength, 1f);
        }

        internal static Vector3 Eddy(Vector3 q, float w) => new Vector3(
            Mathf.PerlinNoise(q.y + w, q.z + 31.7f) - 0.5f, Mathf.PerlinNoise(q.z + w, q.x + 71.3f) - 0.5f, Mathf.PerlinNoise(q.x + w, q.y + 13.9f) - 0.5f) * 3f;

        private static void Pair(float a, float b, float sign, ref float vy, ref float vz) { float k = sign / (6.2832f * (a * a + b * b + 0.002f)); vy -= k * b; vz += k * a; }

        internal bool Any { get { foreach (Track t in tracks) if (t.Used) return true; return false; } }
        internal void Clear() { foreach (Track t in tracks) { t.Used = false; t.Total = t.Swept = t.First = 0; } }
    }
}
