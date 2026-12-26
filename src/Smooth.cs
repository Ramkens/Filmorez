using System;
using System.Collections.Generic;

namespace Filmorez
{
    /// <summary>Стык двух кусков: сколько кадров прежний план растворяется в новом и сколько секунд перетекает звук.</summary>
    public class Joint { public int Frames; public double Audio; public bool SameShot; }

    /// <summary>Мягкие стыки: границы ставятся на склейки фильма, остальные растворяются, звук перетекает.</summary>
    public static class Smooth
    {
        /// <summary>shots - склейки фильма в секундах исходника. Меняет границы кусков, время слов и список стыков.</summary>
        public static void Polish(Cut cut, List<double> shots, Sense ear, Settings s)
        {
            int fps = s.Fps; double fr = 1.0 / fps; List<Seg> g = cut.Segs;
            Func<double, double> q = delegate(double t) { return Math.Round(t * fps) / fps; };
            if (s.SmoothCuts)
            {
                for (int i = 0; i < g.Count; i++)
                {
                    double first = 1e18, last = -1; foreach (Word w in cut.Src) if (w.S < g[i].B && w.E > g[i].A) { first = Math.Min(first, w.S); last = Math.Max(last, w.E); }
                    if (last < 0) continue;                                  // вставка без слов: её границы выбраны по звуку
                    foreach (double c0 in shots)
                    {
                        double c = q(c0);
                        if (c > g[i].A && c < g[i].A + 0.4 && c <= first - 0.02) g[i].A = c;       // обрывок прошлого плана в начале куска
                        if (c < g[i].B && c > g[i].B - 0.4 && c >= last) { g[i].B = c; break; }       // обрывок следующего плана в конце
                    }
                }
                for (int i = g.Count - 1; i > 0; i--) if (g[i].A - g[i - 1].B < 0.2) { g[i - 1].B = g[i].B; g.RemoveAt(i); }    // такая дырка не даёт темпа, только рывок
            }
            cut.Joints.Clear();
            for (int i = 1; i < g.Count; i++)
            {
                double a = g[i - 1].B, b = g[i].A, gap = b - a, next = 1e18; var j = new Joint { SameShot = true };
                foreach (double c in shots) { if (c > a - fr && c < b + fr) j.SameShot = false; if (c > a - fr / 2) next = Math.Min(next, c); }
                bool music = ear != null && ear.MusicAt(a - 1, b + 1) > 0.4;
                j.Audio = Math.Min(!s.SmoothCuts ? 0.008 : music ? 0.25 : 0.07, Math.Min(gap / 2, Math.Min(g[i - 1].Len, g[i].Len) / 3));
                if (s.SmoothCuts)
                {   // тот же план - прыжок лица, его растворяем; соседние планы - обычная монтажная склейка; далёкая сцена - наплыв
                    int want = j.SameShot ? 6 : gap > 4 ? 8 : 0, room = (int)Math.Floor((Math.Min(next, b) - a) * fps + 0.01), len = (int)Math.Round(g[i].Len * fps) - 2;
                    j.Frames = Math.Min(want, Math.Min(room, len)); if (j.Frames < 3) j.Frames = 0;
                }
                cut.Joints.Add(j);
            }
            cut.Remap();
        }
    }
}
