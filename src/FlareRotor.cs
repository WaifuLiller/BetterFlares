using UnityEngine;

namespace BetterFlares
{
    // The air that helicopters blow down: drawn in from above, driven down in a column that trails behind when they fly, and running out
    // along the ground from where it lands. Its speed follows from the thrust (momentum theory); the shape is Smoke Wake's (Stir.shader).
    // Told anew every frame. Positions are in the moving air, as RibbonLook keeps them.
    internal sealed class FlareRotor
    {
        private struct Disc { public Vector3 At, Up, To; public float R, Wash, Ground, Reach2; }
        private const int Most = 8;
        private readonly Disc[] discs = new Disc[Most];
        private int count;
        internal bool Any => count > 0 || roughs > 0;
        internal void Clear() { count = 0; roughs = 0; }

        // The rough air under a main rotor and behind it at any speed: beaten by the blades, and torn once more by the body and its engines.
        // In pictures of Black Hawks the smoke let out there is in shreds at once, while farther out the trails stay whole.
        // Only the flares made for that helicopter ask for it (RibbonLook.Shreds).
        private struct Beaten { public Vector3 At, Way; public float R, Speed; }
        private readonly Beaten[] rough = new Beaten[Most];
        private int roughs;

        internal void Beat(Vector3 at, float radius, Vector3 airVel)
        {
            if (roughs >= Most || !(radius > 3f)) return;     // not tail rotors
            float speed = airVel.magnitude; rough[roughs++] = new Beaten { At = at, Way = speed > 1f ? airVel / speed : Vector3.zero, R = radius, Speed = speed };
        }

        // How rough it is there, 0 to 1, and how that throws smoke about, in m/s.
        internal float Shred(Vector3 p, float now, out Vector3 toss)
        {
            float most = 0f; toss = Vector3.zero;
            for (int i = 0; i < roughs; i++)
            {
                ref Beaten b = ref rough[i]; Vector3 d = p - b.At; if (d.sqrMagnitude > 36f * b.R * b.R) continue;
                float behind = -Vector3.Dot(d, b.Way); Vector3 off = d + b.Way * behind; float across = off.magnitude / b.R;
                float along = behind > 0f ? Mathf.Exp(-behind / ((1f + 2f * Mathf.Clamp01(b.Speed / 40f)) * b.R)) : 1f - Step(0.5f, 1.2f, -behind / b.R);
                most = Mathf.Max(most, along * (1f - Step(0.5f, 1.15f, across)));
            }
            if (most < 0.02f) return 0f;
            Vector3 e = p * 0.38f; float w = now * 1.7f;
            toss = (FlareWake.Eddy(e, w) + 0.6f * FlareWake.Eddy(e * 2.3f, w + 9f)) * (6f * most);
            // Here more, there less: what is left are rags of all sizes, not one even haze.
            float rag = Mathf.PerlinNoise(p.x * 0.7f + p.y * 0.5f, p.z * 0.7f - p.y * 0.4f + 47f);
            return most * Mathf.Clamp(0.15f + 3f * (rag - 0.3f), 0.1f, 1.6f);
        }

        // How much of a rotor's wash is still a column: from about 25 m/s it turns, by 45, into a wake like a wing's, which FlareWake has.
        internal static float Hovers(float speed) => 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(25f, 45f, speed));

        // The speed in m/s of the air far below the rotor. thrust in N, speed: its own through the air, density kg/m3.
        internal static float Wash(float thrust, float radius, float speed, float density)
        {
            float hover2 = Mathf.Max(thrust, 0f) / (2f * Mathf.Max(density, 0.2f) * 3.1416f * radius * radius), v2 = speed * speed * 0.5f;
            return 2f * Mathf.Sqrt(Mathf.Max(Mathf.Sqrt(v2 * v2 + hover2 * hover2) - v2, 0f));
        }

