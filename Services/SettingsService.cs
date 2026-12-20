using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RssReader.Models;

namespace RssReader.Services;

/// <summary>
/// 表示設定を JSON ファイルとして保存・読み込みするサービス
/// </summary>
public class SettingsService
{
    private const long MaxSettingsFileBytes = 1 * 1024 * 1024; // 1 MB
    private readonly string _filePath;

    public SettingsService()
    {
        // パッケージアプリの場合、LocalApplicationData はパッケージ専用フォルダへリダイレクトされる
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RssReader");
        _filePath = Path.Combine(folder, "settings.json");
    }

    /// <summary>
    /// 保存済みの設定を読み込む。未保存または読み込み失敗時は初期値を返す
    /// </summary>
    public DisplaySettings Load()
    {
        if (!File.Exists(_filePath))
            return new DisplaySettings();

        try
        {
            var fileInfo = new FileInfo(_filePath);
            if (fileInfo.Length > MaxSettingsFileBytes)
                throw new InvalidDataException($"設定ファイルのサイズが上限 ({MaxSettingsFileBytes / (1024 * 1024)} MB) を超えています。");

            var json = File.ReadAllText(_filePath);
            var settings = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.DisplaySettings)
                           ?? new DisplaySettings();

            // 手で編集されたなどで範囲外の値になっていたら安全範囲に補正する
            settings.ItemThreshold = Math.Clamp(settings.ItemThreshold, DisplaySettings.MinItemThreshold, DisplaySettings.MaxItemThreshold);
            settings.RecentDays = Math.Clamp(settings.RecentDays, DisplaySettings.MinRecentDays, DisplaySettings.MaxRecentDays);
            return settings;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load settings: {ex.Message}");
            return new DisplaySettings();
        }
    }

    /// <summary>
    /// 設定を保存する
    /// </summary>
    public void Save(DisplaySettings settings)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(settings, SettingsJsonContext.Default.DisplaySettings);

            // 書き込み途中で落ちてもファイルが壊れないよう、一意な一時ファイル経由で置き換える
            tempPath = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
            tempPath = null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save settings: {ex.Message}");
        }
        finally
        {
            if (tempPath != null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}

/// <summary>
/// トリミング対応のための System.Text.Json ソース生成コンテキスト
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DisplaySettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
