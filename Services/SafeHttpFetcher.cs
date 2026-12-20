using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RssReader.Services;

/// <summary>
/// DNS解決後のプライベートIP遮断 (DNSリバインディング対策)・手動リダイレクト検証・
/// Cookie無効化・レスポンスサイズ上限を備えた安全なHTTP取得クライアント
/// </summary>
public static class SafeHttpFetcher
{
    private const int DefaultMaxRedirects = 5;
    private static readonly HttpRequestOptionsKey<bool> AllowPrivateNetworkKey = new("AllowPrivateNetwork");

    private static readonly HttpClient HttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            // リダイレクト先を検証するため自動リダイレクトを無効化
            AllowAutoRedirect = false,
            // フィードや画像サーバー間でCookieが共有・蓄積されるのを防ぐ
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            // DNS解決後のIPアドレスを接続直前に検証してDNSリバインディング/SSRFを防ぐ
            ConnectCallback = ConnectWithIpValidationAsync
        };

        var client = new HttpClient(handler);
        // 一部のRSSサーバーで403を避けるために一般的なUser-Agentを指定
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        client.Timeout = TimeSpan.FromSeconds(15);
        return client;
    }

    private static async ValueTask<Stream> ConnectWithIpValidationAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var allowPrivateNetwork = context.InitialRequestMessage.Options.TryGetValue(AllowPrivateNetworkKey, out var allowed) && allowed;
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var parsedIp))
        {
            addresses = [parsedIp];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }

        if (addresses.Length == 0)
            throw new HttpRequestException($"ホスト '{host}' のIPアドレスを解決できませんでした。");

        // 外部リクエストに対してプライベート/ループバックIPを返すDNS応答は拒否する
        if (!allowPrivateNetwork)
        {
            foreach (var ip in addresses)
            {
                if (UrlValidator.IsPrivateOrLoopbackIp(ip))
                {
                    throw new InvalidOperationException("ローカルまたはプライベートネットワークへの接続がブロックされました。");
                }
            }
        }

        Exception? lastException = null;
        foreach (var ip in addresses)
        {
            // 検証済みIPアドレスへ直接接続することで、再解決によるDNSリバインディング(TOCTOU)を防ぐ
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastException = ex;
                if (cancellationToken.IsCancellationRequested)
                    throw;
            }
        }

        throw lastException ?? new HttpRequestException($"ホスト '{host}' に接続できませんでした。");
    }

    /// <summary>
    /// 指定されたURIから安全にレスポンスボディをバイト配列として取得する
    /// </summary>
    public static async Task<byte[]> FetchBytesAsync(
        Uri initialUri,
        int maxResponseBytes,
        bool httpsOnly,
        Uri? sourceUri = null,
        Func<string?, bool>? contentTypeValidator = null,
        int maxRedirects = DefaultMaxRedirects,
        CancellationToken cancellationToken = default)
    {
        var effectiveSource = sourceUri ?? initialUri;

        if (!UrlValidator.IsAllowedTargetFromSource(effectiveSource, initialUri, httpsOnly))
        {
            throw new InvalidOperationException(httpsOnly
                ? "HTTPS接続のみ許可されているため、リクエストがブロックされました。"
                : "許可されていないURLへのリクエストがブロックされました。");
        }

        // 元ソース自体が明示的にローカル/プライベートホストの場合のみプライベート接続を許可
        var allowPrivateNetwork = UrlValidator.IsPrivateOrLoopbackHost(effectiveSource);
        var currentUri = initialUri;

        for (var redirectCount = 0; redirectCount <= maxRedirects; redirectCount++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Options.Set(AllowPrivateNetworkKey, allowPrivateNetwork);

            using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (IsRedirectStatusCode(response.StatusCode))
            {
                if (redirectCount == maxRedirects)
                    throw new HttpRequestException($"リダイレクト回数が上限 ({maxRedirects} 回) を超えました。");

                var location = response.Headers.Location
                    ?? throw new HttpRequestException("リダイレクト先の Location ヘッダーが見つかりませんでした。");

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);

                if (!UrlValidator.IsSafeHttpUri(nextUri, httpsOnly))
                    throw new InvalidOperationException("許可されていないスキームへのリダイレクトがブロックされました。");

                if (currentUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                    nextUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("HTTPS から HTTP へのダウングレードリダイレクトがブロックされました。");
                }

                if (!UrlValidator.IsAllowedTargetFromSource(effectiveSource, nextUri, httpsOnly))
                    throw new InvalidOperationException("ローカルまたはプライベートネットワークへのリダイレクトがブロックされました。");

                currentUri = nextUri;
                continue;
            }

            response.EnsureSuccessStatusCode();

            if (contentTypeValidator != null)
            {
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!contentTypeValidator(mediaType))
                {
                    throw new InvalidDataException($"許可されていない Content-Type ({mediaType ?? "不明"}) です。");
                }
            }

            if (response.Content.Headers.ContentLength is > 0 && response.Content.Headers.ContentLength > maxResponseBytes)
                throw new InvalidDataException($"レスポンスサイズが上限 ({FormatMegabytes(maxResponseBytes)}) を超えています。");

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
                if (totalRead > maxResponseBytes)
                    throw new InvalidDataException($"レスポンスサイズが上限 ({FormatMegabytes(maxResponseBytes)}) を超えています。");

                memoryStream.Write(buffer, 0, bytesRead);
            }

            return memoryStream.ToArray();
        }

        throw new HttpRequestException($"リダイレクト回数が上限 ({maxRedirects} 回) を超えました。");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static string FormatMegabytes(int bytes) => $"{bytes / (1024.0 * 1024.0):0.#} MB";
}
