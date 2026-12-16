using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using OpenPixel.Core;

namespace OpenPixel.Rendering
{
    /// <summary>
    /// Procedural interactive desktop companions (Cat, Dog, Bunny, Fox, Mini-Bot)
    /// perched cleanly inside the resting desktop notch.
    /// Allocates zero per-frame managed pens/brushes and drops strictly to 0 FPS
    /// whenever the notch is covered, collapsed to slim strip, or running games/battery saver.
    /// </summary>
    public static class NotchCompanionRenderer
    {
        public static readonly (string Id, string Label)[] Choices =
        {
            ("off", "Off"),
            ("cat", "Cat"),
            ("dog", "Dog"),
            ("bunny", "Bunny"),
            ("fox", "Fox"),
            ("bot", "Bot")
        };

        private static long _petUntilMs;
        private static long _petStartMs;

        private static readonly SolidBrush FillBrush = new(Color.White);
        private static readonly Pen StrokePen = new(Color.White, 1.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        private static readonly PointF[] TriPts = new PointF[3];

        public static bool IsPetBoostActive => Environment.TickCount64 < _petUntilMs;

        public static void Pet()
        {
            long now = Environment.TickCount64;
            _petStartMs = now;
            _petUntilMs = now + 1850L;
        }

        public static string NormalizeId(string raw)
        {
            string s = (raw ?? "cat").Trim().ToLowerInvariant();
            foreach (var c in Choices)
                if (c.Id == s) return c.Id;
            return "cat";
        }

        private static Color WithAlpha(Color baseColor, float opacity, byte extraAlpha = 255)
        {
            int a = (int)Math.Clamp(baseColor.A * opacity * (extraAlpha / 255.0f), 0, 255);
            return Color.FromArgb(a, baseColor.R, baseColor.G, baseColor.B);
        }

        private static void FillTri(Graphics g, float x1, float y1, float x2, float y2, float x3, float y3, Color col)
        {
            FillBrush.Color = col;
            TriPts[0] = new PointF(x1, y1);
            TriPts[1] = new PointF(x2, y2);
            TriPts[2] = new PointF(x3, y3);
            g.FillPolygon(FillBrush, TriPts);
        }

        private static void FillCircle(Graphics g, float cx, float cy, float r, Color col)
        {
            FillBrush.Color = col;
            g.FillEllipse(FillBrush, cx - r, cy - r, r * 2.0f, r * 2.0f);
        }

        private static void FillRoundBox(Graphics g, float x, float y, float w, float h, float radius, Color col)
        {
            float d = Math.Min(radius * 2.0f, Math.Min(w, h));
            if (d <= 0.5f)
            {
                FillBrush.Color = col;
                g.FillRectangle(FillBrush, x, y, w, h);
                return;
            }
            using var gp = new GraphicsPath();
            gp.AddArc(x, y, d, d, 180, 90);
            gp.AddArc(x + w - d, y, d, d, 270, 90);
            gp.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            gp.AddArc(x, y + h - d, d, d, 90, 90);
            gp.CloseFigure();
            FillBrush.Color = col;
            g.FillPath(FillBrush, gp);
        }

        private static void DrawEye(Graphics g, float ex, float ey, bool happy, bool blinking, Color eyeCol, float size = 1.25f)
        {
            if (happy)
            {
                StrokePen.Color = eyeCol;
                StrokePen.Width = 1.25f;
                g.DrawArc(StrokePen, ex - size * 1.15f, ey - size * 0.5f, size * 2.3f, size * 1.6f, 200, 140);
            }
            else if (blinking)
            {
                StrokePen.Color = eyeCol;
                StrokePen.Width = 1.15f;
                g.DrawLine(StrokePen, ex - size, ey, ex + size, ey);
            }
            else
            {
                FillCircle(g, ex, ey, size, eyeCol);
            }
        }

        private static void DrawHeart(Graphics g, float cx, float cy, float size, Color col)
        {
            float r = size * 0.36f;
            FillCircle(g, cx - r * 0.85f, cy - r * 0.35f, r, col);
            FillCircle(g, cx + r * 0.85f, cy - r * 0.35f, r, col);
            FillTri(g, cx - size * 0.62f, cy - r * 0.05f, cx + size * 0.62f, cy - r * 0.05f, cx, cy + size * 0.58f, col);
        }

        public static void DrawCompanion(
            LiquidGlassRenderer r,
            RectangleF bounds,
            string companionId,
            float timeSec,
            bool musicPlaying,
            Color accent,
            bool lightTheme)
        {
            string id = NormalizeId(companionId);
            if (id == "off" || r?.G == null || bounds.Width < 14.0f || bounds.Height < 12.0f) return;

            Graphics g = r.G;
            float op = Math.Clamp(r.Opacity, 0.0f, 1.0f);
            if (op < 0.03f) return;

            long nowMs = Environment.TickCount64;
            bool petted = nowMs < _petUntilMs;
            float petT = petted ? Math.Clamp((nowMs - _petStartMs) / 1850.0f, 0.0f, 1.0f) : 0.0f;

            float breath = MathF.Sin(timeSec * 2.4f);
            float hop = petted
                ? MathF.Abs(MathF.Sin(petT * MathF.PI * 5.0f)) * 2.8f
                : (musicPlaying ? MathF.Abs(MathF.Sin(timeSec * 5.2f)) * 1.35f : 0.0f);
            bool blinking = !petted && ((timeSec % 3.9f) > 3.72f);
            float earTwitch = MathF.Sin(timeSec * 1.7f) > 0.94f ? 1.1f : 0.0f;
            float tailWag = MathF.Sin(timeSec * (petted ? 14.0f : (musicPlaying ? 7.5f : 3.2f)));

            float cx = bounds.X + bounds.Width * 0.5f;
            float baseY = bounds.Bottom - 2.0f - hop;

            switch (id)
            {
                case "cat":
                {
                    Color fur = WithAlpha(lightTheme ? Color.FromArgb(44, 48, 60) : Color.FromArgb(238, 234, 244), op);
                    Color earInner = WithAlpha(Color.FromArgb(255, 148, 172), op);
                    Color eyeCol = WithAlpha(lightTheme ? Color.FromArgb(245, 248, 252) : Color.FromArgb(24, 26, 34), op);
                    Color collar = WithAlpha(accent, op);

                    // Curved tail
                    StrokePen.Color = fur;
                    StrokePen.Width = 2.1f;
                    float tailTipX = cx + 8.5f + tailWag * 2.2f;
                    float tailTipY = baseY - 8.5f - MathF.Abs(tailWag) * 1.5f;
                    g.DrawBezier(StrokePen, cx + 4.2f, baseY - 2.0f, cx + 8.0f, baseY - 1.5f, cx + 10.5f, baseY - 6.0f, tailTipX, tailTipY);

                    // Body + Head
                    FillRoundBox(g, cx - 5.2f, baseY - 6.8f - breath * 0.3f, 10.4f, 6.8f + breath * 0.3f, 3.2f, fur);
                    FillRoundBox(g, cx - 5.6f, baseY - 12.6f, 11.2f, 8.2f, 4.0f, fur);
                    // Pointed Ears
                    FillTri(g, cx - 5.2f, baseY - 10.4f, cx - 5.5f, baseY - 16.0f - earTwitch, cx - 1.4f, baseY - 12.0f, fur);
                    FillTri(g, cx + 5.2f, baseY - 10.4f, cx + 5.5f, baseY - 16.0f, cx + 1.4f, baseY - 12.0f, fur);
                    FillTri(g, cx - 4.4f, baseY - 11.0f, cx - 4.5f, baseY - 14.3f - earTwitch, cx - 2.3f, baseY - 12.1f, earInner);
                    FillTri(g, cx + 4.4f, baseY - 11.0f, cx + 4.5f, baseY - 14.3f, cx + 2.3f, baseY - 12.1f, earInner);

                    // Accent Collar
                    StrokePen.Color = collar;
                    StrokePen.Width = 1.4f;
                    g.DrawLine(StrokePen, cx - 3.6f, baseY - 5.0f, cx + 3.6f, baseY - 5.0f);

                    DrawEye(g, cx - 2.3f, baseY - 8.8f, petted, blinking, eyeCol, 1.15f);
                    DrawEye(g, cx + 2.3f, baseY - 8.8f, petted, blinking, eyeCol, 1.15f);
                    FillCircle(g, cx, baseY - 7.3f, 0.85f, earInner);
                    break;
                }
                case "dog":
                {
                    Color fur = WithAlpha(Color.FromArgb(228, 168, 96), op);
                    Color ear = WithAlpha(Color.FromArgb(148, 92, 46), op);
                    Color eyeCol = WithAlpha(Color.FromArgb(28, 22, 18), op);
                    Color collar = WithAlpha(accent, op);

                    // Wagging Tail
                    StrokePen.Color = ear;
                    StrokePen.Width = 2.0f;
                    g.DrawLine(StrokePen, cx + 4.5f, baseY - 3.2f, cx + 8.6f + tailWag * 2.4f, baseY - 8.2f);

                    // Body + Head
                    FillRoundBox(g, cx - 5.2f, baseY - 6.8f - breath * 0.3f, 10.4f, 6.8f + breath * 0.3f, 3.2f, fur);
                    FillRoundBox(g, cx - 5.4f, baseY - 12.8f, 10.8f, 8.4f, 3.8f, fur);

                    // Floppy Ears
                    FillRoundBox(g, cx - 7.0f, baseY - 11.4f - earTwitch * 0.5f, 3.0f, 6.4f, 1.4f, ear);
                    FillRoundBox(g, cx + 4.0f, baseY - 11.4f, 3.0f, 6.4f, 1.4f, ear);

                    // Collar + tag
                    StrokePen.Color = collar;
                    StrokePen.Width = 1.5f;
                    g.DrawLine(StrokePen, cx - 3.8f, baseY - 4.9f, cx + 3.8f, baseY - 4.9f);

                    DrawEye(g, cx - 2.1f, baseY - 9.0f, petted, blinking, eyeCol, 1.15f);
                    DrawEye(g, cx + 2.1f, baseY - 9.0f, petted, blinking, eyeCol, 1.15f);
                    FillCircle(g, cx, baseY - 7.1f, 1.1f, eyeCol);
                    break;
                }
                case "bunny":
                {
                    Color fur = WithAlpha(Color.FromArgb(242, 244, 250), op);
                    Color earInner = WithAlpha(Color.FromArgb(255, 162, 186), op);
                    Color eyeCol = WithAlpha(Color.FromArgb(30, 32, 42), op);

                    // Cotton pom tail
                    FillCircle(g, cx + 5.6f, baseY - 2.2f, 2.0f, fur);
                    // Body + Head
                    FillRoundBox(g, cx - 5.0f, baseY - 6.4f - breath * 0.3f, 10.0f, 6.4f + breath * 0.3f, 3.2f, fur);
                    FillRoundBox(g, cx - 5.2f, baseY - 11.6f, 10.4f, 7.6f, 3.6f, fur);
                    // Tall Bunny Ears
                    FillRoundBox(g, cx - 4.2f, baseY - 18.2f - earTwitch, 2.8f, 7.6f, 1.4f, fur);
                    FillRoundBox(g, cx + 1.4f, baseY - 18.0f, 2.8f, 7.4f, 1.4f, fur);
                    FillRoundBox(g, cx - 3.6f, baseY - 17.0f - earTwitch, 1.5f, 5.2f, 0.7f, earInner);
                    FillRoundBox(g, cx + 2.1f, baseY - 16.8f, 1.5f, 5.0f, 0.7f, earInner);

                    DrawEye(g, cx - 2.1f, baseY - 8.2f, petted, blinking, eyeCol, 1.1f);
                    DrawEye(g, cx + 2.1f, baseY - 8.2f, petted, blinking, eyeCol, 1.1f);
                    FillCircle(g, cx, baseY - 6.8f, 0.85f, earInner);
                    break;
                }
                case "fox":
                {
                    Color fur = WithAlpha(Color.FromArgb(240, 112, 52), op);
                    Color cream = WithAlpha(Color.FromArgb(250, 242, 234), op);
                    Color darkEar = WithAlpha(Color.FromArgb(38, 32, 36), op);
                    Color eyeCol = WithAlpha(Color.FromArgb(24, 20, 22), op);

                    // Bushy tail with white tip
                    StrokePen.Color = fur;
                    StrokePen.Width = 2.8f;
                    float tx = cx + 8.6f + tailWag * 2.0f;
                    float ty = baseY - 7.5f;
                    g.DrawBezier(StrokePen, cx + 4.0f, baseY - 2.0f, cx + 7.5f, baseY - 1.4f, cx + 9.5f, baseY - 5.0f, tx, ty);
                    FillCircle(g, tx, ty, 1.65f, cream);

                    // Body + Head
                    FillRoundBox(g, cx - 5.2f, baseY - 6.6f - breath * 0.3f, 10.4f, 6.6f + breath * 0.3f, 3.0f, fur);
                    FillRoundBox(g, cx - 5.8f, baseY - 12.6f, 11.6f, 8.0f, 3.6f, fur);
                    // White cheek puffs
                    FillCircle(g, cx - 3.4f, baseY - 6.4f, 2.1f, cream);
                    FillCircle(g, cx + 3.4f, baseY - 6.4f, 2.1f, cream);
                    // Pointed Ears with dark tips
                    FillTri(g, cx - 5.4f, baseY - 10.8f, cx - 6.0f, baseY - 16.4f - earTwitch, cx - 1.3f, baseY - 12.2f, fur);
                    FillTri(g, cx + 5.4f, baseY - 10.8f, cx + 6.0f, baseY - 16.4f, cx + 1.3f, baseY - 12.2f, fur);
                    FillTri(g, cx - 5.6f, baseY - 14.0f, cx - 6.0f, baseY - 16.4f - earTwitch, cx - 3.6f, baseY - 14.6f, darkEar);
                    FillTri(g, cx + 5.6f, baseY - 14.0f, cx + 6.0f, baseY - 16.4f, cx + 3.6f, baseY - 14.6f, darkEar);

                    DrawEye(g, cx - 2.3f, baseY - 8.8f, petted, blinking, eyeCol, 1.15f);
                    DrawEye(g, cx + 2.3f, baseY - 8.8f, petted, blinking, eyeCol, 1.15f);
                    FillCircle(g, cx, baseY - 6.8f, 0.95f, darkEar);
                    break;
                }
                case "bot":
                {
                    Color shell = WithAlpha(lightTheme ? Color.FromArgb(56, 64, 82) : Color.FromArgb(204, 214, 232), op);
                    Color visor = WithAlpha(Color.FromArgb(14, 18, 28), op);
                    Color led = WithAlpha(petted ? Color.FromArgb(52, 211, 153) : accent, op);

                    // Bobbing antenna
                    float antX = cx + MathF.Sin(timeSec * 3.0f) * 1.4f;
                    StrokePen.Color = shell;
                    StrokePen.Width = 1.3f;
                    g.DrawLine(StrokePen, cx, baseY - 13.0f, antX, baseY - 16.4f);
                    FillCircle(g, antX, baseY - 16.8f, 1.3f, led);

                    // Body + Rounded Head
                    FillRoundBox(g, cx - 4.4f, baseY - 5.2f, 8.8f, 4.6f, 2.0f, shell);
                    FillRoundBox(g, cx - 6.0f, baseY - 13.2f, 12.0f, 8.6f, 3.0f, shell);
                    FillRoundBox(g, cx - 4.5f, baseY - 11.4f, 9.0f, 5.2f, 1.8f, visor);

                    DrawEye(g, cx - 2.0f, baseY - 8.8f, petted, blinking, led, 1.25f);
                    DrawEye(g, cx + 2.0f, baseY - 8.8f, petted, blinking, led, 1.25f);
                    break;
                }
            }

            // Happy floating heart burst when clicked/petted
            if (petted)
            {
                float hAlpha = Math.Clamp(1.0f - MathF.Pow(petT, 1.4f), 0.0f, 1.0f);
                Color heartCol = WithAlpha(Color.FromArgb(255, 102, 134), op * hAlpha);
                DrawHeart(g, cx - 6.5f - petT * 3.5f, baseY - 14.0f - petT * 10.0f, 4.2f, heartCol);
                DrawHeart(g, cx + 6.0f + petT * 4.5f, baseY - 12.5f - petT * 13.0f, 3.6f, heartCol);
            }
        }
    }
}
