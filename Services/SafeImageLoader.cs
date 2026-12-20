using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using RssReader.Models;
using Windows.Storage.Streams;

namespace RssReader.Services;

/// <summary>
/// SafeHttpFetcher を用いてアイキャッチ画像を安全にダウンロードし、BitmapImage へ適用するローダー。
/// WinUI 標準の BitmapImage(Uri) 直接ロードを避けることで、DNSリバインディング対策・
/// リダイレクト検証・Cookie無効化・Content-Type検証・サイズ上限を画像にも適用する。
/// </summary>
public static class SafeImageLoader
{
    private const int MaxImageBytes = 5 * 1024 * 1024; // 5 MB
    private const int MaxDecodePixelWidth = 640;
    private const int MaxConcurrentDownloads = 6;
    private const int MaxCacheEntries = 64;
    private const long MaxCacheTotalBytes = 32 * 1024 * 1024; // 32 MB
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);

    private static readonly SemaphoreSlim DownloadSemaphore = new(MaxConcurrentDownloads);
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, byte[]> ImageCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();
    private static long _cachedTotalBytes;

    /// <summary>
    /// 検証済みの画像リクエストから BitmapImage を生成し、非同期で安全なダウンロードを開始する
    /// </summary>
    public static BitmapImage? CreateBitmapImage(ImageLoadRequest request)
    {
        if (!UrlValidator.TryCreateSafeHttpUri(request.ImageUrl, out var imageUri, request.HttpsOnly))
            return null;

        Uri? sourceUri = null;
        if (!string.IsNullOrWhiteSpace(request.SourceFeedUrl) &&
            UrlValidator.TryCreateSafeHttpUri(request.SourceFeedUrl, out var parsedSource))
        {
            sourceUri = parsedSource;
            if (!UrlValidator.IsAllowedTargetFromSource(sourceUri, imageUri, request.HttpsOnly))
                return null;
        }

        var bitmap = new BitmapImage
        {
            DecodePixelWidth = MaxDecodePixelWidth
        };

        _ = LoadIntoBitmapAsync(bitmap, imageUri, sourceUri, request.HttpsOnly);
        return bitmap;
    }

    private static async Task LoadIntoBitmapAsync(
        BitmapImage bitmap,
        Uri imageUri,
        Uri? sourceUri,
        bool httpsOnly)
    {
        try
        {
            var bytes = await GetImageBytesAsync(imageUri, sourceUri, httpsOnly);
            if (bytes == null || bytes.Length == 0)
                return;

            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SafeImageLoader failed for {imageUri.Host}: {ex.Message}");
        }
    }

    private static async Task<byte[]?> GetImageBytesAsync(Uri imageUri, Uri? sourceUri, bool httpsOnly)
    {
        var cacheKey = $"{(httpsOnly ? "https" : "any")}|{imageUri.AbsoluteUri}";

        lock (CacheLock)
        {
            if (ImageCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        await DownloadSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (CacheLock)
            {
                if (ImageCache.TryGetValue(cacheKey, out var cached))
                    return cached;
            }

            using var cts = new CancellationTokenSource(DownloadTimeout);
            var bytes = await SafeHttpFetcher.FetchBytesAsync(
                imageUri,
                maxResponseBytes: MaxImageBytes,
                httpsOnly: httpsOnly,
                sourceUri: sourceUri,
                contentTypeValidator: IsAllowedImageContentType,
                cancellationToken: cts.Token).ConfigureAwait(false);

            if (bytes.Length == 0)
                return null;

            AddToCache(cacheKey, bytes);
            return bytes;
        }
        finally
        {
            DownloadSemaphore.Release();
        }
    }

    private static void AddToCache(string key, byte[] bytes)
    {
        if (bytes.Length > MaxCacheTotalBytes / 4)
            return;

        lock (CacheLock)
        {
            if (ImageCache.ContainsKey(key))
                return;

            while ((ImageCache.Count >= MaxCacheEntries || _cachedTotalBytes + bytes.Length > MaxCacheTotalBytes) &&
                   CacheOrder.Count > 0)
            {
                var oldestKey = CacheOrder.Dequeue();
                if (ImageCache.Remove(oldestKey, out var removed))
                {
                    _cachedTotalBytes -= removed.Length;
                }
            }

            ImageCache[key] = bytes;
            CacheOrder.Enqueue(key);
            _cachedTotalBytes += bytes.Length;
        }
    }

    private static bool IsAllowedImageContentType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
            return true;

        var trimmed = mediaType.Trim();

        // SVG は BitmapImage 非対応かつ XML ベースのため除外
        if (trimmed.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase))
            return false;

        return trimmed.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase);
    }
}
