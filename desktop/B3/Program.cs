using Avalonia;
using Avalonia.Rendering;
using System;
using System.IO;
using System.Threading;
using B3.Data;
using B3.Services;

namespace B3;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 同步初始化資料庫，若失敗則直接終止應用（避免後續功能完全無法使用）
        try
        {
            LoggerService.Log("應用啟動...");
            ExamDbContext.Initialize();
            ExamCatalogDbContext.Initialize();
            SeedTqcProblems();
            LoggerService.Log("資料庫初始化完成");
        }
        catch (Exception ex)
        {
            LoggerService.LogError("數據庫初始化失敗", ex);
            // 資料庫無法初始化時不繼續啟動，避免後續所有功能崩潰
            Console.Error.WriteLine($"[FATAL] 資料庫初始化失敗，應用終止。\n{ex.Message}");
            Environment.Exit(1);
        }

        try
        {
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            LoggerService.LogError("應用啟動失敗", ex);
            throw;
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
#if WINDOWS
            // Prefer Skia GPU renderer on Windows for smoother GPU-accelerated rendering
            .UseSkia()
#endif
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
            // 渲染頻率交給平台 (與螢幕更新率同步)。
            // 不可再強制提高計時器頻率：實測強制 200fps 會讓程式閒置時就佔用約 60% 的 CPU 核心。

    /// <summary>
    /// 啟動時匯入TQC本地題庫
    /// </summary>
    private static void SeedTqcProblems()
    {
        try
        {
            var folder = FindSeedFolder("TQC-problem-list");
            if (string.IsNullOrWhiteSpace(folder))
            {
                LoggerService.LogWarning("找不到TQC-problem-list題庫資料夾，跳過自動匯入。");
                return;
            }

            // 改為同步等待結果（啟動階段本質就是同步的，改用 GetAwaiter().GetResult() 即可）
            using var importer = new ProblemImportService();
            var count = importer.ImportIfEmptyAsync(folder).GetAwaiter().GetResult();
            if (count > 0)
            {
                LoggerService.Log($"已匯入TQC題庫: {count} 題");
            }
        }
        catch (Exception ex)
        {
            LoggerService.LogError("題庫匯入失敗", ex);
        }
    }

    /// <summary>
    /// 尋找相對路徑下的題庫資料夾
    /// </summary>
    /// <summary>由執行路徑往上搜尋題庫資料夾</summary>
    private static string? FindSeedFolder(string folderName)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && current != null; i++)
        {
            var candidate = Path.Combine(current.FullName, folderName);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            current = current.Parent;
        }

        return null;
    }
}