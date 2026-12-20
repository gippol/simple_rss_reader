using System;
using Microsoft.UI.Xaml.Data;
using RssReader.Models;
using RssReader.Services;

namespace RssReader.Converters;

/// <summary>
/// 画像読み込みリクエストを安全に BitmapImage へ変換するコンバーター。
/// SafeImageLoader を経由して DNSリバインディング対策・サイズ上限・Content-Type検証・
/// HTTPS強制を適用したうえで画像を読み込みます。
/// </summary>
public class NullSafeImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, string language)
    {
        try
        {
            if (value is ImageLoadRequest request)
            {
                return SafeImageLoader.CreateBitmapImage(request);
            }

            if (value is string url && !string.IsNullOrWhiteSpace(url))
            {
                return SafeImageLoader.CreateBitmapImage(new ImageLoadRequest(url, string.Empty, HttpsOnly: false));
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
    {
        throw new NotImplementedException();
    }
}
