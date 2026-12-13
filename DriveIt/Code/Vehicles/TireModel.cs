using UnityEngine;

namespace DriveIt.Vehicles
{
    /// <summary>
    /// Normalized tire force curves (Pacejka "Magic Formula" family, E = 0 form).
    ///
    /// F(x) = sin(C * atan(B * x))
    ///
    /// With E = 0 both the peak location and the sliding asymptote have closed forms, so the
    /// curve is parameterized by quantities that are easy to tune and reason about:
    ///   - peakX      : slip at which grip is maximal (slip ratio, or slip angle in radians)
    ///   - slideRatio : sliding grip / peak grip (kinetic / static friction), in (0, 1).
    ///
    ///   C = 2 - 2*asin(slideRatio)/pi      -> force tends to sin(C*pi/2) = slideRatio as x -> infinity
    ///   B = tan(pi/(2C)) / peakX           -> force peaks at exactly 1.0 when x = peakX
    /// </summary>
    internal static class TireModel
    {
        private const float MIN_SLIDE_RATIO = 0.2f;
        private const float MAX_SLIDE_RATIO = 0.98f; // 1.0 would make B infinite (a step function)
        private const float EPS = 1e-5f;

        /// <summary>Signed normalized force in [-1, 1]. Magnitude peaks at 1 at |x| = peakX.</summary>
        public static float Curve(float x, float peakX, float slideRatio)
        {
            float ax = Mathf.Abs(x);
            if (ax < EPS)
            {
                return 0.0f;
            }

            float r = Mathf.Clamp(slideRatio, MIN_SLIDE_RATIO, MAX_SLIDE_RATIO);
            float c = 2.0f - 2.0f * Mathf.Asin(r) / Mathf.PI;
            float b = Mathf.Tan(Mathf.PI / (2.0f * c)) / Mathf.Max(peakX, EPS);
            return Mathf.Sign(x) * Mathf.Sin(c * Mathf.Atan(b * ax));
        }

        /// <summary>
        /// Combined slip.
        ///   Directional model (physical): slip components are normalized by their peaks, merged into ONE slip
        ///   vector, the force magnitude comes from a single curve, and it is split along the slip direction.
        ///   A locked or spinning wheel (huge slip ratio) therefore puts nearly all its force on the long axis
        ///   and keeps little lateral grip.
        ///   Split model (arcade): each axis has its own curve, limited by a friction circle. Wheelspin keeps
        ///   lateral grip, which is forgiving and stable.
        /// directionalBlend: 0 = split model, 1 = directional model.
        /// </summary>
        public static void CombinedSlip(float slipRatio, float slipAngle, float peakSlipRatio, float peakSlipAngle,
            float slideRatioLong, float slideRatioLat, float directionalBlend, out float longNorm, out float latNorm)
        {
            float blend = Mathf.Clamp01(directionalBlend);

            // ---- Directional (combined) ----
            float dirLong = 0.0f;
            float dirLat = 0.0f;
            if (blend > 0.0f)
            {
                float sx = slipRatio / Mathf.Max(peakSlipRatio, EPS);
                float sy = slipAngle / Mathf.Max(peakSlipAngle, EPS);
                float s = Mathf.Sqrt(sx * sx + sy * sy);
                if (s > EPS)
                {
                    // s == 1 is the peak of either pure axis, so the curve peaks at exactly 1.0 there.
                    // The merged slip uses the average slide ratio.
                    float f = Curve(s, 1.0f, 0.5f * (slideRatioLong + slideRatioLat));
                    dirLong = f * sx / s;
                    dirLat = f * sy / s;
                }
            }

            // ---- Split (independent axes + friction circle) ----
            float splitLong = 0.0f;
            float splitLat = 0.0f;
            if (blend < 1.0f)
            {
                float fx = Curve(slipRatio, peakSlipRatio, slideRatioLong);
                float fy = Curve(slipAngle, peakSlipAngle, slideRatioLat);
                float demand = Mathf.Sqrt(fx * fx + fy * fy);
                float scale = demand > 1.0f ? 1.0f / demand : 1.0f;
                splitLong = fx * scale;
                splitLat = fy * scale;
            }

            longNorm = Mathf.Lerp(splitLong, dirLong, blend);
            latNorm = Mathf.Lerp(splitLat, dirLat, blend);
        }
    }
}
