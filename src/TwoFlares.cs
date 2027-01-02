using UnityEngine;

namespace BetterFlares
{
    // The flare that every aircraft drops, and beside it the smaller one of our Black Hawk (the MH-60L mod): simulated on its own, with its own
    // flame and smoke, after pictures of real ones. To the rest of the mod they are one renderer. The small one is only there once asked for.
    internal sealed class TwoFlares : IFlareLook, IFlareLookExtras
    {
        private const int Small = 1 << 30;      // added to the numbers of the small ones
        private readonly RibbonLook usual;
        private RibbonLook small;

        internal TwoFlares(RibbonLook usual) { this.usual = usual; }

        internal bool HasSmall => small != null;

        // What belongs to the small flare whatever its data: half the burning mass, so half the light and glare.
        internal void Add(RibbonLook look)
        {
            look.Width = 0.5f; look.Smoke = 0.42f; look.Lasts = 0.75f; look.Nearer = 0.997f; look.Shreds = true;
            look.CoreGain *= 0.15f; look.FlameGain *= 35f; look.GlowGain *= 0.5f; look.LightPower *= 0.5f; look.SparkGain *= 0.8f;
            small = look;
        }

        internal float SmallWidth { set { if (small != null) small.Width = 0.5f * value; } }

        public int BeginSmall(Vector3 pos, Vector3 vel, float burnTime, float seed)
        {
            if (small == null) return Begin(pos, vel, burnTime, seed);
            int id = small.Begin(pos, vel, burnTime, seed);
            return id < 0 ? id : id + Small;
        }

        private RibbonLook Of(ref int id)
        {
            if (id < Small) return usual;
            id -= Small;
            return small;
        }

        public int Begin(Vector3 pos, Vector3 vel, float burnTime, float seed) => usual.Begin(pos, vel, burnTime, seed);
        public void Move(int id, Vector3 pos, Vector3 airVel, float heat, float dt) { RibbonLook l = Of(ref id); l.Move(id, pos, airVel, heat, dt); }
        public void End(int id) { RibbonLook l = Of(ref id); l.End(id); }
        public void Launch(int id, Vector3 planeVel, Vector3 thrown, float pop) { RibbonLook l = Of(ref id); l.Launch(id, planeVel, thrown, pop); }
        public void Drop(int id) { RibbonLook l = Of(ref id); l.Drop(id); }

        public void Tune(float smokeAmount, float smokeSeconds, float brightness, bool clouds)
        {
            usual.Tune(smokeAmount, smokeSeconds, brightness, clouds);
            small?.Tune(smokeAmount, smokeSeconds, brightness, clouds);
        }

        public void Plane(int key, Vector3 pos, Vector3 airVel, Vector3 lift, float mass, float span, float density, float strength, Vector3[] engines = null, float[] thrust = null, int count = 0, float rotor = 0f)
        {
            usual.Plane(key, pos, airVel, lift, mass, span, density, strength, engines, thrust, count, rotor);
            small?.Plane(key, pos, airVel, lift, mass, span, density, strength, engines, thrust, count, rotor);
        }

        public void Rotor(Vector3 pos, Vector3 up, float radius, float thrust, Vector3 airVel, float density, float ground, float strength)
        {
            usual.Rotor(pos, up, radius, thrust, airVel, density, ground, strength);
            small?.Rotor(pos, up, radius, thrust, airVel, density, ground, strength);
        }

        public void Draw(Camera cam, Vector3 mapToWorld, Vector3 wind, in FlareLight light, float now, float dt)
        {
            usual.Draw(cam, mapToWorld, wind, in light, now, dt);
            small?.Draw(cam, mapToWorld, wind, in light, now, dt);
        }

        public void Clear() { usual.Clear(); small?.Clear(); }
        public void Dispose() { usual.Dispose(); small?.Dispose(); }
        public override string ToString() => $"{usual}{(small == null ? "" : $", Black Hawk: {small}")}";
    }
}
