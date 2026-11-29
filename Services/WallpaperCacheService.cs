using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LargeScreenClockRevived.Services;

/// <summary>
/// 壁纸这一路的位图缓存（1.4.10 第 11 条）。
///
/// 和 1.4.0.0 的区别：以前这里只缓存「解码 + 模糊」的成品图，壁纸的取图/降采样逻辑散在
/// <c>BackgroundLayer</c> 里，改模糊半径就要重新解码壁纸。现在「获取」只做一次（见
/// <see cref="WallpaperService"/>），本类负责把获取结果按 **槽位** 存住：
///
/// - <see cref="WallpaperPixelSlot.Image1"/>：原分辨率（受像素预算约束）的壁纸，a2 分支的最终使用图；
/// - <see cref="WallpaperPixelSlot.Image2"/>：a1 分支降采样到 1.5K 后的最终使用图；
/// - <see cref="WallpaperPixelSlot.Image3"/>：基于最终使用图的 20% 预览图（设置页用）；
/// - <see cref="WallpaperPixelSlot.CurrentScreen2/3"/>：「当前画面」档在获取时截屏得到的固定图与预览。
///
/// 槽位里存的是**主副本，永不交给调用方**：对外一律给克隆（<see cref="CloneSnapshot"/>），
/// 这样 <see cref="PurgeAll"/> 在主副本上 Dispose 时，调用方手里正在显示的克隆仍然有效。
/// 模糊成品也走内存 LRU，键里带 generation，换一次壁纸旧结果不会再被命中。
///
/// <see cref="PurgeAll"/> 只清「壁纸」这一路（内存槽位 + 模糊成品 + cache 目录里的 PNG），
/// 自定义图片与纯色背景本来就不进这里，不会被误伤。
/// </summary>
public static class WallpaperCacheService
{
    /// <summary>模糊成品的内存缓存条数：当前大屏图 + 预览图 + 换半径时的过渡条目。</summary>
    private const int MemoryCacheCapacity = 4;

    /// <summary>弱引用层条数上限：被 GC 收掉之前最多留这么多「可复活」的成品。</summary>
    private const int WeakCacheCapacity = 4;

    /// <summary>内存缓存总字节硬上限。模糊成品通常是 1.5K~屏幕宽，几十 MB 就该停了。</summary>
    private const long MaxMemoryCacheBytes = 96L * 1024 * 1024;

    private const string PngExtension = ".png";

    /// <summary>保护所有缓存：内存成品、弱引用层、槽位主副本。</summary>
    private static readonly object CacheGate = new();

    /// <summary>按 LRU 排列：索引 0 最新，末尾最旧。容量固定很小，用 List 比 LinkedList 更省事。</summary>
    private static readonly List<MemoryEntry> MemoryCache = new(MemoryCacheCapacity + 1);

    /// <summary>被 <see cref="TrimMemoryCache"/> 降级过的成品，GC 没收掉之前还能复活。</summary>
    private static readonly List<WeakEntry> WeakCache = new(WeakCacheCapacity + 1);

    /// <summary>当前这次「获取」产出的壁纸图像（主副本）。</summary>
    private static readonly Dictionary<WallpaperPixelSlot, Bitmap> Snapshot = new();

    /// <summary>获取代数：每次 <see cref="ReplaceSnapshot"/> +1，模糊成品的缓存键靠它区分新旧壁纸。</summary>
    private static long _generation;

