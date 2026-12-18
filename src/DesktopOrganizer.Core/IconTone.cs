using System.Text.Json;

namespace DesktopOrganizer.Core;

public enum IconTone { Red, Orange, Yellow, Green, Blue, Purple, Neutral }

public static class ColorAnalysis
{
    // Input is straight-alpha BGRA, never composited on the desktop wallpaper.
    public static IconTone? Dominant(ReadOnlySpan<byte> pixels,int width,int height,bool shortcut)
    {
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("图标图像不完整。");
        Span<double> scores = stackalloc double[7];
        scores.Clear();
        int side = Math.Min(width,height);
        int corner = side >= 16 ? (int)Math.Ceiling(side * .37) : 0;
        bool shieldLeft = HasShield(pixels,width,height,0,corner);
        bool shieldRight = HasShield(pixels,width,height,width-corner,corner);
        for (int y=0;y<height;y++)
        for (int x=0;x<width;x++)
        {
            int i = (y*width+x)*4;
            int a = pixels[i+3];
            if (a < 48) continue;
            if (y >= height-corner &&
                ((x < corner && (shortcut || shieldLeft)) || (x >= width-corner && shieldRight)))
                continue;
            int b=pixels[i], g=pixels[i+1], r=pixels[i+2];
            int high=Math.Max(r,Math.Max(g,b)), low=Math.Min(r,Math.Min(g,b));
            int chroma=high-low;
            double saturation=chroma/(double)Math.Max(1,high);
            double weight=a/255.0;
            weight *= weight;
            if (high < 44 || chroma < 21 || saturation < .16)
            {
                scores[(int)IconTone.Neutral] += weight*.45;
                continue;
            }
            double h = 60*(high == r ? (g-b)/(double)chroma :
                high == g ? 2+(b-r)/(double)chroma : 4+(r-g)/(double)chroma);
            if (h < 0) h += 360;
            var tone = h switch
            {
                < 16 or >= 334 => IconTone.Red, < 44 => IconTone.Orange, < 70 => IconTone.Yellow,
                < 169 => IconTone.Green, < 252 => IconTone.Blue, _ => IconTone.Purple
            };
            scores[(int)tone] += weight * (.6 + .9*saturation);
        }
        int winner=0;
        for (int i=1;i<scores.Length;i++) if (scores[i]>scores[winner]) winner=i;
        return scores[winner] == 0 ? null : (IconTone)winner;
    }

    // Secondary protection for badges already baked into the base artwork.
    private static bool HasShield(ReadOnlySpan<byte> data,int width,int height,int left,int n)
    {
        if (n==0) return false;
        int gold=0, blue=0;
        for (int y=height-n;y<height;y++)
        for (int x=left;x<left+n;x++)
        {
            int i=(y*width+x)*4;
            if (data[i+3]<128) continue;
            int b=data[i],g=data[i+1],r=data[i+2];
            if (r>185 && g>130 && b<115) gold++;
            if (b>125 && b-r>65 && b-g>24) blue++;
        }
        return gold>n*n*.055 && blue>n*n*.055;
    }
}

// Overrides are independent of unsaved editor drafts and contain no names or images.
public sealed class ColorChoices(string directory)
{
    private readonly string path = Path.Combine(directory,"icon-colors.json");
    public Dictionary<string,IconTone> Load()
    {
        if (!File.Exists(path)) return new();
        var colors = JsonSerializer.Deserialize<Dictionary<string,IconTone>>(File.ReadAllBytes(path));
        if (colors == null || colors.Values.Any(c=>!Enum.IsDefined(c)))
            throw new InvalidDataException("颜色记录不可用。");
        return colors;
    }

    public Dictionary<string,IconTone> Set(string id, IconTone? tone)
    {
        if (string.IsNullOrWhiteSpace(id) || (tone.HasValue && !Enum.IsDefined(tone.Value)))
            throw new ArgumentException("无法识别此图标或颜色。");
        Directory.CreateDirectory(directory);
        using var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var colors=Load();
        if (tone is { } t) colors[id]=t;
        else colors.Remove(id);
        string temp=Path.Combine(directory,$"colors-{Guid.NewGuid():N}.tmp");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(colors);
        using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            file.Write(bytes);
            file.Flush(true);
        }
        if (!bytes.SequenceEqual(File.ReadAllBytes(temp))) throw new IOException("颜色未保存。");
        File.Move(temp,path,true);
        return colors;
    }
}
