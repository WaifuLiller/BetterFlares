using System;

namespace BetterFlares
{
    internal static class FlareRules
    {
        public const float MaxScale = 4f;

        // The game keeps an aircraft's heat sources within this distance of it; flares were dropped past it.
        public const float NativeKeepRange = 100f;

        // How often the game's IR seeker re-checks its lock (seconds); the lingering pull is added per check.
        public const float LockCheckSeconds = 0.25f;

        public static float BurnScale(float configured) =>
            float.IsNaN(configured) ? 1f : Math.Clamp(configured, 1f, MaxScale);

        // between: 1 when the flare sits on the line from the aircraft towards the missile, 0 when it is off to
        // the side or behind the aircraft. The game's own share per flare is (1 + sideness) / rejection; at full
        // "between" the total becomes bonus times that, easing back to the game's value as the flare moves aside.
        public static float ExtraDazzle(float sideness, float between, float rejection, float bonus)
        {
            if (rejection <= 0f || float.IsNaN(bonus) || float.IsNaN(between)) return 0f;
            float scale = Math.Clamp(bonus, 1f, MaxScale) - 1f;
            return Share(sideness, rejection) * scale * Math.Clamp(between, 0f, 1f);
        }

        // The full dazzle one flare gives at release, with the between bonus.
        public static float ReleaseDazzle(float sideness, float between, float rejection, float bonus)
        {
            if (rejection <= 0f) return 0f;
            float scale = Math.Clamp(float.IsNaN(bonus) ? 1f : bonus, 1f, MaxScale) - 1f;
            return Share(sideness, rejection) * (1f + scale * Math.Clamp(float.IsNaN(between) ? 0f : between, 0f, 1f));
        }

        private static float Share(float sideness, float rejection) => (1f + Math.Clamp(sideness, 0f, 1f)) / rejection;

        // Heat of a burning flare, 1 at release to 0 at burnout. A square-root fade: it stays hot for most of
        // its burn, then cools off quickly at the end, like a magnesium flare guttering out.
        public static float Heat(float elapsed, float total)
        {
            if (total <= 0f || float.IsNaN(elapsed)) return 0f;
            float left = Math.Clamp(1f - elapsed / total, 0f, 1f);
            return (float)Math.Sqrt(left);
        }

        // How fast a flare's flicker wanders (noise cycles per second).
        public const float FlickerSpeed = 9f;

        // Flicker multiplier for a flare's light, from a 0..1 noise sample. A gentle shimmer (about ±12%)
        // while it burns hot, growing to about ±45% as it cools and gutters out. strength 0 turns it off.
        public static float Flicker(float noise, float heat, float strength)
        {
            if (strength <= 0f || float.IsNaN(noise) || float.IsNaN(strength)) return 1f;
            float cool = 1f - Math.Clamp(heat, 0f, 1f);
            float amplitude = (0.12f + 0.33f * cool) * Math.Clamp(strength, 0f, 2f);
            float swing = (Math.Clamp(noise, 0f, 1f) - 0.5f) * 2f;
            return Math.Max(0f, 1f + amplitude * swing);
        }

        // How bright a flare is drawn: its fade times its flicker, scaled so that the flicker's peak at full heat is 1.
        public static float Shown(float fade, float noise, float heat, float strength)
        {
            float peak = 1f + 0.12f * (float.IsNaN(strength) ? 0f : Math.Clamp(strength, 0f, 2f));
            return Math.Clamp(fade * Flicker(noise, heat, strength) / peak, 0f, 1f);
        }

        // The colour of the light a simulated flare throws, linear. A little warmer than the glow drawn round it (1, .52, .2):
        // the white core and the 2000-2600 K flame together. Below this heat it reddens towards the flame of about 2100 K.
        public const float ReddensBelow = 0.4f;

        public static void LightColour(float heat, out float r, out float g, out float b)
        {
            float cool = float.IsNaN(heat) ? 0f : 1f - Math.Clamp(heat / ReddensBelow, 0f, 1f);
            r = 1f;
            g = 0.48f + (0.3f - 0.48f) * cool;
            b = 0.17f + (0.02f - 0.17f) * cool;
        }

        // How bright a linear colour looks.
        public static float Luminance(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

        // What the lamp's intensity is multiplied by so that the new colour lights things as brightly as the game's own (linear) did.
        public static float LightMatch(float r, float g, float b)
        {
            LightColour(1f, out float hotR, out float hotG, out float hotB);
            return Luminance(r, g, b) / Luminance(hotR, hotG, hotB);
        }

        // Lingering pull of one flare over one lock check: spread so a flare at full heat for its whole burn
        // would add `linger` extra releases' worth of dazzle (the square-root fade makes it about two thirds).
        public static float LingerDazzle(float releaseDazzle, float heat, float total, float linger, float seconds = LockCheckSeconds)
        {
            if (total <= 0f || heat <= 0f || linger <= 0f || releaseDazzle <= 0f) return 0f;
            return releaseDazzle * Math.Clamp(linger, 0f, MaxScale) * Math.Clamp(heat, 0f, 1f) * seconds / total;
        }
    }
}
