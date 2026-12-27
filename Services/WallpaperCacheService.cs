using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Services;

public static class WallpaperCacheService
{

    private const int MemoryCacheCapacity = 2;

    private const int WeakCacheCapacity = 4;

    private const long MaxMemoryCacheBytes = 48L * 1024 * 1024;

    private const string PngExtension = ".png";

    private static readonly object CacheGate = new();

    private static readonly List<MemoryEntry> MemoryCache = new(MemoryCacheCapacity + 1);

    private static readonly List<WeakEntry> WeakCache = new(WeakCacheCapacity + 1);

    private static readonly Dictionary<WallpaperPixelSlot, Bitmap> Snapshot = new();

    private static long _generation;

    private static readonly Lazy<string> CacheDirectoryLazy = new(CreateCacheDirectory, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string CacheDirectory => CacheDirectoryLazy.Value;

    public static long Generation
    {
        get { lock (CacheGate) return _generation; }
    }

    public static bool HasSnapshot(WallpaperPixelSlot slot)
    {
        lock (CacheGate) return Snapshot.ContainsKey(slot);
    }

    public static int SnapshotPixelWidth(WallpaperPixelSlot slot)
    {
        lock (CacheGate)
        {
            if (!Snapshot.TryGetValue(slot, out var bitmap)) return 0;
            try { return bitmap.PixelSize.Width; }
            catch { return 0; }
        }
    }

    public static Bitmap? CloneSnapshot(WallpaperPixelSlot slot)
    {
        lock (CacheGate)
        {
            return Snapshot.TryGetValue(slot, out var bitmap) ? CloneBitmap(bitmap) : null;
        }
    }

    public static void ReplaceSnapshot(IReadOnlyDictionary<WallpaperPixelSlot, Bitmap> images)
    {
        lock (CacheGate)
        {

            DisposeSnapshotLocked(keepCurrentScreen: true);
            foreach (var pair in images)
            {
                if (pair.Value is null) continue;
                Snapshot[pair.Key] = pair.Value;
            }

            _generation++;
            ClearProcessedLocked();
        }

        DeleteDiskCache();
    }

    public static void ReplaceCurrentScreenSnapshot(Bitmap image, Bitmap? preview)
    {
        lock (CacheGate)
        {
            foreach (var slot in new[] { WallpaperPixelSlot.CurrentScreen2, WallpaperPixelSlot.CurrentScreen3 })
            {
                if (!Snapshot.TryGetValue(slot, out var old)) continue;
                Snapshot.Remove(slot);
                try { old.Dispose(); } catch { }
            }

            Snapshot[WallpaperPixelSlot.CurrentScreen2] = image;
            if (preview is not null) Snapshot[WallpaperPixelSlot.CurrentScreen3] = preview;

            _generation++;
        }
    }

    public static void PurgeAll()
    {
        try
        {
            lock (CacheGate)
            {
                DisposeSnapshotLocked();
                ClearProcessedLocked();
            }

            DeleteDiskCache();
        }
        catch
        {

        }
    }

    public static Bitmap? TryGetProcessed(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        try
        {
            return TryTakeFromMemory(key) ?? TryTakeFromWeak(key);
        }
        catch
        {
            return null;
        }
    }

    public static Bitmap? StoreProcessed(string key, Bitmap master)
    {
        if (string.IsNullOrEmpty(key) || master is null) return null;
        try
        {
            AddToMemory(key, master);
            return TryGetProcessed(key);
        }
        catch
        {
            return null;
        }
    }

    public static void CleanupCache(int keepCount = 6)
    {
        try
        {
            var directory = CacheDirectory;
            if (Directory.Exists(directory))
            {
                if (keepCount < 0) keepCount = 0;

                var files = new DirectoryInfo(directory).GetFiles("*" + PngExtension);
                if (files.Length > keepCount)
                {

                    Array.Sort(files, static (left, right) => right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc));
                    for (var i = keepCount; i < files.Length; i++)
                    {
                        try { files[i].Delete(); }
                        catch { }
                    }
                }
            }
        }
        catch
        {

        }
    }

    public static void TrimMemoryCache()
    {
        try
        {
            lock (CacheGate)
            {
                if (MemoryCache.Count == 0) return;

                foreach (var entry in MemoryCache)
                    WeakCache.Add(new WeakEntry(entry.Key, entry.Bitmap));

                MemoryCache.Clear();
                TrimWeakCacheLocked();
            }
        }
        catch
        {

        }
    }

    public static int MemoryCacheEntryCount
    {
        get { lock (CacheGate) return MemoryCache.Count; }
    }

    public static Bitmap? CloneBitmap(Bitmap source)
    {
        try
        {
            var size = source.PixelSize;
            if (size.Width < 1 || size.Height < 1) return null;

            var clone = new WriteableBitmap(size, new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);

            try
            {
                using var frame = clone.Lock();
                source.CopyPixels(frame, AlphaFormat.Premul);
                return clone;
            }
            catch
            {
                clone.Dispose();
                return null;
            }
        }
        catch
        {

            return null;
        }
    }

