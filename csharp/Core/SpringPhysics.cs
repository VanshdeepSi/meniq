using System;

namespace OpenPixel.Core
{
    public readonly struct SpringSpec
    {
        public readonly float Stiffness;
        public readonly float Damping;
        public readonly float Mass;

        public SpringSpec(float stiffness, float damping, float mass = 1.0f)
        {
            Stiffness = stiffness;
            Damping = damping;
            Mass = mass;
        }

        public static SpringSpec FromResponse(float responseSec, float dampingRatio, float mass = 1.0f)
        {
            float r = Math.Clamp(responseSec, 0.04f, 2.0f);
            float m = Math.Max(0.05f, mass);
            float omega = (2.0f * MathF.PI) / r;
            float k = omega * omega * m;
            float c = 2.0f * dampingRatio * omega * m;
            return new SpringSpec(k, c, m);
        }
    }

    public static class SpringPresets
    {
        // ProMotion-calibrated analytical spring curves (identical trajectories across 60Hz-360Hz)
        public static readonly SpringSpec Open      = SpringSpec.FromResponse(0.28f, 0.86f);
        public static readonly SpringSpec Close     = SpringSpec.FromResponse(0.22f, 0.94f);
        public static readonly SpringSpec Fade      = SpringSpec.FromResponse(0.20f, 0.95f);
        public static readonly SpringSpec Panel     = SpringSpec.FromResponse(0.22f, 0.88f);
        public static readonly SpringSpec TabResize = SpringSpec.FromResponse(0.24f, 0.88f);
        public static readonly SpringSpec Bloom     = SpringSpec.FromResponse(0.16f, 0.88f);
        public static readonly SpringSpec DockSlide = SpringSpec.FromResponse(0.20f, 0.92f);
        public static readonly SpringSpec DockWave  = SpringSpec.FromResponse(0.14f, 0.90f);
        public static readonly SpringSpec Scroll    = SpringSpec.FromResponse(0.18f, 0.95f);

        public static float CubicEaseOut(float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            float inv = 1.0f - t;
            return 1.0f - (inv * inv * inv);
        }

        public static float CubicEaseInOut(float t)
        {
            t = Math.Clamp(t, 0.0f, 1.0f);
            return (t < 0.5f)
                ? (4.0f * t * t * t)
                : (1.0f - MathF.Pow(-2.0f * t + 2.0f, 3.0f) * 0.5f);
        }

        public static float SnapDipToWholePixel(float dip, float dpiScale)
        {
            if (dpiScale <= 0.01f) dpiScale = 1.0f;
            return MathF.Round(dip * dpiScale) / dpiScale;
        }
    }

    public sealed class Spring
    {
        public float Value;
        public float Target;
        public float Velocity;

        public Spring(float initial = 0.0f)
        {
            Value = initial;
            Target = initial;
            Velocity = 0.0f;
        }

        public void Snap(float v)
        {
            Value = v;
            Target = v;
            Velocity = 0.0f;
        }

        public void SetTarget(float t, bool reduceMotion = false)
        {
            Target = t;
            if (reduceMotion)
            {
                Snap(t);
            }
        }

        public bool IsSettled(float eps = 0.002f, float velEps = 0.01f)
        {
            bool settled = MathF.Abs(Target - Value) < eps && MathF.Abs(Velocity) < velEps;
            if (settled)
            {
                Value = Target;
                Velocity = 0.0f;
            }
            return settled;
        }

        // The hero demo's own "ease": v += (target - v) * (1 - e^(-dt * rate)).
        // Used where the demo drives a value that way instead of with a spring.
        public bool StepExponential(float elapsedSec, float rate, float speedMultiplier = 1.0f, bool reduceMotion = false)
        {
            if (reduceMotion)
            {
                Snap(Target);
                return false;
            }
            float dt = Math.Clamp(elapsedSec * speedMultiplier, 0.0f, 0.05f);
            Value += (Target - Value) * (1.0f - MathF.Exp(-dt * rate));
            if (MathF.Abs(Target - Value) < 0.001f)
            {
                Value = Target;
                Velocity = 0.0f;
                return false;
            }
            return true;
        }

        public bool Step(float elapsedSec, in SpringSpec spec, float speedMultiplier = 1.0f, bool reduceMotion = false)
        {
            if (reduceMotion)
            {
                Snap(Target);
                return false;
            }
            if (IsSettled())
            {
                Value = Target;
                Velocity = 0.0f;
                return false;
            }

            // Closed-form analytical damped harmonic oscillator (underdamped, critically damped, overdamped).
            // Eliminates variable-dt Euler integration error so motion is identical from 60Hz to 360Hz.
            double dt = Math.Clamp(elapsedSec * speedMultiplier, 0.001, 0.025);
            double mass = Math.Max(0.01, spec.Mass);
            double stiffness = Math.Max(0.01, spec.Stiffness);
            double damping = Math.Max(0.0, spec.Damping);

            double omega0 = Math.Sqrt(stiffness / mass);
            double zeta = damping / (2.0 * Math.Sqrt(stiffness * mass));
            double x0 = Value - Target;
            double v0 = Velocity;
            double x, v;

            if (Math.Abs(zeta - 1.0) <= 1e-4)
            {
                double exp = Math.Exp(-omega0 * dt);
                double a = x0;
                double b = v0 + omega0 * x0;
                double poly = a + b * dt;
                x = exp * poly;
                v = exp * (b - omega0 * poly);
            }
            else if (zeta < 1.0)
            {
                double wd = omega0 * Math.Sqrt(1.0 - zeta * zeta);
                double decay = Math.Exp(-zeta * omega0 * dt);
                double a = x0;
                double b = (v0 + zeta * omega0 * x0) / wd;
                double cos = Math.Cos(wd * dt);
                double sin = Math.Sin(wd * dt);
                x = decay * (a * cos + b * sin);
                v = decay * ((b * wd - zeta * omega0 * a) * cos - (a * wd + zeta * omega0 * b) * sin);
            }
            else
            {
                double sq = Math.Sqrt(zeta * zeta - 1.0);
                double r1 = -omega0 * (zeta - sq);
                double r2 = -omega0 * (zeta + sq);
                double c2 = (v0 - r1 * x0) / (r2 - r1);
                double c1 = x0 - c2;
                double e1 = Math.Exp(r1 * dt);
                double e2 = Math.Exp(r2 * dt);
                x = c1 * e1 + c2 * e2;
                v = c1 * r1 * e1 + c2 * r2 * e2;
            }

            Value = Target + (float)x;
            Velocity = (float)v;

            if (IsSettled())
            {
                Value = Target;
                Velocity = 0.0f;
                return false;
            }
            return true;
        }
    }
}
