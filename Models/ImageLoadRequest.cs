namespace RssReader.Models;

/// <summary>
/// アイキャッチ画像を安全に読み込むためのリクエスト情報
/// </summary>
public sealed record ImageLoadRequest(string ImageUrl, string SourceFeedUrl, bool HttpsOnly);
