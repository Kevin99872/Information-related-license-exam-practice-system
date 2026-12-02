using B3.Models;
using System;
using System.Threading.Tasks;

namespace B3.Services;

/// <summary>
/// 單次問答的簡易介面 - 實際連線交給 AiChatService (依設定串接 Ollama / OpenAI / Claude / 自訂 API)
/// 失敗時回傳錯誤說明文字而不是丟出例外 (舊版呼叫端直接把回傳值顯示在畫面上)
/// 多輪對話請直接使用 AiChatService.ChatAsync
/// </summary>
public sealed class OllamaService : IDisposable
{
    private readonly LocalSettingsService _settingsService = new();

    /// <summary>一般問答</summary>
    public Task<string> AskAsync(string question) =>
        GenerateAsync("使用繁體中文回答。", question);

    /// <summary>程式碼分析</summary>
    public Task<string> AnalyzeCodeAsync(string code, string description) =>
        GenerateAsync("你是程式碼審查助手，請用繁體中文指出問題與改進建議。", $"題目描述:\n{description}\n\n使用者程式碼:\n{code}");

    private async Task<string> GenerateAsync(string system, string prompt)
    {
        try
        {
            AppSettings settings = _settingsService.Load();
            return await AiChatService.ChatAsync(settings, new[] { new ChatTurn("user", prompt) }, system, null, default);
        }
        catch (AiException ex)
        {
            return ex.Message;
        }
        catch (Exception ex)
        {
            return $"AI 呼叫失敗: {ex.Message}";
        }
    }

    public void Dispose()
    {
    }
}
