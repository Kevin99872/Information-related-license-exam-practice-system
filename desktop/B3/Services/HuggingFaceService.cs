using B3.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace B3.Services;

/// <summary>Hugging Face 上的 GGUF 模型</summary>
public sealed record HfModel(string Id, long Downloads, int Likes, DateTime? Created)
{
    /// <summary>作者 / 組織</summary>
    public string Author => Id.Contains('/') ? Id[..Id.IndexOf('/')] : string.Empty;

    /// <summary>不含作者的模型名稱</summary>
    public string Name => Id.Contains('/') ? Id[(Id.IndexOf('/') + 1)..] : Id;
}

/// <summary>模型的一種量化版本 (例如 Q4_K_M)，Ollama 以 hf.co/{repo}:{Label} 拉取</summary>
public sealed record HfQuant(string Label, long SizeBytes, int FileCount);

/// <summary>
/// Hugging Face 模型查詢 - 使用官方公開的 JSON API (不需要登入)，只查詢 GGUF 格式的文字生成模型
/// 比解析網頁 HTML 穩定：網頁改版不會讓搜尋失效
/// 連結: LocalLlmViewModel
/// </summary>
public static class HuggingFaceService
{
    private const string BaseUrl = "https://huggingface.co/api/models";

    private static readonly HttpClient Http = CreateClient();

    /// <summary>量化標記：q4_k_m、iq3_xxs、q8_0、f16、bf16 ...</summary>
    private static readonly Regex QuantPattern = new(@"^(?:i?q\d(?:_[a-z0-9]+)*|bf16|f16|f32)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>分片檔後綴：-00001-of-00003</summary>
    private static readonly Regex ShardSuffix = new(@"-\d{5}-of-\d{5}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("B3ExamSystem/1.2");
        return client;
    }

    /// <summary>
    /// 搜尋 GGUF 文字生成模型，依下載數排序。query 為空時回傳最熱門的模型
    /// </summary>
    public static async Task<List<HfModel>> SearchAsync(string? query, int limit, CancellationToken ct)
    {
        var url = $"{BaseUrl}?filter=gguf&pipeline_tag=text-generation&sort=downloads&direction=-1&limit={Math.Clamp(limit, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(query))
        {
            url += "&search=" + Uri.EscapeDataString(query.Trim());
        }

        var json = await GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        var result = new List<HfModel>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("private", out var priv) && priv.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var downloads = item.TryGetProperty("downloads", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;
            var likes = item.TryGetProperty("likes", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : 0;
            DateTime? created = item.TryGetProperty("createdAt", out var c) && c.ValueKind == JsonValueKind.String
                                && DateTime.TryParse(c.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
                ? dt
                : null;
            result.Add(new HfModel(id, downloads, likes, created));
        }

        return result;
    }

    /// <summary>取得模型倉庫內各量化版本與檔案大小 (需要授權才能下載的模型回傳空清單)</summary>
    public static async Task<List<HfQuant>> GetQuantsAsync(string repoId, CancellationToken ct)
    {
        var json = await GetStringAsync($"{BaseUrl}/{repoId}?blobs=true", ct);
        using var doc = JsonDocument.Parse(json);

        if (doc.RootElement.TryGetProperty("gated", out var gated) && gated.ValueKind is JsonValueKind.String or JsonValueKind.True)
        {
            return new List<HfQuant>();
        }

        var files = new List<(string Path, long Size)>();
        if (doc.RootElement.TryGetProperty("siblings", out var siblings))
        {
            foreach (var s in siblings.EnumerateArray())
            {
                var name = s.TryGetProperty("rfilename", out var n) ? n.GetString() : null;
                var size = s.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : 0;
                if (name != null)
                {
                    files.Add((name, size));
                }
            }
        }

        return ParseQuants(files);
    }

    /// <summary>從檔案清單歸納量化版本：分片檔合併大小，忽略 mmproj (視覺投影) 與 imatrix 檔</summary>
    public static List<HfQuant> ParseQuants(IEnumerable<(string Path, long Size)> files)
    {
        var groups = new Dictionary<string, (long Size, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, size) in files)
        {
            if (!path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lower = path.ToLowerInvariant();
            if (lower.Contains("mmproj") || lower.Contains("imatrix"))
            {
                continue;
            }

            var label = FindQuantLabel(path);
            if (label == null)
            {
                continue;
            }

            groups.TryGetValue(label, out var current);
            groups[label] = (current.Size + size, current.Count + 1);
        }

        return groups
            .Select(g => new HfQuant(g.Key.ToUpperInvariant(), g.Value.Size, g.Value.Count))
            .OrderBy(q => q.SizeBytes)
            .ToList();
    }

    /// <summary>
    /// 由檔案路徑判斷量化標記：先看檔名結尾 (...-Q4_K_M.gguf)，再看資料夾名稱 (Q4_K_M/model-00001-of-00002.gguf)
    /// </summary>
    private static string? FindQuantLabel(string path)
    {
        var segments = path.Split('/');
        var fileName = segments[^1][..^".gguf".Length];
        fileName = ShardSuffix.Replace(fileName, string.Empty);

        // 檔名以 - 或 . 分隔，量化標記 (含底線) 在最後一段：...-q4_k_m、model.Q4_K_M
        var last = fileName.Split('-', '.')[^1];
        if (QuantPattern.IsMatch(last))
        {
            return last;
        }

        // 檔名結尾不是量化標記 (例如 model.Q4_K_M.gguf 已被 '.' 切開，或標記在資料夾)
        foreach (var segment in segments[..^1].Reverse())
        {
            if (QuantPattern.IsMatch(segment))
            {
                return segment;
            }
        }

        return null;
    }

    private static async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await Http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new AiException(string.Format(LocalizationService.T("HfHttpErrorFmt"), (int)response.StatusCode));
            }

            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new AiException(string.Format(LocalizationService.T("HfConnectFailedFmt"), ex.InnerException?.Message ?? ex.Message), ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiException(LocalizationService.T("AiTimeout"));
        }
    }
}