    private static void DisposeSnapshotLocked(bool keepCurrentScreen = false)
    {

        var keep = new Dictionary<WallpaperPixelSlot, Bitmap>();
        if (keepCurrentScreen)
        {
            foreach (var slot in new[] { WallpaperPixelSlot.CurrentScreen2, WallpaperPixelSlot.CurrentScreen3 })
            {
                if (Snapshot.TryGetValue(slot, out var bitmap)) keep[slot] = bitmap;
            }
        }

        foreach (var (slot, bitmap) in Snapshot)
        {
            if (keep.ContainsKey(slot)) continue;
            try { bitmap.Dispose(); } catch { }
        }

        Snapshot.Clear();
        foreach (var (slot, bitmap) in keep) Snapshot[slot] = bitmap;
    }

    private static void ClearProcessedLocked()
    {
        foreach (var entry in MemoryCache)
        {
            try { entry.Bitmap.Dispose(); } catch { }
        }
        MemoryCache.Clear();
        WeakCache.Clear();
    }

    private static void DeleteDiskCache()
    {
        try
        {
            var directory = CacheDirectory;
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.GetFiles(directory, "*" + PngExtension))
            {
                try { File.Delete(file); }
                catch { }
            }
        }
        catch
        {

        }
    }

    private static void TrimWeakCacheLocked()
    {
        while (WeakCache.Count > WeakCacheCapacity)
            WeakCache.RemoveAt(0);

        for (var i = WeakCache.Count - 1; i >= 0; i--)
        {
            if (!WeakCache[i].Reference.TryGetTarget(out var bitmap) || bitmap is null)
                WeakCache.RemoveAt(i);
        }
    }

    private static Bitmap? TryTakeFromMemory(string cacheKey)
    {
        lock (CacheGate)
        {
            var index = MemoryCache.FindIndex(entry => entry.Key == cacheKey);
            if (index < 0) return null;

            var entry = MemoryCache[index];
            if (index > 0)
            {
                MemoryCache.RemoveAt(index);
                MemoryCache.Insert(0, entry);
            }

            return CloneBitmap(entry.Bitmap);
        }
    }

    private static Bitmap? TryTakeFromWeak(string cacheKey)
    {
        lock (CacheGate)
        {
            for (var i = WeakCache.Count - 1; i >= 0; i--)
            {
                var entry = WeakCache[i];
                if (entry.Key != cacheKey) continue;

                WeakCache.RemoveAt(i);
                if (!entry.Reference.TryGetTarget(out var bitmap) || bitmap is null) continue;

                var clone = CloneBitmap(bitmap);
                if (clone is null) continue;

                AddToMemory(cacheKey, bitmap);
                return clone;
            }

            return null;
        }
    }

    private static void AddToMemory(string cacheKey, Bitmap bitmap)
    {
        lock (CacheGate)
        {
            var index = MemoryCache.FindIndex(entry => entry.Key == cacheKey);
            if (index >= 0)
            {
                var existing = MemoryCache[index];
                MemoryCache.RemoveAt(index);
                if (!ReferenceEquals(existing.Bitmap, bitmap)) existing.Bitmap.Dispose();
            }

            MemoryCache.Insert(0, new MemoryEntry(cacheKey, bitmap));

            var totalBytes = 0L;
            foreach (var entry in MemoryCache) totalBytes += entry.Bytes;

            while (MemoryCache.Count > MemoryCacheCapacity
                   || (totalBytes > MaxMemoryCacheBytes && MemoryCache.Count > 1))
            {
                var last = MemoryCache[MemoryCache.Count - 1];
                MemoryCache.RemoveAt(MemoryCache.Count - 1);
                totalBytes -= last.Bytes;
                last.Bitmap.Dispose();
            }
        }
    }

    private static string CreateCacheDirectory()
    {
        string baseDirectory;
        try
        {
            baseDirectory = Plugin.ConfigFolder
                            ?? Path.Combine(Path.GetTempPath(), "LargeScreenClockRevived");
        }
        catch
        {
            baseDirectory = Path.GetTempPath();
        }

        var directory = Path.Combine(baseDirectory, "cache");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {

        }

        return directory;
    }

    private sealed class MemoryEntry
    {
        public MemoryEntry(string key, Bitmap bitmap)
        {
            Key = key;
            Bitmap = bitmap;
            Bytes = EstimateBytes(bitmap);
        }

        public string Key { get; }

        public Bitmap Bitmap { get; }

        public long Bytes { get; }

        private static long EstimateBytes(Bitmap bitmap)
        {
            try
            {
                var size = bitmap.PixelSize;
                return (long)Math.Max(0, size.Width) * Math.Max(0, size.Height) * 4;
            }
            catch
            {
                return 0;
            }
        }
    }

    private sealed class WeakEntry
    {
        public WeakEntry(string key, Bitmap bitmap)
        {
            Key = key;
            Reference = new WeakReference<Bitmap>(bitmap);
        }

        public string Key { get; }

        public WeakReference<Bitmap> Reference { get; }
    }
}

public enum WallpaperPixelSlot
{

    Image1,

    Image2,

    Image3,

    CurrentScreen2,

    CurrentScreen3,
}
