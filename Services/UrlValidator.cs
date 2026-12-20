using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace RssReader.Services;

/// <summary>
/// 外部由来のURLやリダイレクト先の安全性を検証するヘルパー
/// </summary>
public static class UrlValidator
{
    /// <summary>
    /// 絶対URIであり、許可されたスキーム (http/https または httpsのみ) かつホスト名が存在するかを判定する
    /// </summary>
    public static bool IsSafeHttpUri([NotNullWhen(true)] Uri? uri, bool httpsOnly = false)
    {
        if (uri is not { IsAbsoluteUri: true })
            return false;

        var isHttps = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = !httpsOnly && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !isHttp)
            return false;

        return !string.IsNullOrWhiteSpace(uri.Host);
    }

    /// <summary>
    /// 文字列を安全な http / https (または https のみ) の絶対URIとしてパースする
    /// </summary>
    public static bool TryCreateSafeHttpUri(string? url, [NotNullWhen(true)] out Uri? uri, bool httpsOnly = false)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) || !IsSafeHttpUri(parsed, httpsOnly))
            return false;

        uri = parsed;
        return true;
    }

    /// <summary>
    /// ホストがループバック・リンクローカル・プライベートIPアドレスかを判定する
    /// (外部フィードからローカル/内部ネットワークへの自動アクセスやリダイレクトを防ぐ用途)
    /// </summary>
    public static bool IsPrivateOrLoopbackHost(Uri uri)
    {
        if (!uri.IsAbsoluteUri)
            return true;

        if (uri.IsLoopback)
            return true;

        var host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host))
            return true;

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out var ip))
            return false;

        return IsPrivateOrLoopbackIp(ip);
    }

    public static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            // 0.0.0.0/8, 10.0.0.0/8, 127.0.0.0/8
            if (bytes[0] is 0 or 10 or 127)
                return true;
            // 100.64.0.0/10 (CGNAT)
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                return true;
            // 169.254.0.0/16 (Link-Local / Cloud Metadata)
            if (bytes[0] == 169 && bytes[1] == 254)
                return true;
            // 172.16.0.0/12
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                return true;
            // 192.168.0.0/16
            if (bytes[0] == 192 && bytes[1] == 168)
                return true;
            // 224.0.0.0/4 (Multicast) and 240.0.0.0/4 (Reserved / Broadcast)
            if (bytes[0] >= 224)
                return true;

            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 外部ソースから取得したリソースURL (画像・リダイレクト先等) へのアクセスを許可できるか判定する。
    /// 元ソースがパブリックな場合、プライベートIPやループバックへの遷移を拒否する。
    /// </summary>
    public static bool IsAllowedTargetFromSource(Uri sourceUri, Uri targetUri, bool httpsOnly = false)
    {
        if (!IsSafeHttpUri(targetUri, httpsOnly))
            return false;

        if (!IsPrivateOrLoopbackHost(sourceUri) && IsPrivateOrLoopbackHost(targetUri))
            return false;

        return true;
    }
}
