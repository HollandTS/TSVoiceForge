using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TSVoiceForge.Formats;

/// <summary>Minimal TS/RA2 SHP reader: renders one frame with a palette to a Bitmap.</summary>
public static class ShpFile
{
    public static Color[]? LoadPalette(byte[]? data)
    {
        if (data == null || data.Length < 768) return null;
        var pal = new Color[256];
        for (int i = 0; i < 256; i++)
            pal[i] = Color.FromArgb(255, Math.Min(255, data[i * 3] << 2), Math.Min(255, data[i * 3 + 1] << 2), Math.Min(255, data[i * 3 + 2] << 2));
        return pal;
    }

    public static Bitmap? RenderFrame(byte[] shp, Color[] pal, int frame = 0)
    {
        if (shp.Length < 8 || BitConverter.ToUInt16(shp, 0) != 0) return null;
        int w = BitConverter.ToUInt16(shp, 2), h = BitConverter.ToUInt16(shp, 4), count = BitConverter.ToUInt16(shp, 6);
        if (w == 0 || h == 0 || count == 0 || frame >= count || 8 + 24 * count > shp.Length) return null;
        int fh = 8 + 24 * frame;
        int fx = BitConverter.ToUInt16(shp, fh), fy = BitConverter.ToUInt16(shp, fh + 2);
        int fw = BitConverter.ToUInt16(shp, fh + 4), fhgt = BitConverter.ToUInt16(shp, fh + 6);
        uint flags = BitConverter.ToUInt32(shp, fh + 8);
        uint offset = BitConverter.ToUInt32(shp, fh + 20);

        var pix = new byte[w * h];
        if (offset != 0 && fw > 0 && fhgt > 0)
        {
            var fr = new byte[fw * fhgt];
            if ((flags & 2) == 0)
            {
                Array.Copy(shp, offset, fr, 0, Math.Min(fr.Length, shp.Length - offset));
            }
            else
            {
                int p = (int)offset;
                for (int y = 0; y < fhgt && p + 2 <= shp.Length; y++)
                {
                    int len = BitConverter.ToUInt16(shp, p);
                    int lineEnd = p + len, q = p + 2, x = 0;
                    while (q < lineEnd && q < shp.Length && x < fw)
                    {
                        byte v = shp[q];
                        if (v == 0) { if (q + 1 >= shp.Length) break; x += shp[q + 1]; q += 2; }
                        else { fr[y * fw + x++] = v; q++; }
                    }
                    p = lineEnd;
                }
            }
            for (int y = 0; y < fhgt; y++)
                for (int x = 0; x < fw; x++)
                {
                    int dx = fx + x, dy = fy + y;
                    if (dx < w && dy < h) pix[dy * w + dx] = fr[y * fw + x];
                }
        }

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var argb = new int[w * h];
        for (int i = 0; i < argb.Length; i++)
            argb[i] = pix[i] == 0 ? 0 : pal[pix[i]].ToArgb();
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < h; y++)
            Marshal.Copy(argb, y * w, bd.Scan0 + y * bd.Stride, w);
        bmp.UnlockBits(bd);
        return bmp;
    }
}
