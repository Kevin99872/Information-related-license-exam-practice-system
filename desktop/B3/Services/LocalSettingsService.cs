using B3.Models;
using System;
using System.IO;
using System.Text.Json;

namespace B3.Services;

/// <summary>
/// 本機設定儲存服務
/// </summary>
public class LocalSettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "B3ExamSystem",
        "settings.json"
    );

    /// <summary>讀取本機設定</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json);
            return settings ?? new AppSettings();
        }
        catch (Exception ex)
        {
            // 記錄錯誤而非吞掉：當設定檔案損壞時，開發者/使用者可從日誌得知
            LoggerService.LogError("載入設定檔案失敗，已恢復預設值", ex);
            return new AppSettings();
        }
    }

    /// <summary>儲存本機設定</summary>
    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(SettingsPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        if (!Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(SettingsPath, json);
    }
}