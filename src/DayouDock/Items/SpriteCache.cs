using System.Drawing;
using DayouDock.Rendering;

namespace DayouDock.Items;

/// <summary>
/// Pre-rendered icons for one dock item, one sprite every few pixels between the rest size and the
/// largest magnified size. A frame then only has to stretch by a few percent, which costs about a
/// quarter of resampling the 256px master every frame.
/// </summary>
internal sealed class SpriteCache : IDisposable
{
    public const int Step = 4;

    private readonly Dictionary<int, Bitmap> _sprites = new();
    private int _minSize, _maxSize;           // what the pictures were made for

    /// <summary>Consumes <paramref name="master"/>: renders every bucket, then releases the master.</summary>
    public void Build(Bitmap master, int minSize, int maxSize)
    {
        Clear();
        _minSize = minSize;
        _maxSize = maxSize;
        // Halve the master once and resample the small buckets from that. It holds exactly the detail they can show,
        // whereas resampling the 256px image for each of the dozen buckets costs four times as much.
        using Bitmap? half = master.Width >= 4 && master.Height >= 4 ? Imaging.Halve(master) : null;
        // One bucket above the maximum too, so the largest size never has to be stretched up.
        for (int size = Bucket(minSize); size <= maxSize + Step; size += Step)
        {
            if (_sprites.ContainsKey(size)) continue;
            if (size > maxSize && _sprites.Count > 0) break;
            Bitmap source = half is not null && size <= half.Width ? half : master;
            _sprites[size] = Imaging.Scale(source, size, size);
        }
        master.Dispose();
    }

    public bool IsEmpty => _sprites.Count == 0;

    /// <summary>True when the pictures were made for exactly these sizes; false when there are none.</summary>
    public bool SizedFor(int minSize, int maxSize) => _sprites.Count > 0 && _minSize == minSize && _maxSize == maxSize;

    /// <summary>Sprite at or just below <paramref name="size"/>; <paramref name="spriteSize"/> receives its exact width.</summary>
    public Bitmap Get(int size, out int spriteSize)
    {
        spriteSize = Math.Max(Step, Bucket(size));
        if (!_sprites.TryGetValue(spriteSize, out Bitmap? sprite))
        {
            // Asked for something outside the pre-rendered range (settings changed mid-flight): reuse the nearest.
            spriteSize = _sprites.Keys.MinBy(k => Math.Abs(k - size));
            sprite = _sprites[spriteSize];
        }
        return sprite;
    }

    private static int Bucket(int size) => Math.Max(Step, size / Step * Step);

    public void Clear()
    {
        foreach (var bitmap in _sprites.Values) bitmap.Dispose();
        _sprites.Clear();
        _minSize = _maxSize = 0;
    }

    public void Dispose() => Clear();
}
