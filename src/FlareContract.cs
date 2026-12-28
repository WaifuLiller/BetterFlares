using UnityEngine;

namespace BetterFlares
{
    // Linear colours, as the shaders use them. Haze: light left after d metres is exp(-HazeDensity * d).
    internal struct FlareLight
    {
        public Vector3 ToSun;
        public Color Sun, Sky, Ground, Haze;
        public float HazeDensity;
    }

    // Draws flares and their smoke. Positions are the map's own metres; the world's origin moves about.
    internal interface IFlareLook
    {
        int Begin(Vector3 pos, Vector3 vel, float burnTime, float seed);
        void Move(int id, Vector3 pos, Vector3 airVel, float heat, float dt);
        void End(int id);
        void Draw(Camera cam, Vector3 mapToWorld, Vector3 wind, in FlareLight light, float now, float dt);
        void Clear();
        void Dispose();
    }

    // What the game side can tell a renderer beyond the contract. A renderer without it still works.
    internal interface IFlareLookExtras
    {
        // Before each Draw. brightness 1 is the mod's default; clouds: the game's volumetric clouds are there to hide things.
        void Tune(float smokeAmount, float smokeSeconds, float brightness, bool clouds);
        // Right after Begin: the flash and small puff at the dispenser. planeVel carries the flash along, thrown points out of the dispenser.
        // pop: how strong a burst of burning crumbs comes with it, 0 for none, 1 for a big one.
        void Launch(int id, Vector3 planeVel, Vector3 thrown, float pop);
        // Remove this one's smoke now: there is too much, and it is the oldest.
        void Drop(int id);
        // Every frame, before Draw, for each plane whose wake may stir the smoke. pos: the wing's middle, on the map. airVel: against the
        // air. lift: which way the wings push it and how hard, in m/s2 (9.81 up in level flight). mass kg, span m, density kg/m3.
        // rotor: above 0 for a helicopter, whose wake is only partly like a wing's.
        void Plane(int key, Vector3 pos, Vector3 airVel, Vector3 lift, float mass, float span, float density, float strength, Vector3[] engines = null, float[] thrust = null, int count = 0, float rotor = 0f);
        // The same for each turning rotor: its hub on the map, the way it pulls, its radius in m and thrust in N, and how high the ground lies.
        void Rotor(Vector3 pos, Vector3 up, float radius, float thrust, Vector3 airVel, float density, float ground, float strength);
    }

    // Draws nothing and checks that it is called properly. The game's own look stays on while this one is in use.
    internal sealed class NullLook : IFlareLook, IFlareLookExtras
    {
        private readonly System.Collections.Generic.HashSet<int> burning = new System.Collections.Generic.HashSet<int>(), smoking = new System.Collections.Generic.HashSet<int>();
        private int next, wrong, dropped;

        public int Begin(Vector3 pos, Vector3 vel, float burnTime, float seed) { burning.Add(++next); return next; }
        public void Move(int id, Vector3 pos, Vector3 airVel, float heat, float dt)
        {
            if (!burning.Contains(id) || !(heat >= 0f && heat <= 1f) || !(dt >= 0f) || float.IsNaN(pos.x + pos.y + pos.z + airVel.x + airVel.y + airVel.z)) wrong++;
        }
        public void End(int id) { if (burning.Remove(id)) smoking.Add(id); else wrong++; }
        public void Launch(int id, Vector3 planeVel, Vector3 thrown, float pop) { if (!burning.Contains(id)) wrong++; }
        public void Plane(int key, Vector3 pos, Vector3 airVel, Vector3 lift, float mass, float span, float density, float strength, Vector3[] engines = null, float[] thrust = null, int count = 0, float rotor = 0f) { if (float.IsNaN(pos.x + airVel.x + lift.x + mass)) wrong++; }
        public void Rotor(Vector3 pos, Vector3 up, float radius, float thrust, Vector3 airVel, float density, float ground, float strength) { if (float.IsNaN(pos.x + up.x + thrust + airVel.x + ground) || !(radius > 0f)) wrong++; }
        public void Drop(int id) { if (smoking.Remove(id)) dropped++; else wrong++; }
        public void Tune(float smokeAmount, float smokeSeconds, float brightness, bool clouds) { }
        public void Draw(Camera cam, Vector3 mapToWorld, Vector3 wind, in FlareLight light, float now, float dt) { if (cam == null) wrong++; }
        public void Clear() { burning.Clear(); smoking.Clear(); }
        public void Dispose() => Clear();
        public override string ToString() => $"stand-in: {next} begun, {burning.Count} burning, {dropped} dropped, {wrong} wrong calls";
    }
}
