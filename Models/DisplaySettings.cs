namespace RssReader.Models;

/// <summary>
/// 記事表示に関する設定
/// </summary>
public class DisplaySettings
{
    public const int MinItemThreshold = 1;
    public const int MaxItemThreshold = 10000;
    public const int MinRecentDays = 1;
    public const int MaxRecentDays = 3650;

    /// <summary>
    /// 記事が多いフィードを日付で絞り込むか
    /// </summary>
    public bool LimitByDateEnabled { get; set; } = true;

    /// <summary>
    /// フィードの記事数がこの件数を超えたら日付で絞り込む
    /// </summary>
    public int ItemThreshold { get; set; } = 100;

    /// <summary>
    /// 絞り込み時に表示する期間 (直近の日数)
    /// </summary>
    public int RecentDays { get; set; } = 7;

    /// <summary>
    /// HTTPS接続のみを許可し、平文の http:// による取得・画像読み込み・リンク起動をブロックするか
    /// </summary>
    public bool HttpsOnly { get; set; } = true;

    /// <summary>
    /// 記事カードのアイキャッチ画像を自動的に読み込むか (オフで外部画像サーバーへの自動通信を防止)
    /// </summary>
    public bool LoadImagesEnabled { get; set; } = true;
}
