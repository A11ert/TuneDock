using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TuneDock;

// Главный цвет обложки — для кнопок и полосок (Настройки → Внешний вид → Цвет акцента → Из обложки)
static class CoverColor
{
    const int Side = 48, Bins = 24;   // уменьшаем обложку до 48 точек и раскладываем точки по 24 оттенкам

    // Самый заметный оттенок (0–360) и его насыщенность (0–1). Яркая точка весит больше бледной: на серой обложке
    // с красной надписью главный — красный. Цветного почти нет — насыщенность 0 (серые кнопки)
    public static (double Hue, double Sat) Tone(BitmapSource cover)
    {
        var k = Math.Min(1, (double)Side / Math.Max(cover.PixelWidth, cover.PixelHeight));
        var small = new FormatConvertedBitmap(new TransformedBitmap(cover, new ScaleTransform(k, k)), PixelFormats.Bgra32, null, 0);
        int w = small.PixelWidth, h = small.PixelHeight;
        var px = new byte[w * h * 4];
        small.CopyPixels(px, w * 4, 0);

        var score = new double[Bins];
        var dots = new List<(double Hue, double Sat, double Weight)>();
        for (var i = 0; i < px.Length; i += 4)
        {
            double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), c = max - min;
            if (px[i + 3] < 128 || c < 0.08) continue;   // прозрачное и почти серое (чёрное и белое тоже)
            var hue = 60 * (max == r ? (g - b) / c + 6 : max == g ? (b - r) / c + 2 : (r - g) / c + 4) % 360;
            var sat = c / (1 - Math.Abs(max + min - 1));
            dots.Add((hue, sat, c));
            score[(int)(hue * Bins / 360) % Bins] += c;
        }
        if (dots.Sum(d => d.Weight) < 0.02 * w * h) return (0, 0);

        // соседние оттенки считаем вместе: один цвет часто попадает на границу двух
        double Around(int i) => score[i] + 0.6 * (score[(i + 1) % Bins] + score[(i + Bins - 1) % Bins]);
        var mid = (Enumerable.Range(0, Bins).MaxBy(Around) + 0.5) * 360 / Bins;
        double sum = 0, turn = 0, s = 0;
        foreach (var d in dots)
        {
            var away = (d.Hue - mid + 540) % 360 - 180;   // насколько в сторону, с учётом того, что 359° и 1° рядом
            if (Math.Abs(away) > 1.5 * 360 / Bins) continue;
            sum += d.Weight; turn += away * d.Weight; s += d.Sat * d.Weight;
        }
        return ((mid + turn / sum + 360) % 360, s / sum);
    }

    // Оттенок обложки, но такой светлоты, чтобы кнопки и мелкий текст этого цвета были видны на фоне окон (контраст 4,5 — норма для текста)
    public static Color Readable(double hue, double sat, bool light)
    {
        var gray = sat == 0;
        sat = gray ? 0 : Math.Clamp(sat, 0.4, 0.85);   // бледный цвет делаем заметнее, кислотный — спокойнее
        var back = Luminance(light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x20, 0x20, 0x20));
        for (var l = light ? (gray ? 0.3 : 0.5) : gray ? 0.88 : 0.58; ; l += light ? -0.02 : 0.02)
        {
            var c = FromHsl(hue, sat, l);
            var y = Luminance(c);
            if ((Math.Max(y, back) + 0.05) / (Math.Min(y, back) + 0.05) >= 4.5 || l is < 0.1 or > 0.95) return c;
        }
    }

    // Яркость цвета для глаза (WCAG)
    static double Luminance(Color c)
    {
        static double Part(byte v) { var x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
    }

    static Color FromHsl(double h, double s, double l)
    {
        byte Part(double n)
        {
            var k = (n + h / 30) % 12;
            return (byte)Math.Round(255 * (l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
        }
        return Color.FromRgb(Part(0), Part(8), Part(4));
    }
}
