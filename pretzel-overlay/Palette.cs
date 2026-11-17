// Up to three '#rrggbb' colours from a cover picture, for the aura: the same pick as the LiquidCloud userscript
// (groups of similar colours, ranked by how much of the cover they cover and how colourful they are).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;

namespace Pretzel
{
    static class Palette
    {
        static (double h, double s, double l) Hsl(double r, double g, double b)
        {
            r /= 255; g /= 255; b /= 255;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2;
            if (max == min) return (0, 0, l);
            double d = max - min;
            double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h * 60, s, l);
        }

        static string Hex(double h, double s, double l)
        {
            double a = s * Math.Min(l, 1 - l);
            Func<double, int> f = n =>
            {
                double k = (n + h / 30) % 12;
                return (int)Math.Round(255 * (l - a * Math.Max(-1, Math.Min(k - 3, Math.Min(9 - k, 1)))));
            };
            return "#" + f(0).ToString("x2") + f(8).ToString("x2") + f(4).ToString("x2");
        }

        public static string[] FromDataUrl(string dataUrl)
        {
            int comma = dataUrl.IndexOf(',');
            if (comma < 0) return new string[0];
            var pts = new List<double[]>();
            using (var source = Image.FromStream(new MemoryStream(Convert.FromBase64String(dataUrl.Substring(comma + 1)))))
            using (var small = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(source, 0, 0, 32, 32);
                }
                for (int y = 0; y < 32; y++)
                    for (int x = 0; x < 32; x++)
                    {
                        var c = small.GetPixel(x, y);
                        double l = Hsl(c.R, c.G, c.B).l;
                        if (l > 0.06 && l < 0.97) pts.Add(new double[] { c.R, c.G, c.B });
                    }
            }
            if (pts.Count < 12) return new[] { "#e6e6e6", "#9a9a9a", "#ffffff" };
            Func<double[], double[], double> dist = (a, b) => (a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2]);
            var sorted = pts.OrderBy(p => p[0] + p[1] + p[2]).ToList();
            var groups = Enumerable.Range(0, 5).Select(k => (c: (double[])sorted[(int)Math.Floor((k + 0.5) * sorted.Count / 5)].Clone(), n: 0)).ToArray();
            for (int round = 0; round < 10; round++)
            {
                var sums = groups.Select(_ => new double[4]).ToArray();
                foreach (var p in pts)
                {
                    int best = 0;
                    for (int k = 1; k < groups.Length; k++) if (dist(p, groups[k].c) < dist(p, groups[best].c)) best = k;
                    sums[best][0] += p[0]; sums[best][1] += p[1]; sums[best][2] += p[2]; sums[best][3]++;
                }
                for (int k = 0; k < groups.Length; k++)
                    groups[k] = sums[k][3] > 0 ? (new[] { sums[k][0] / sums[k][3], sums[k][1] / sums[k][3], sums[k][2] / sums[k][3] }, (int)sums[k][3]) : (groups[k].c, 0);
            }
            var ranked = groups.Where(g => g.n > 0).Select(g =>
            {
                var (h, s, l) = Hsl(g.c[0], g.c[1], g.c[2]);
                return (h, s, l, g.c, score: g.n * (0.5 + s) * Math.Min(1, l / 0.3));
            }).OrderByDescending(g => g.score).ToList();
            var picked = new List<(double h, double s, double l, double[] c, double score)>();
            foreach (var g in ranked)
            {
                if (picked.Count == 3) break;
                if (g.score < ranked[0].score * 0.08) break;
                if (picked.Any(p => dist(p.c, g.c) < 45 * 45)) continue;
                picked.Add(g);
            }
            var cols = picked.Select(g => (h: g.h, s: Math.Min(0.9, g.s * 1.1), l: Math.Min(0.74, Math.Max(0.4, g.l * 1.15)))).ToList();
            while (cols.Count < 3) { var last = cols[cols.Count - 1]; cols.Add(((last.h + 12) % 360, last.s, Math.Min(0.8, last.l + 0.14))); }
            return cols.Select(c => Hex(c.h, c.s, c.l)).ToArray();
        }
    }
}
