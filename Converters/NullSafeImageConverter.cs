using System;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;
using RssReader.Services;

namespace RssReader.Converters;

/// <summary>
/// URL文字列を安全にBitmapImageへ変換するコンバーター。
/// nullや空文字、http/https以外の不正なURLの場合はnullを返し、危険なスキーム起動や例外を防ぎます。
/// </summary>
public class NullSafeImageConverter : IValueConverter
{
    /// <summary>
    /// 異常に大きな画像によるメモリ消費を抑えるための最大デコード幅
    /// </summary>
    private const int MaxDecodePixelWidth = 640;

    public object? Convert(object? value, Type targetType, object? parameter, string language)
    {
        if (value is string url && UrlValidator.TryCreateSafeHttpUri(url, out var uri))
        {
            try
            {
                return new BitmapImage(uri)
                {
                    DecodePixelWidth = MaxDecodePixelWidth
                };
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, string language)
    {
        throw new NotImplementedException();
    }
}
