using System;
using System.Collections.Generic;

namespace BetterFlares
{
    // Which flares burn and whose smoke still hangs, so that there is never too much of it: the smoke of the flare that
    // went out first is dropped first, and a burning flare is never dropped. No Unity in here (see Tests).
    internal sealed class FlareBook
    {
        private readonly HashSet<int> burning = new HashSet<int>();
        private readonly Queue<(int Id, float Ended)> smoke = new Queue<(int, float)>();   // in the order they went out

        internal int Burning => burning.Count;
        internal int Smoking => smoke.Count;
        internal bool Empty => burning.Count + smoke.Count == 0;

        internal void Began(int id) => burning.Add(id);
        internal void Ended(int id, float now) { if (burning.Remove(id)) smoke.Enqueue((id, now)); }

        // Forgets smoke that has faded by itself, then lists in drop what must go to stay within most.
        internal void Tidy(float now, float seconds, int most, List<int> drop)
        {
            drop.Clear();
            while (smoke.Count > 0 && now - smoke.Peek().Ended > seconds) smoke.Dequeue();
            while (smoke.Count > 0 && burning.Count + smoke.Count > most) drop.Add(smoke.Dequeue().Id);
        }

        internal void Clear() { burning.Clear(); smoke.Clear(); }

        // The game starts a flare a few metres behind its dispenser (one physics step of flight). It is drawn from the
        // dispenser itself, and this is how much of that gap is left after so many seconds.
        internal static float Gap(float age) => (float)Math.Exp(-Math.Max(age, 0f) / 0.15f);

        // A gap longer than this is no such gap: the plane has jumped, or the dispenser is gone.
        internal static bool Believable(float gap, float speed) => gap <= speed * 0.1f + 3f;
    }
}