        // ground: its height, on the same scale as at.
        internal void Turn(Vector3 at, Vector3 up, float radius, float thrust, Vector3 airVel, float density, float ground, float strength)
        {
            float speed = airVel.magnitude, wash = Mathf.Min(Wash(thrust, radius, speed, density) * Mathf.Pow(strength, 0.35f), 55f) * Hovers(speed);
            if (count >= Most || !(radius > 0.5f) || !(wash > 1f)) return;
            // Thrown down by the rotor and left behind by the helicopter.
            Vector3 to = (up * -Mathf.Max(wash, 3f) - airVel).normalized;
            discs[count++] = new Disc { At = at, Up = up, To = to, R = radius, Wash = wash, Ground = ground, Reach2 = 484f * radius * radius };
        }

        internal bool Near(Vector3 p)
        {
            for (int i = 0; i < count; i++) if ((p - discs[i].At).sqrMagnitude < discs[i].Reach2) return true;
            for (int i = 0; i < roughs; i++) if ((p - rough[i].At).sqrMagnitude < 36f * rough[i].R * rough[i].R) return true;
            return false;
        }

        // How the air moves there, in m/s. The answer is how fast it tears smoke apart, per second.
        internal float Air(Vector3 p, float now, out Vector3 v)
        {
            v = Vector3.zero; float rough = 0f, rate = 0f;
            for (int i = 0; i < count; i++)
            {
                ref Disc s = ref discs[i]; Vector3 d = p - s.At; float q2 = d.sqrMagnitude; if (q2 > s.Reach2) continue;
                float R = s.R, W = s.Wash, q = Mathf.Sqrt(q2), down = Vector3.Dot(d, s.To), high = Mathf.Max(p.y - s.Ground, 0f), H = Mathf.Max(s.At.y - s.Ground, 0.3f * R), tube = 0f;
                float into = Step(-0.25f, 0.25f, down / R);    // from the air drawn in above to the column below, without a jump
                if (into > 0f)
                {
                    float wide = R * (0.8f + 0.07f * Mathf.Max(down, 0f) / R);
                    tube = into * (1f - Step(0.7f, 1.3f, (d - s.To * down).magnitude / wide)) * Mathf.Exp(-Mathf.Max(down, 0f) / (8f * R));
                    v -= s.Up * (W * Mathf.Lerp(0.55f, 1f, down / R) * tube * Mathf.Clamp01(high / (0.5f * R)));
                }
                if (into < 1f) v -= d * ((1f - into) / Mathf.Max(q, 0.1f) * W * 0.77f * R * R / (q2 + R * R) * Mathf.Clamp01(3f - q / (2f * R)));
                float push = 0f;
                if (H < 12f * R)
                {   // Along the ground, fastest close to it, slower the further out; it curls up where it runs out of breath.
                    float lean = H / Mathf.Max(-s.To.y, 0.35f), fx = d.x - s.To.x * lean, fz = d.z - s.To.z * lean, r = Mathf.Sqrt(fx * fx + fz * fz), far = r / R;
                    if (far < 9f)
                    {
                        float lies = high / (R * (0.4f + 0.12f * far)), sheet = Mathf.Min(lies * Mathf.Exp(1f - lies) + 0.35f * Mathf.Exp(-lies), 1f);
                        push = W * Mathf.Exp(-H / (5f * R)) * (far < 1f ? far : Mathf.Pow(far, -0.7f)) * Mathf.Clamp01((9f - far) * 0.5f);
                        v.y += push * 0.45f * Mathf.Exp(-(far - 3f) * (far - 3f) * 0.5f - high / (1.5f * R));
                        push *= sheet; v.x += fx / Mathf.Max(r, 0.1f) * push; v.z += fz / Mathf.Max(r, 0.1f) * push;
                    }
                }
                rough += (0.3f * tube * W + 0.25f * push); rate += (tube * W + push) * 0.55f / R;
            }
            if (rough > 0.05f)
            {
                Vector3 e = p * 0.09f; float w = now * 0.45f;
                v += (FlareWake.Eddy(e, w) + 0.5f * FlareWake.Eddy(e * 2.3f, w + 9f)) * Mathf.Min(rough, 9f);
            }
            return Mathf.Min(rate, 4f);
        }

        private static float Step(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }
    }
}
