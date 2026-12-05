using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Seiton.Services;

/// <summary>
/// この PC の中で動く Ollama（http://localhost:11434）を呼ぶ。ファイルの中身は PC の外へ出さない。
/// 使うモデルは <see cref="Model"/>。Ollama が動いていない・モデルが無いときは、理由つきの例外を投げる。
/// </summary>
internal static class OllamaClient
{
    public const string DefaultModel = "qwen2.5:3b";

    /// <summary>使うモデル。設定画面で変えられる（起動時に <c>AppSettings.AiModel</c> から入れる）。</summary>
    public static string Model { get; set; } = DefaultModel;

    private static readonly Uri Endpoint = new("http://localhost:11434");

    // CPU だけで 3B を動かすと 1 件に数十秒かかる。待ちきれずに切らないよう長めにする
    private static readonly HttpClient Http = new() { BaseAddress = Endpoint, Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>Ollama が動いていて、<see cref="Model"/> が入っているか。入っていなければ理由を返す。</summary>
    public static async Task<string?> CheckAsync(CancellationToken token)
    {
        try
        {
            using var response = await Http.GetAsync("/api/tags", token);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var found = doc.RootElement.GetProperty("models").EnumerateArray()
                .Any(m => m.TryGetProperty("name", out var n) && (n.GetString() ?? "").StartsWith(Model, StringComparison.OrdinalIgnoreCase));
            return found ? null : $"モデル {Model} が入っていません（ollama pull {Model}）";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested)
        {
            return "Ollama に接続できません（起動していないようです）";
        }
    }

    /// <summary>プロンプトを渡して答えを返す。温度 0・出力は <paramref name="maxTokens"/> まで。</summary>
    public static async Task<string> GenerateAsync(string prompt, int maxTokens, CancellationToken token)
    {
        var body = JsonSerializer.Serialize(new
        {
            model = Model,
            prompt,
            stream = false,
            options = new { temperature = 0, num_predict = maxTokens, num_ctx = 2048 },
            keep_alive = "10m", // 続けて使うので、しばらくメモリに置く
        });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync("/api/generate", content, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return doc.RootElement.GetProperty("response").GetString() ?? "";
    }
}