    private static readonly Lazy<string> CacheDirectoryLazy = new(CreateCacheDirectory, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>磁盘缓存目录（<c>Plugin.ConfigFolder/cache</c>），首次访问时创建。</summary>
    public static string CacheDirectory => CacheDirectoryLazy.Value;

    /// <summary>当前获取代数（只增不减）。</summary>
    public static long Generation
    {
        get { lock (CacheGate) return _generation; }
    }

    /// <summary>当前是否存有某个槽位的图像（判断 a1/a2 分支、静态图是否就绪都用它）。</summary>
    public static bool HasSnapshot(WallpaperPixelSlot slot)
    {
        lock (CacheGate) return Snapshot.ContainsKey(slot);
    }

    /// <summary>某个槽位图像的像素宽度；没有这个槽位返回 0。</summary>
    public static int SnapshotPixelWidth(WallpaperPixelSlot slot)
    {
        lock (CacheGate)
        {
            if (!Snapshot.TryGetValue(slot, out var bitmap)) return 0;
            try { return bitmap.PixelSize.Width; }
            catch { return 0; }
        }
    }

    /// <summary>
    /// 克隆一份槽位图像给调用方（调用方负责释放）。返回 null 表示这次获取没有该图/主副本已失效。
    /// 克隆在锁内做：否则刚拿到主副本、它就被下一次获取换掉并 Dispose，会踩到已释放的位图。
    /// </summary>
    public static Bitmap? CloneSnapshot(WallpaperPixelSlot slot)
    {
        lock (CacheGate)
        {
            return Snapshot.TryGetValue(slot, out var bitmap) ? CloneBitmap(bitmap) : null;
        }
    }

    /// <summary>
    /// 用新一次「获取」的结果整体替换槽位，并在同一把锁里清掉上一次的模糊成品与磁盘缓存。
    ///
    /// 调用顺序由 <see cref="WallpaperService"/> 保证：新图已经全部烘好才进来，替换是原子的；
    /// 这里先把旧主副本 Dispose，再装新图——旧图只可能有克隆在别人手里，克隆是独立内存，安全。
    /// </summary>
    public static void ReplaceSnapshot(IReadOnlyDictionary<WallpaperPixelSlot, Bitmap> images)
    {
        lock (CacheGate)
        {
            // 只换「壁纸」这一路的槽位：CurrentScreen2/3 是「当前画面」档的截图，与壁纸获取无关。
            // 整体清空会让用户切一次壁纸档、点一次「重新获取」，当前画面的底图就凭空消失。
            DisposeSnapshotLocked(keepCurrentScreen: true);
            foreach (var pair in images)
            {
                if (pair.Value is null) continue;
                Snapshot[pair.Key] = pair.Value;
            }

            _generation++;
            ClearProcessedLocked();
        }

        // 删盘是慢 IO：放到锁外，别让 UI 线程的取图/克隆一起等后台删目录。
        DeleteDiskCache();
    }

    /// <summary>
    /// 只替换「当前画面」这一路的槽位（其它槽位原样保留）。
    ///
    /// 为什么需要单独一个入口：这一档的图是「点开大屏时截一张」，与壁纸的三种获取时机无关；
    /// 走 <see cref="ReplaceSnapshot"/> 会把壁纸槽位一起清掉，切回壁纸档就得等下一次获取。
    /// </summary>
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

            // 代数 +1：模糊成品按 (代数, 槽位, 半径) 缓存，换图后旧成品自然失效。
            // 这里刻意不清成品缓存、也不删磁盘：清空会连带丢掉壁纸档已经烘好、与本次截图无关的成品；
            // 旧代数的条目已经不可能命中，交给 LRU 淘汰即可。删盘 IO 更不该出现在开屏路径上。
            _generation++;
        }
    }

    /// <summary>清空壁纸这一路的全部缓存：槽位主副本、内存/弱引用成品、磁盘 PNG。失败不抛。</summary>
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
            // 清理是尽力而为：失败最多是多占一点内存/磁盘，不影响背景显示
        }
    }

    /// <summary>取模糊成品（命中返回克隆，调用方释放）；没命中返回 null。</summary>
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

    /// <summary>
    /// 把烘好的成品放进内存缓存（主副本归缓存所有），同时返回一份克隆给调用方；克隆失败返回 null。
    /// </summary>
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

    /// <summary>
    /// 清理磁盘缓存：按最后写入时间只保留最新 <paramref name="keepCount"/> 个 PNG。
    /// 启动时或壁纸切换后调一次即可；<paramref name="keepCount"/> 为 0 表示全删。
    ///
    /// 1.4.10 起本类不再把成品落盘（最终使用图与预览图都从内存槽位重新烘），
    /// 这个入口留着只为清掉旧版本遗留的 PNG。启动时的壁纸获取由
    /// <see cref="WallpaperService.EnsureStartupRefresh"/> 在 Plugin.Initialize 里显式调用，
    /// 不再藏在这里（副作用要写在调用点看得到的地方）。
    /// </summary>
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
                    // 新的在前，从第 keepCount 个开始删
                    Array.Sort(files, static (left, right) => right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc));
                    for (var i = keepCount; i < files.Length; i++)
                    {
                        try { files[i].Delete(); }
                        catch { /* 被占用/刚被删掉：跳过 */ }
                    }
                }
            }
        }
        catch
        {
            // 清理失败不能影响开屏
        }
    }

    /// <summary>
    /// 把内存成品降级成弱引用（不立即 Dispose，交给 GC 决定是否回收）。大屏隐藏时调用。
    /// 槽位主副本不受影响：它只是「这次获取的原始结果」，下一次获取才换掉。
    /// </summary>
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
            // 内存整理是尽力而为
        }
    }

    /// <summary>取当前内存成品条数（诊断用）。</summary>
    public static int MemoryCacheEntryCount
    {
        get { lock (CacheGate) return MemoryCache.Count; }
    }

    /// <summary>克隆一份位图（BGRA8888，保留 alpha）；失败返回 null。</summary>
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
            // 大位图可能因为内存不足失败：宁可退回无缓存，也不要抛
            return null;
        }
    }

    // ===== 槽位/成品字典（全部要求调用方持有 CacheGate）=====

    private static void DisposeSnapshotLocked(bool keepCurrentScreen = false)
    {
        // 先把要保留的「当前画面」槽位摘出来，再统一释放其余主副本。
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

    /// <summary>
    /// 删掉磁盘上旧版本遗留的 PNG。不要求持 <see cref="CacheGate"/>：
    /// 调用方都在锁外调用它，避免几毫秒的目录枚举/删除拖住持锁的取图线程。
    /// </summary>
    private static void DeleteDiskCache()
    {
        try
        {
            var directory = CacheDirectory;
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.GetFiles(directory, "*" + PngExtension))
            {
                try { File.Delete(file); }
                catch { /* 被占用：留到下次清理 */ }
            }
        }
        catch
        {
            // 磁盘只读/目录消失：无所谓，本类已经不用磁盘缓存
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

    /// <summary>从内存缓存取主副本的克隆；命中时把条目提到最前，未命中返回 null。</summary>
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

    /// <summary>弱引用层查找：命中且目标还活着就提升回强引用缓存，再克隆给调用方。</summary>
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

    /// <summary>
    /// 主副本入内存缓存（幂等）。按「条数 + 总字节」双上限逐出最旧的：
    /// 只限条数在高分屏上仍可能吃掉几百 MB，只限字节又可能在长时运行里越滚越多。
    /// </summary>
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

    /// <summary>惰性解析并创建缓存目录；<c>Plugin.ConfigFolder</c> 尚未初始化时退回临时目录。</summary>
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
            // 建不出来就让后续读写各自失败并走兜底
        }

        return directory;
    }

    /// <summary>内存成品条目。Key 唯一，Bitmap 是缓存自己拥有的主副本，永不交给调用方。</summary>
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

    /// <summary>弱引用成品条目：只弱引用主副本。</summary>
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

/// <summary>
/// 获取结果的图像槽位。命名按第 10/11 条的需求：图像 1/2/3 + 当前画面的固定图与预览图。
/// </summary>
public enum WallpaperPixelSlot
{
    /// <summary>图像 1：原分辨率壁纸（受像素预算约束），a2 分支直接拿它当最终使用图。</summary>
    Image1,

    /// <summary>图像 2：a1 分支降采样到 1.5K（短边 1080）后的最终使用图。</summary>
    Image2,

    /// <summary>图像 3：最终使用图的 20%，只给设置页预览用。</summary>
    Image3,

    /// <summary>当前画面：获取时截屏并（按 a1 规则）降采样的固定使用图；模糊在出图时按半径烘。</summary>
    CurrentScreen2,

    /// <summary>当前画面：固定使用图的 20%，只给设置页预览用。</summary>
    CurrentScreen3,
}
