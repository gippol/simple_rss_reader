using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceModel.Syndication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using RssReader.Models;

namespace RssReader.Services;

public partial class RssService
{
    private const int MaxRedirects = 5;
    private const int MaxResponseBytes = 10 * 1024 * 1024; // 10 MB
    private const long MaxXmlCharacters = 10 * 1024 * 1024;
    private const long MaxXmlCharactersFromEntities = 1024;
    private const int MaxHtmlScanLength = 200_000;
    private const int MaxHtmlCleanLength = 100_000;

    private static readonly HttpClient HttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // リダイレクト先を検証するため自動リダイレクトを無効化
            AllowAutoRedirect = false,
            // 全フィード間でCookieが共有・蓄積されるのを防ぐ
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };

        var client = new HttpClient(handler);
        // 一部のRSSサーバーで403を避けるために一般的なUser-Agentを指定
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        client.Timeout = TimeSpan.FromSeconds(15);
        return client;
    }

    /// <summary>
    /// 初期設定のプリセットフィード一覧 (画像付き記事が豊富なフィードを選定)
    /// </summary>
    public static List<FeedChannel> GetDefaultFeeds()
    {
        return new List<FeedChannel>
        {
            new() { Name = "CISA", Url = "https://www.cisa.gov/cybersecurity-advisories/all.xml" },
            new() { Name = "arXiv(AI)", Url = "https://rss.arxiv.org/rss/cs.AI" },
            new() { Name = "Hugging Face Blog", Url = "https://huggingface.co/blog/feed.xml" },
            new() { Name = "Google Research", Url = "https://research.google/blog/rss/" },
        };
    }

    /// <summary>
    /// 指定されたURLのRSS 2.0 / Atomフィードを取得し、FeedItemのリストとして返す
    /// </summary>
    public async Task<List<FeedItem>> FetchFeedAsync(string feedUrl, string? customFeedName = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(feedUrl))
            return new List<FeedItem>();

        if (!UrlValidator.TryCreateSafeHttpUri(feedUrl, out var feedUri))
            throw new ArgumentException("フィードURLは http:// または https:// で始まる有効なURLを指定してください。", nameof(feedUrl));

        try
        {
            var responseBytes = await FetchBytesSafelyAsync(feedUri, cancellationToken);

            // SyndicationFeed (RSS 2.0 / Atom 1.0) でパースする。
            // RSS 1.0 (RDF) などの非対応形式は XmlException となり、呼び出し元で取得失敗として扱われる
            using var stream = new MemoryStream(responseBytes, writable: false);
            using var xmlReader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                MaxCharactersInDocument = MaxXmlCharacters,
                MaxCharactersFromEntities = MaxXmlCharactersFromEntities
            });

            var feed = SyndicationFeed.Load(xmlReader);
            var feedTitle = customFeedName ?? feed.Title?.Text ?? "Feed";
            return ParseSyndicationFeed(feed, feedTitle, feedUrl, feedUri);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error fetching RSS {feedUrl}: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// リダイレクト先の安全性とレスポンスサイズ上限を検証しながらフィード本文を取得する
    /// </summary>
    private static async Task<byte[]> FetchBytesSafelyAsync(Uri initialUri, CancellationToken cancellationToken)
    {
        var currentUri = initialUri;

        for (var redirectCount = 0; redirectCount <= MaxRedirects; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (IsRedirectStatusCode(response.StatusCode))
            {
                if (redirectCount == MaxRedirects)
                    throw new HttpRequestException($"リダイレクト回数が上限 ({MaxRedirects} 回) を超えました。");

                var location = response.Headers.Location
                    ?? throw new HttpRequestException("リダイレクト先の Location ヘッダーが見つかりませんでした。");

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);

                if (!UrlValidator.IsSafeHttpUri(nextUri))
                    throw new InvalidOperationException("許可されていないスキームへのリダイレクトがブロックされました。");

                if (currentUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                    nextUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("HTTPS から HTTP へのダウングレードリダイレクトがブロックされました。");
                }

                if (!UrlValidator.IsAllowedTargetFromSource(initialUri, nextUri))
                    throw new InvalidOperationException("ローカルまたはプライベートネットワークへのリダイレクトがブロックされました。");

                currentUri = nextUri;
                continue;
            }

            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
                throw new InvalidDataException($"フィードのレスポンスサイズが上限 ({MaxResponseBytes / (1024 * 1024)} MB) を超えています。");

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var memoryStream = new MemoryStream();
            var buffer = new byte[16 * 1024];
            var totalRead = 0;

            while (true)
            {
                var bytesRead = await responseStream.ReadAsync(buffer, cancellationToken);
                if (bytesRead == 0)
                    break;

                totalRead += bytesRead;
                if (totalRead > MaxResponseBytes)
                    throw new InvalidDataException($"フィードのレスポンスサイズが上限 ({MaxResponseBytes / (1024 * 1024)} MB) を超えています。");

                memoryStream.Write(buffer, 0, bytesRead);
            }

            return memoryStream.ToArray();
        }

        throw new HttpRequestException($"リダイレクト回数が上限 ({MaxRedirects} 回) を超えました。");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static List<FeedItem> ParseSyndicationFeed(SyndicationFeed feed, string feedTitle, string feedUrl, Uri feedUri)
    {
        var items = new List<FeedItem>();

        foreach (var item in feed.Items)
        {
            var title = item.Title?.Text ?? "(タイトルなし)";
            var rawLink = item.Links.FirstOrDefault(l => l.RelationshipType == "alternate" || string.IsNullOrEmpty(l.RelationshipType))?.Uri
                          ?? item.Links.FirstOrDefault()?.Uri;
            var link = ResolveSafeArticleLink(rawLink, feedUri);

            // 日付がない記事は null (取得時刻で埋めると常に最新扱いになってしまうため)
            DateTimeOffset? publishDate = item.PublishDate != DateTimeOffset.MinValue
                ? item.PublishDate
                : item.LastUpdatedTime != DateTimeOffset.MinValue
                    ? item.LastUpdatedTime
                    : null;

            // 本文 / 概要
            var rawSummary = item.Summary?.Text ?? string.Empty;
            if (string.IsNullOrEmpty(rawSummary) && item.Content is TextSyndicationContent textContent)
            {
                rawSummary = textContent.Text;
            }

            // 画像URLの抽出 (安全な http / https のみ採用)
            var imageUrl = ExtractImageUrl(item, rawSummary, feedUri);

            // HTMLタグを除去したプレーンテキスト概要
            var plainSummary = CleanHtml(rawSummary);

            items.Add(new FeedItem
            {
                Title = WebUtility.HtmlDecode(title).Trim(),
                Link = link,
                PublishDate = publishDate,
                ImageUrl = imageUrl,
                SourceFeedName = feedTitle,
                SourceFeedUrl = feedUrl,
                Summary = plainSummary
            });
        }

        return items;
    }

    /// <summary>
    /// 記事リンクを http / https の絶対URIとして安全に解決する。許可されないスキームは null を返す
    /// </summary>
    private static Uri? ResolveSafeArticleLink(Uri? rawLink, Uri feedUri)
    {
        if (rawLink == null)
            return null;

        Uri resolved;
        if (rawLink.IsAbsoluteUri)
        {
            resolved = rawLink;
        }
        else if (!Uri.TryCreate(feedUri, rawLink, out resolved!))
        {
            return null;
        }

        return UrlValidator.IsSafeHttpUri(resolved) ? resolved : null;
    }

    /// <summary>
    /// 画像URL文字列を検証・解決し、安全な http / https URL のみ返す
    /// </summary>
    private static string? TryResolveSafeImageUrl(string? candidate, Uri feedUri)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        var trimmed = candidate.Trim();
        Uri? resolved;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
        {
            resolved = absolute;
        }
        else if (!Uri.TryCreate(feedUri, trimmed, out resolved))
        {
            return null;
        }

        if (!UrlValidator.IsAllowedTargetFromSource(feedUri, resolved))
            return null;

        return resolved.AbsoluteUri;
    }

    /// <summary>
    /// 記事からアイキャッチ画像URLを抽出する
    /// 優先度:
    /// 1. Enclosure (image/* または 画像拡張子)
    /// 2. MediaRSS (&lt;media:content&gt;, &lt;media:thumbnail&gt;) または hatena:imageurl
    /// 3. 本文・概要・content:encoded 内の &lt;img&gt; タグの src
    /// </summary>
    private static string? ExtractImageUrl(SyndicationItem item, string rawHtml, Uri feedUri)
    {
        // 1. Enclosure リンクから検索 (音声・動画などの添付ファイルは除外)
        foreach (var link in item.Links)
        {
            if (link.RelationshipType == "enclosure")
            {
                var safeUrl = TryResolveSafeImageUrl(link.Uri?.ToString(), feedUri);
                if (safeUrl != null && IsImageResource(link.MediaType, safeUrl))
                {
                    return safeUrl;
                }
            }
        }

        // 2. XML 拡張要素から検索 (media:content, media:thumbnail, hatena:imageurl, enclosure)
        foreach (var extension in item.ElementExtensions)
        {
            try
            {
                var localName = extension.OuterName.ToLowerInvariant();
                if (localName is "thumbnail" or "content" or "imageurl" or "enclosure")
                {
                    var xElem = extension.GetObject<XElement>();
                    var urlAttr = xElem.Attribute("url")?.Value;
                    if (!string.IsNullOrWhiteSpace(urlAttr))
                    {
                        var safeUrl = TryResolveSafeImageUrl(urlAttr, feedUri);
                        if (safeUrl == null)
                            continue;

                        // media:thumbnail は常に画像。media:content / enclosure は medium・type 属性で画像か判定する
                        var medium = xElem.Attribute("medium")?.Value;
                        var isImage = localName == "thumbnail" ||
                                      (medium == null || medium.Equals("image", StringComparison.OrdinalIgnoreCase)) &&
                                      IsImageResource(xElem.Attribute("type")?.Value, safeUrl);
                        if (isImage)
                        {
                            return safeUrl;
                        }
                        continue;
                    }
                    if (localName == "imageurl" && !string.IsNullOrWhiteSpace(xElem.Value))
                    {
                        var safeUrl = TryResolveSafeImageUrl(xElem.Value, feedUri);
                        if (safeUrl != null)
                        {
                            return safeUrl;
                        }
                    }
                }
            }
            catch
            {
                // パース失敗は無視
            }
        }

        // 3. 本文/概要/encoded の HTML 内の <img> タグから順に検索 (巨大な文字列連結を避ける)
        var found = FindImageInHtml(rawHtml, feedUri);
        if (found != null)
            return found;

        foreach (var ext in item.ElementExtensions.Where(e => e.OuterName.Equals("encoded", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var xElem = ext.GetObject<XElement>();
                found = FindImageInHtml(xElem.Value, feedUri);
                if (found != null)
                    return found;
            }
            catch
            {
                // パース失敗は無視
            }
        }

        return null;
    }

    [GeneratedRegex(@"<img\s+[^>]*?src=[""'](?<url>https?://[^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 200)]
    private static partial Regex ImgSrcRegex();

    [GeneratedRegex(@"<(script|style)\b[^>]*>[\s\S]*?</(script|style)>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 200)]
    private static partial Regex ScriptOrStyleRegex();

    [GeneratedRegex(@"<(br|p|div)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 200)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 200)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 200)]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// HTML 内の &lt;img&gt; タグを順に調べ、トラッキング用画像 (tracker / beacon) を除いた最初の安全な画像URLを返す
    /// </summary>
    private static string? FindImageInHtml(string? html, Uri feedUri)
    {
        if (string.IsNullOrWhiteSpace(html))
            return null;

        var scanTarget = html.Length > MaxHtmlScanLength ? html[..MaxHtmlScanLength] : html;

        try
        {
            foreach (Match match in ImgSrcRegex().Matches(scanTarget))
            {
                var candidate = match.Groups["url"].Value;
                if (candidate.Contains("tracker", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Contains("beacon", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var safeUrl = TryResolveSafeImageUrl(candidate, feedUri);
                if (safeUrl != null)
                {
                    return safeUrl;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // 異常なHTMLによるタイムアウト時は画像なしとして扱う
        }

        return null;
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".svg"
    };

    /// <summary>
    /// 添付ファイルが画像かどうかを判定する。
    /// MIMEタイプがあれば image/* かで判定し、なければ拡張子で判定する
    /// (拡張子のないURLは CDN の画像であることが多いため画像とみなす)
    /// </summary>
    private static bool IsImageResource(string? mediaType, string url)
    {
        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            return mediaType.Trim().StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        }

        if (!UrlValidator.TryCreateSafeHttpUri(url, out var uri))
            return false;

        var extension = Path.GetExtension(uri.AbsolutePath);
        return string.IsNullOrEmpty(extension) || ImageExtensions.Contains(extension);
    }

    /// <summary>
    /// HTML文字列からタグを除去し、整形されたプレーンテキストを返す
    /// </summary>
    private static string CleanHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;

        var input = html.Length > MaxHtmlCleanLength ? html[..MaxHtmlCleanLength] : html;

        string text;
        try
        {
            // script / style ブロックは中身ごと除去
            text = ScriptOrStyleRegex().Replace(input, " ");
            // 改行タグを空白に置換
            text = BlockTagRegex().Replace(text, " ");
            // すべてのHTMLタグを除去
            text = HtmlTagRegex().Replace(text, string.Empty);
            // HTMLエンティティのデコード
            text = WebUtility.HtmlDecode(text);
            // 連続する空白や改行を圧縮
            text = WhitespaceRegex().Replace(text, " ").Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            text = string.Empty;
        }

        if (text.Length > 220)
        {
            text = text[..220] + "...";
        }

        return text;
    }
}
