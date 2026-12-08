#region Using directives
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Store;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
#endregion

public sealed class AiLlmConfig
{
    public string Provider { get; set; } = "deepseek";
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string Model { get; set; } = "deepseek-chat";
    public string EmbeddingModel { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public bool OfflineFallback { get; set; } = true;
}

public sealed class TrajectoryNode
{
    public float X { get; set; }
    public float Y { get; set; }
    public bool Pen { get; set; }
    public bool Diag { get; set; }
}

public sealed class AiWritingPlan
{
    public string PlanId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string TextLabel { get; set; } = "";
    public string SourceMode { get; set; } = "offline";
    public string Summary { get; set; } = "";
    public List<TrajectoryNode> Nodes { get; set; } = new();
    public int StrokeCount { get; set; }
    public int NodeCount => Nodes.Count;
    public int MaxNodes { get; set; } = 1200;
    public int BatchCount { get; set; } = 1;
    public float MinX { get; set; }
    public float MaxX { get; set; }
    public float MinY { get; set; }
    public float MaxY { get; set; }
    public bool IsSafe { get; set; }
    public int EstimatedSeconds { get; set; }
    public string Warning { get; set; } = "";
}

/// <summary>
/// Hybrid Trajectory Planner & OpenAI-Compatible SSE Streaming Client (ADR-0007).
/// Strictly isolated from PLC writes: only plans, validates, and caches PendingPlan in memory.
/// </summary>
public sealed class AiWriterEngine
{
    public const int MaxPlcNodes = 100;
    public const int MaxTotalPlanNodes = 1200;
    private const float SafeMinX = 2.0f;
    private const float SafeMaxX = 78.0f;
    private const float SafeMinY = 2.0f;
    private const float SafeMaxY = 58.0f;

    private readonly string _webRoot;
    private readonly string _configPath;
    private readonly object _lock = new();
    private readonly HttpClient _http;
    private Dictionary<string, List<List<float[]>>> _zhStrokes;
    private AiLlmConfig _config;
    private AiWritingPlan _pendingPlan;
    private ParsedIntent _lastIntent;
    private readonly List<(string role, string content)> _chatHistory = new();
    private readonly List<AiWritingPlan> _jobQueue = new();
    private readonly List<AiWritingPlan> _recentHistory = new();

    public void ClearConversation()
    {
        lock (_lock)
        {
            _chatHistory.Clear();
            _lastIntent = null;
        }
    }

    public object GetQueueAndHistory()
    {
        lock (_lock)
        {
            return new
            {
                queue = _jobQueue.Select(p => new { p.PlanId, p.TextLabel, p.NodeCount, p.StrokeCount, p.BatchCount, p.SourceMode }).ToList(),
                history = _recentHistory.Take(12).Select(p => new { p.PlanId, p.TextLabel, p.NodeCount, p.StrokeCount, p.BatchCount, p.SourceMode }).ToList(),
                pendingPlanId = _pendingPlan?.PlanId ?? ""
            };
        }
    }

    public (bool ok, string message) EnqueuePendingPlan()
    {
        lock (_lock)
        {
            if (_pendingPlan == null || !_pendingPlan.IsSafe)
                return (false, "当前无可用候选轨迹可入队");
            if (_jobQueue.Count >= 20)
                return (false, "任务队列已达上限 (20 项)");
            _jobQueue.Add(_pendingPlan);
            return (true, $"已将「{_pendingPlan.TextLabel}」加入队列 (共 {_jobQueue.Count} 项)");
        }
    }

    public AiWritingPlan LoadPlanById(string planId)
    {
        lock (_lock)
        {
            var found = _jobQueue.FirstOrDefault(p => p.PlanId == planId)
                     ?? _recentHistory.FirstOrDefault(p => p.PlanId == planId);
            if (found != null) _pendingPlan = found;
            return found;
        }
    }

    public AiWritingPlan PopNextQueuedPlan()
    {
        lock (_lock)
        {
            if (_jobQueue.Count == 0) return null;
            var next = _jobQueue[0];
            _jobQueue.RemoveAt(0);
            _pendingPlan = next;
            return next;
        }
    }

    public void ClearQueue()
    {
        lock (_lock) _jobQueue.Clear();
    }

    public AiWritingPlan CompileExternalStrokesPlan(string label, string sourceMode, List<List<float[]>> paperMmStrokes)
    {
        var intent = new ParsedIntent
        {
            Mode = sourceMode,
            Text = string.IsNullOrWhiteSpace(label) ? "自定义矢量" : label.Trim(),
            Layout = "custom",
            Size = "medium"
        };
        var plan = CompileAndValidatePlan($"[{sourceMode}] {intent.Text}", intent, paperMmStrokes ?? new(), sourceMode);
        lock (_lock)
        {
            _pendingPlan = plan;
            RecordHistoryUnlocked(plan);
        }
        return plan;
    }

    private void RecordHistoryUnlocked(AiWritingPlan plan)
    {
        if (plan == null || !plan.IsSafe) return;
        _recentHistory.RemoveAll(p => p.PlanId == plan.PlanId);
        _recentHistory.Insert(0, plan);
        if (_recentHistory.Count > 15) _recentHistory.RemoveRange(15, _recentHistory.Count - 15);
    }

    public AiWriterEngine(string webRoot)
    {
        _webRoot = webRoot;
        _configPath = Path.Combine(webRoot, "llm_config.json");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _config = LoadConfigFromDisk();
        EnsureZhLibraryLoaded();
    }

    public int LoadedChineseCharCount => _zhStrokes?.Count ?? 0;

    public AiWritingPlan GetPendingPlan()
    {
        lock (_lock) return _pendingPlan;
    }

    public void ClearPendingPlan()
    {
        lock (_lock) _pendingPlan = null;
    }

    public AiLlmConfig GetConfigSnapshot()
    {
        lock (_lock)
        {
            return new AiLlmConfig
            {
                Provider = _config.Provider,
                BaseUrl = _config.BaseUrl,
                Model = _config.Model,
                EmbeddingModel = _config.EmbeddingModel,
                ApiKey = _config.ApiKey,
                OfflineFallback = _config.OfflineFallback,
            };
        }
    }

    public object GetMaskedConfigView()
    {
        lock (_lock)
        {
            return new
            {
                provider = _config.Provider,
                baseUrl = _config.BaseUrl,
                model = _config.Model,
                embeddingModel = _config.EmbeddingModel,
                hasApiKey = !string.IsNullOrWhiteSpace(_config.ApiKey),
                apiKeyMasked = MaskKey(_config.ApiKey),
                offlineFallback = _config.OfflineFallback,
                zhCharCount = LoadedChineseCharCount,
            };
        }
    }

    public void UpdateConfig(string jsonBody)
    {
        using var doc = JsonDocument.Parse(jsonBody);
        var root = doc.RootElement;
        lock (_lock)
        {
            if (root.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String)
                _config.Provider = p.GetString() ?? "deepseek";
            if (root.TryGetProperty("baseUrl", out var b) && b.ValueKind == JsonValueKind.String)
                _config.BaseUrl = b.GetString()?.Trim() ?? "";
            if (root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
                _config.Model = m.GetString()?.Trim() ?? "";
            if (root.TryGetProperty("embeddingModel", out var em) && em.ValueKind == JsonValueKind.String)
                _config.EmbeddingModel = em.GetString()?.Trim() ?? "";
            if (root.TryGetProperty("apiKey", out var k) && k.ValueKind == JsonValueKind.String)
            {
                string incoming = k.GetString()?.Trim() ?? "";
                // Preserve existing key if user left masked placeholder unchanged
                if (!incoming.Contains("****") && (incoming.Length > 0 || string.Equals(_config.Provider, "offline", StringComparison.OrdinalIgnoreCase)))
                    _config.ApiKey = incoming;
            }
            if (root.TryGetProperty("offlineFallback", out var fb) &&
                (fb.ValueKind == JsonValueKind.True || fb.ValueKind == JsonValueKind.False))
            {
                _config.OfflineFallback = fb.GetBoolean();
            }
            SaveConfigToDisk(_config);
        }
    }

    public async Task StreamPlanAsync(
        string prompt,
        Func<string, object, Task> sendEventAsync,
        Action<AiWritingPlan> onPlanReady,
        CancellationToken ct)
    {
        prompt = (prompt ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(prompt))
            prompt = "在纸面居中写“科大”";

        AiLlmConfig cfg;
        lock (_lock)
        {
            cfg = new AiLlmConfig
            {
                Provider = _config.Provider,
                BaseUrl = _config.BaseUrl,
                Model = _config.Model,
                ApiKey = _config.ApiKey,
                OfflineFallback = _config.OfflineFallback,
            };
        }

        await sendEventAsync("step", new { id = "parse", title = "意图解析", status = "running", detail = "正在分析自然语言书写意图与版面要求..." });

        string llmFullText = null;
        string sourceMode = "offline";
        bool canTryOnline = !string.Equals(cfg.Provider, "offline", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(cfg.BaseUrl)
            && !string.IsNullOrWhiteSpace(cfg.Model)
            && (!string.IsNullOrWhiteSpace(cfg.ApiKey) || string.Equals(cfg.Provider, "ollama", StringComparison.OrdinalIgnoreCase));

        if (canTryOnline)
        {
            try
            {
                llmFullText = await CallOpenAiCompatibleSseAsync(cfg, prompt, sendEventAsync, ct).ConfigureAwait(false);
                sourceMode = cfg.Provider;
            }
            catch (Exception ex)
            {
                if (!cfg.OfflineFallback)
                {
                    await sendEventAsync("error", new { message = $"LLM 请求失败且未开启离线兜底：{ex.Message}" });
                    return;
                }
                await sendEventAsync("step", new
                {
                    id = "fallback",
                    title = "离线兜底",
                    status = "done",
                    detail = $"云端不可达 ({ex.Message})，已无缝切换本地规则规划引擎"
                });
            }
        }

        // Parse structured intent from LLM JSON block (or fallback local NLP)
        var intent = ParseIntent(prompt, llmFullText);

        if (sourceMode == "offline")
        {
            string offlineNarr = $"已解析指令「{intent.DisplayLabel}」，采用{FormatLayoutCn(intent.Layout)}布局（{FormatSizeCn(intent.Size)}），正在检索本地离线标准笔顺库并生成安全书写路径...";
            // Smooth simulated token streaming for consistent Codex UX
            for (int i = 0; i < offlineNarr.Length; i += 4)
            {
                int len = Math.Min(4, offlineNarr.Length - i);
                await sendEventAsync("delta", new { text = offlineNarr.Substring(i, len) });
                await Task.Delay(18, ct).ConfigureAwait(false);
            }
        }

        await sendEventAsync("step", new
        {
            id = "parse",
            title = "意图解析",
            status = "done",
            detail = $"目标=\"{intent.DisplayLabel}\" · 布局={FormatLayoutCn(intent.Layout)} · 尺寸={FormatSizeCn(intent.Size)}"
        });

        await sendEventAsync("step", new { id = "lookup", title = "笔顺检索", status = "running", detail = "正在匹配离线标准笔顺库与几何折线..." });
        var (rawStrokes, lookupDetail) = BuildRawStrokes(intent);
        await sendEventAsync("step", new { id = "lookup", title = "笔顺检索", status = "done", detail = lookupDetail });

        await sendEventAsync("step", new { id = "clamp", title = "抽稀钳位", status = "running", detail = "执行 Douglas-Peucker 抽稀与纸面安全区钳位..." });
        var plan = CompileAndValidatePlan(prompt, intent, rawStrokes, sourceMode);

        await sendEventAsync("step", new
        {
            id = "clamp",
            title = "抽稀钳位",
            status = "done",
            detail = $"生成 {plan.NodeCount}/{plan.MaxNodes} 节点 · {plan.StrokeCount} 笔 · 范围 X {plan.MinX:F1}~{plan.MaxX:F1}, Y {plan.MinY:F1}~{plan.MaxY:F1} mm"
        });

        lock (_lock)
        {
            _pendingPlan = plan;
            _lastIntent = intent;
            RecordHistoryUnlocked(plan);
            _chatHistory.Add(("user", prompt));
            _chatHistory.Add(("assistant", plan.Summary));
            if (_chatHistory.Count > 12) _chatHistory.RemoveRange(0, _chatHistory.Count - 12);
        }
        onPlanReady?.Invoke(plan);

        await sendEventAsync("plan", plan);
        await sendEventAsync("done", new { ok = true, planId = plan.PlanId });
    }

    private async Task<string> CallOpenAiCompatibleSseAsync(
        AiLlmConfig cfg,
        string userPrompt,
        Func<string, object, Task> sendEventAsync,
        CancellationToken ct)
    {
        string endpoint = cfg.BaseUrl.TrimEnd('/') + "/chat/completions";
        string sysPrompt =
            "你是罗克韦尔 Micro850 三轴写字机的 AI 路径规划助手。工作纸面安全区为 X: 2..78mm (向右), Y: 2..58mm (向下)。" +
            "请先用 1~2 句简洁中文说明你的排版与书写规划思路，然后在末尾必须输出一个 ```json 代码块，格式严格为：\n" +
            "```json\n" +
            "{\"mode\":\"text\",\"text\":\"要写的字\",\"layout\":\"center\",\"size\":\"medium\",\"doodle\":\"none\",\"polylines\":[]}\n" +
            "```\n" +
            "字段规则：mode 可取 text / doodle / mixed；text 仅放需要书写的简短中英文（建议 1~4 个汉字或 1~8 个英数字符，不要把“写”“居中”等指令词放进去）；" +
            "layout 可取 center / center_top / center_bottom / left / right；size 可取 small / medium / large；" +
            "doodle 可取 none / star / heart / arrow / smile / triangle / square / diamond；" +
            "仅当用户要求非常规自定义简笔画时，才在 polylines 中给 0..100 归一化折线数组 [[[x,y],...]]。";

        var msgList = new List<object> { new { role = "system", content = sysPrompt } };
        lock (_lock)
        {
            foreach (var (r, c) in _chatHistory.TakeLast(10))
                msgList.Add(new { role = r, content = c });
        }
        msgList.Add(new { role = "user", content = userPrompt });

        var reqObj = new
        {
            model = cfg.Model,
            stream = true,
            temperature = 0.2,
            messages = msgList.ToArray()
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Content = new StringContent(JsonSerializer.Serialize(reqObj), Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var sb = new StringBuilder();
        bool inJsonFence = false;
        using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            string line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string payload = line.Substring(5).Trim();
            if (payload == "[DONE]") break;
            if (string.IsNullOrEmpty(payload)) continue;

            try
            {
                using var doc = JsonDocument.Parse(payload);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    continue;
                var delta = choices[0].GetProperty("delta");
                if (delta.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.String)
                {
                    string chunk = contentEl.GetString() ?? "";
                    sb.Append(chunk);
                    // Stream human-readable prose to UI; hide raw trailing ```json block
                    string soFar = sb.ToString();
                    if (!inJsonFence && soFar.Contains("```"))
                    {
                        inJsonFence = true;
                        int cut = chunk.IndexOf("```", StringComparison.Ordinal);
                        if (cut > 0)
                            await sendEventAsync("delta", new { text = chunk.Substring(0, cut) });
                    }
                    else if (!inJsonFence && chunk.Length > 0)
                    {
                        await sendEventAsync("delta", new { text = chunk });
                    }
                }
            }
            catch { /* Ignore partial keepalive chunks */ }
        }

        return sb.ToString();
    }

    private sealed class ParsedIntent
    {
        public string Mode { get; set; } = "text";
        public string Text { get; set; } = "";
        public string Layout { get; set; } = "center";
        public string Size { get; set; } = "medium";
        public string Doodle { get; set; } = "none";
        public List<List<float[]>> CustomPolylines { get; set; } = new();
        public string DisplayLabel => !string.IsNullOrEmpty(Text) ? Text : (Doodle != "none" ? Doodle : "科大");
    }

    private ParsedIntent ParseIntent(string prompt, string llmOutput)
    {
        // 1. Try parsing JSON fence from LLM response first
        if (!string.IsNullOrWhiteSpace(llmOutput))
        {
            var m = Regex.Match(llmOutput, @"```(?:json)?\s*(\{[\s\S]*?\})\s*```", RegexOptions.IgnoreCase);
            string rawJson = m.Success ? m.Groups[1].Value : ExtractLastJsonObject(llmOutput);
            if (!string.IsNullOrWhiteSpace(rawJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(rawJson);
                    var r = doc.RootElement;
                    var pi = new ParsedIntent();
                    if (r.TryGetProperty("mode", out var e1) && e1.ValueKind == JsonValueKind.String) pi.Mode = e1.GetString() ?? "text";
                    if (r.TryGetProperty("text", out var e2) && e2.ValueKind == JsonValueKind.String) pi.Text = (e2.GetString() ?? "").Trim();
                    if (r.TryGetProperty("layout", out var e3) && e3.ValueKind == JsonValueKind.String) pi.Layout = e3.GetString() ?? "center";
                    if (r.TryGetProperty("size", out var e4) && e4.ValueKind == JsonValueKind.String) pi.Size = e4.GetString() ?? "medium";
                    if (r.TryGetProperty("doodle", out var e5) && e5.ValueKind == JsonValueKind.String) pi.Doodle = e5.GetString() ?? "none";
                    if (r.TryGetProperty("polylines", out var e6) && e6.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var strokeEl in e6.EnumerateArray())
                        {
                            if (strokeEl.ValueKind != JsonValueKind.Array) continue;
                            var st = new List<float[]>();
                            foreach (var ptEl in strokeEl.EnumerateArray())
                            {
                                if (ptEl.ValueKind == JsonValueKind.Array && ptEl.GetArrayLength() >= 2)
                                    st.Add(new[] { ptEl[0].GetSingle(), ptEl[1].GetSingle() });
                            }
                            if (st.Count >= 2) pi.CustomPolylines.Add(st);
                        }
                    }
                    if (!string.IsNullOrEmpty(pi.Text) || pi.Doodle != "none" || pi.CustomPolylines.Count > 0)
                        return pi;
                }
                catch { /* Fall back to deterministic rule parser */ }
            }
        }

        // 2. Deterministic offline natural-language parser (supports multi-turn refinement & vertical layout)
        var res = new ParsedIntent();
        bool isRefine = _lastIntent != null && (prompt.Contains("再") || prompt.Contains("改") || prompt.Contains("调") || prompt.Contains("移") || prompt.Contains("放大") || prompt.Contains("缩小") || prompt.Contains("竖排") || prompt.Contains("横排"));
        if (isRefine)
        {
            res.Text = _lastIntent.Text;
            res.Layout = _lastIntent.Layout;
            res.Size = _lastIntent.Size;
            res.Doodle = _lastIntent.Doodle;
        }

        if (prompt.Contains("竖排") || prompt.Contains("竖写") || prompt.Contains("纵向")) res.Layout = "vertical";
        else if (prompt.Contains("偏上") || prompt.Contains("上方") || prompt.Contains("顶部") || prompt.Contains("上移")) res.Layout = "center_top";
        else if (prompt.Contains("偏下") || prompt.Contains("下方") || prompt.Contains("底部") || prompt.Contains("下移")) res.Layout = "center_bottom";
        else if (prompt.Contains("偏左") || prompt.Contains("靠左") || prompt.Contains("左移")) res.Layout = "left";
        else if (prompt.Contains("偏右") || prompt.Contains("靠右") || prompt.Contains("右移")) res.Layout = "right";
        else if (!isRefine) res.Layout = "center";

        if (prompt.Contains("大一点") || prompt.Contains("大字") || prompt.Contains("放大") || prompt.Contains("最大")) res.Size = "large";
        else if (prompt.Contains("小一点") || prompt.Contains("小字") || prompt.Contains("紧凑") || prompt.Contains("缩小")) res.Size = "small";
        else if (!isRefine) res.Size = "medium";

        // Check geometric doodles
        if (prompt.Contains("五角星") || prompt.Contains("星星") || prompt.IndexOf("star", StringComparison.OrdinalIgnoreCase) >= 0) res.Doodle = "star";
        else if (prompt.Contains("爱心") || prompt.Contains("心形") || prompt.IndexOf("heart", StringComparison.OrdinalIgnoreCase) >= 0) res.Doodle = "heart";
        else if (prompt.Contains("箭头") || prompt.IndexOf("arrow", StringComparison.OrdinalIgnoreCase) >= 0) res.Doodle = "arrow";
        else if (prompt.Contains("笑脸") || prompt.IndexOf("smile", StringComparison.OrdinalIgnoreCase) >= 0) res.Doodle = "smile";
        else if (prompt.Contains("三角形") || prompt.Contains("三角")) res.Doodle = "triangle";
        else if (prompt.Contains("正方形") || prompt.Contains("方块")) res.Doodle = "square";
        else if (prompt.Contains("菱形")) res.Doodle = "diamond";

        // Extract quoted content first: “...” / 「...」 / "..." / '...'
        var qm = Regex.Match(prompt, @"[“""'「『]([^”""'」』]{1,12})[”""'」』]");
        if (qm.Success)
        {
            res.Text = qm.Groups[1].Value.Trim();
        }
        else if (res.Doodle == "none" && !isRefine)
        {
            // Strip common command prefixes/modifiers to isolate target text
            string cleaned = Regex.Replace(prompt,
                @"(请|帮我|在纸面|纸面上|居中偏上|居中偏下|居中|偏上|偏下|偏左|偏右|靠左|靠右|大一点|小一点|留出边距|留边距|绘制|写一个|写个|写出|画一个|画个|字大一点|写|画|字体|字|，|,|。|！|\s+)",
                " ").Trim();
            string compact = Regex.Replace(cleaned, @"\s+", " ");
            if (compact.Length > 10) compact = compact.Substring(0, 10);
            res.Text = string.IsNullOrWhiteSpace(compact) ? "科大" : compact;
        }

        res.Mode = (!string.IsNullOrEmpty(res.Text) && res.Doodle != "none") ? "mixed"
                 : (res.Doodle != "none" ? "doodle" : "text");
        return res;
    }

    private (List<List<float[]>> strokes, string detail) BuildRawStrokes(ParsedIntent intent)
    {
        var allStrokes = new List<List<float[]>>();
        var hits = new List<string>();

        // 1. Custom LLM polylines (if any)
        if (intent.CustomPolylines.Count > 0 && string.IsNullOrEmpty(intent.Text) && intent.Doodle == "none")
        {
            foreach (var st in intent.CustomPolylines)
                allStrokes.Add(st);
            return (allStrokes, $"LLM 自定义折线：{allStrokes.Count} 笔");
        }

        // Build list of character/doodle cells in normalized [0..100] x [0..100] boxes
        var cells = new List<List<List<float[]>>>();
        if (!string.IsNullOrEmpty(intent.Text))
        {
            foreach (char ch in intent.Text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    cells.Add(new List<List<float[]>>()); // space gap
                    continue;
                }
                string key = ch.ToString();
                if (_zhStrokes != null && _zhStrokes.TryGetValue(key, out var zh))
                {
                    cells.Add(zh);
                    hits.Add($"{key}({zh.Count}笔)");
                }
                else if (TryGetAsciiStrokes(char.ToUpperInvariant(ch), out var asc))
                {
                    cells.Add(asc);
                    hits.Add($"{char.ToUpperInvariant(ch)}({asc.Count}笔)");
                }
                else
                {
                    // Unknown rare glyph fallback: clean diamond box placeholder
                    cells.Add(BuildDoodleStrokes("diamond"));
                    hits.Add($"{key}(占位)");
                }
            }
        }

        if (intent.Doodle != "none")
        {
            var doodleStrokes = BuildDoodleStrokes(intent.Doodle);
            cells.Add(doodleStrokes);
            hits.Add($"{intent.Doodle}({doodleStrokes.Count}笔)");
        }

        if (cells.Count == 0)
        {
            cells.Add(_zhStrokes != null && _zhStrokes.TryGetValue("中", out var z) ? z : BuildDoodleStrokes("star"));
            hits.Add("中(4笔)");
        }

        // Layout cells horizontally OR vertically (vertical calligraphy) into paper coordinates (mm)
        int n = cells.Count;
        float sizeScale = intent.Size == "large" ? 1.0f : (intent.Size == "small" ? 0.62f : 0.82f);
        bool vertical = string.Equals(intent.Layout, "vertical", StringComparison.OrdinalIgnoreCase);

        if (vertical)
        {
            float maxH = 52.0f * sizeScale;
            float gapRatioV = n > 1 ? 0.14f : 0.0f;
            float cellV = Math.Min(36.0f, maxH / (n + (n - 1) * gapRatioV));
            cellV = Math.Max(7.5f, cellV);
            float gapV = cellV * gapRatioV;
            float totalH = n * cellV + Math.Max(0, n - 1) * gapV;
            float ox = (80.0f - cellV) * 0.5f;
            float sy = (60.0f - totalH) * 0.5f;
            for (int ci = 0; ci < n; ci++)
            {
                float oy = sy + ci * (cellV + gapV);
                foreach (var st in cells[ci])
                {
                    var mapped = new List<float[]>(st.Count);
                    foreach (var pt in st)
                        mapped.Add(new[] { Clamp(ox + (pt[0] / 100.0f) * cellV, SafeMinX, SafeMaxX), Clamp(oy + (pt[1] / 100.0f) * cellV, SafeMinY, SafeMaxY) });
                    if (mapped.Count >= 2) allStrokes.Add(mapped);
                }
            }
        }
        else
        {
            float maxW = 70.0f * sizeScale;
            float maxH = 44.0f * sizeScale;
            float gapRatio = n > 1 ? 0.16f : 0.0f;
            float cellSize = Math.Min(maxH, maxW / (n + (n - 1) * gapRatio));
            cellSize = Math.Max(8.0f, Math.Min(38.0f, cellSize));
            float gap = cellSize * gapRatio;
            float totalW = n * cellSize + Math.Max(0, n - 1) * gap;

            float startX = intent.Layout switch
            {
                "left"  => 6.0f,
                "right" => Math.Max(4.0f, 74.0f - totalW),
                _       => (80.0f - totalW) * 0.5f
            };
            float startY = intent.Layout switch
            {
                "center_top"    => Math.Max(6.0f, (60.0f - cellSize) * 0.30f),
                "center_bottom" => Math.Min(54.0f - cellSize, (60.0f - cellSize) * 0.72f),
                _               => (60.0f - cellSize) * 0.5f
            };

            for (int ci = 0; ci < n; ci++)
            {
                float ox = startX + ci * (cellSize + gap);
                float oy = startY;
                foreach (var st in cells[ci])
                {
                    var mapped = new List<float[]>(st.Count);
                    foreach (var pt in st)
                    {
                        float x = Clamp(ox + (pt[0] / 100.0f) * cellSize, SafeMinX, SafeMaxX);
                        float y = Clamp(oy + (pt[1] / 100.0f) * cellSize, SafeMinY, SafeMaxY);
                        mapped.Add(new[] { x, y });
                    }
                    if (mapped.Count >= 2)
                        allStrokes.Add(mapped);
                }
            }
        }

        string detail = hits.Count > 0
            ? $"离线标准库命中：{string.Join(" + ", hits.Take(6))}{(hits.Count > 6 ? " ..." : "")}"
            : $"几何折线生成：{allStrokes.Count} 笔";
        return (allStrokes, detail);
    }

    private AiWritingPlan CompileAndValidatePlan(
        string prompt,
        ParsedIntent intent,
        List<List<float[]>> strokes,
        string sourceMode)
    {
        // V5.0 Hybrid Dual-Mode: <=100 nodes single-pack atomic; >100 nodes chunked batch queue (up to 1200 nodes)
        int maxWorkNodes = MaxTotalPlanNodes - 1;
        var working = strokes;
        float eps = 0.25f;
        string warning = "";

        while (CountTotalPoints(working) > maxWorkNodes && eps <= 4.5f)
        {
            var next = new List<List<float[]>>(working.Count);
            foreach (var st in working)
                next.Add(DouglasPeucker(st, eps));
            working = next;
            eps += 0.35f;
        }

        var nodes = new List<TrajectoryNode>(Math.Min(MaxTotalPlanNodes, 256));
        int strokesUsed = 0;
        float minX = 999f, maxX = -999f, minY = 999f, maxY = -999f;

        foreach (var st in working)
        {
            if (st.Count < 2) continue;
            if (nodes.Count + 2 > maxWorkNodes)
            {
                warning = $"原始轨迹点数超过 {MaxTotalPlanNodes} 节点上限，已自动裁剪尾部笔画。";
                break;
            }
            strokesUsed++;
            for (int i = 0; i < st.Count; i++)
            {
                if (nodes.Count >= maxWorkNodes) break;
                float x = (float)Math.Round(Clamp(st[i][0], SafeMinX, SafeMaxX), 2);
                float y = (float)Math.Round(Clamp(st[i][1], SafeMinY, SafeMaxY), 2);
                bool pen = i > 0;
                bool diag = false;
                if (pen && nodes.Count > 0)
                {
                    var prev = nodes[nodes.Count - 1];
                    float dx = Math.Abs(x - prev.X);
                    float dy = Math.Abs(y - prev.Y);
                    diag = dx > 0.35f && dy > 0.35f;
                }
                nodes.Add(new TrajectoryNode { X = x, Y = y, Pen = pen, Diag = diag });
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        // Always append final safe pen-up return to (0, 0)
        nodes.Add(new TrajectoryNode { X = 0.0f, Y = 0.0f, Pen = false, Diag = false });

        if (minX > maxX) { minX = 0; maxX = 0; minY = 0; maxY = 0; }
        int batches = SplitIntoSafeBatches(nodes, MaxPlcNodes).Count;
        bool isSafe = nodes.Count >= 2 && nodes.Count <= MaxTotalPlanNodes &&
                      minX >= SafeMinX - 0.1f && maxX <= SafeMaxX + 0.1f &&
                      minY >= SafeMinY - 0.1f && maxY <= SafeMaxY + 0.1f;

        int estSec = Math.Max(4, (int)Math.Round(nodes.Count * 0.28 + strokesUsed * 0.8));
        string modeDesc = batches > 1 ? $"分片续传 {batches} 批" : "单包原子下发";

        return new AiWritingPlan
        {
            PlanId = Guid.NewGuid().ToString("N").Substring(0, 10),
            Prompt = prompt,
            TextLabel = intent.DisplayLabel,
            SourceMode = sourceMode,
            Summary = $"已按标准笔顺生成「{intent.DisplayLabel}」轨迹（{strokesUsed} 笔 / {nodes.Count} 节点 · {modeDesc}），坐标已严格钳位在安全纸面内。确认后点右侧原生按钮下发。",
            Nodes = nodes,
            StrokeCount = strokesUsed,
            MaxNodes = MaxTotalPlanNodes,
            BatchCount = batches,
            MinX = minX,
            MaxX = maxX,
            MinY = minY,
            MaxY = maxY,
            IsSafe = isSafe,
            EstimatedSeconds = estSec,
            Warning = warning,
        };
    }

    public static List<List<TrajectoryNode>> SplitIntoSafeBatches(List<TrajectoryNode> nodes, int maxPerBatch = MaxPlcNodes)
    {
        var result = new List<List<TrajectoryNode>>();
        if (nodes == null || nodes.Count == 0) return result;
        if (nodes.Count <= maxPerBatch)
        {
            result.Add(new List<TrajectoryNode>(nodes));
            return result;
        }

        int start = 0;
        while (start < nodes.Count)
        {
            int remaining = nodes.Count - start;
            if (remaining <= maxPerBatch)
            {
                result.Add(nodes.GetRange(start, remaining));
                break;
            }

            // Prefer splitting right before a pen-up move so batch handoff is always safely lifted
            int cut = start + maxPerBatch;
            int safeCut = -1;
            for (int k = cut; k > start + 2; k--)
            {
                if (!nodes[k].Pen)
                {
                    safeCut = k;
                    break;
                }
            }
            int len = (safeCut > start + 1) ? (safeCut - start) : maxPerBatch;
            result.Add(nodes.GetRange(start, len));
            start += len;
        }
        return result;
    }

    private void EnsureZhLibraryLoaded()
    {
        if (_zhStrokes != null) return;
        _zhStrokes = new Dictionary<string, List<List<float[]>>>();
        string path = Path.Combine(_webRoot, "data", "strokes_zh.json");
        if (!File.Exists(path)) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("chars", out var charsEl)) return;
            foreach (var prop in charsEl.EnumerateObject())
            {
                var strokes = new List<List<float[]>>();
                foreach (var stEl in prop.Value.EnumerateArray())
                {
                    var pts = new List<float[]>();
                    foreach (var ptEl in stEl.EnumerateArray())
                    {
                        pts.Add(new[] { ptEl[0].GetSingle(), ptEl[1].GetSingle() });
                    }
                    if (pts.Count >= 2) strokes.Add(pts);
                }
                if (strokes.Count > 0)
                    _zhStrokes[prop.Name] = strokes;
            }
        }
        catch { /* Keep empty map if corrupted */ }
    }

    private AiLlmConfig LoadConfigFromDisk()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var loaded = JsonSerializer.Deserialize<AiLlmConfig>(File.ReadAllText(_configPath, Encoding.UTF8));
                if (loaded != null)
                {
                    loaded.ApiKey = UnprotectSecret(loaded.ApiKey);
                    return loaded;
                }
            }
        }
        catch { }
        return new AiLlmConfig();
    }

    private void SaveConfigToDisk(AiLlmConfig cfg)
    {
        try
        {
            var copy = new AiLlmConfig
            {
                Provider = cfg.Provider,
                BaseUrl = cfg.BaseUrl,
                Model = cfg.Model,
                EmbeddingModel = cfg.EmbeddingModel,
                ApiKey = ProtectSecret(cfg.ApiKey),
                OfflineFallback = cfg.OfflineFallback
            };
            var json = JsonSerializer.Serialize(copy, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configPath, json, Encoding.UTF8);
        }
        catch { }
    }

    // Windows DPAPI (crypt32.dll) secret encryption with zero external NuGet packages
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static string ProtectSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain) || plain.StartsWith("dpapi:", StringComparison.Ordinal)) return plain ?? "";
        if (!OperatingSystem.IsWindows()) return plain;
        byte[] raw = Encoding.UTF8.GetBytes(plain);
        var inBlob = new DATA_BLOB { cbData = raw.Length, pbData = Marshal.AllocHGlobal(raw.Length) };
        try
        {
            Marshal.Copy(raw, 0, inBlob.pbData, raw.Length);
            if (CryptProtectData(ref inBlob, "OptixV5Key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var outBlob))
            {
                try
                {
                    byte[] enc = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, enc, 0, outBlob.cbData);
                    return "dpapi:" + Convert.ToBase64String(enc);
                }
                finally { LocalFree(outBlob.pbData); }
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
        return plain;
    }

    private static string UnprotectSecret(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith("dpapi:", StringComparison.Ordinal)) return stored ?? "";
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            byte[] enc = Convert.FromBase64String(stored.Substring(6));
            var inBlob = new DATA_BLOB { cbData = enc.Length, pbData = Marshal.AllocHGlobal(enc.Length) };
            try
            {
                Marshal.Copy(enc, 0, inBlob.pbData, enc.Length);
                if (CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var outBlob))
                {
                    try
                    {
                        byte[] dec = new byte[outBlob.cbData];
                        Marshal.Copy(outBlob.pbData, dec, 0, outBlob.cbData);
                        return Encoding.UTF8.GetString(dec);
                    }
                    finally { LocalFree(outBlob.pbData); }
                }
            }
            finally { Marshal.FreeHGlobal(inBlob.pbData); }
        }
        catch { }
        return "";
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        if (key.Length <= 8) return "****";
        return key.Substring(0, 4) + "****" + key.Substring(key.Length - 4);
    }

    private static string ExtractLastJsonObject(string text)
    {
        int end = text.LastIndexOf('}');
        if (end < 0) return null;
        int depth = 0;
        for (int i = end; i >= 0; i--)
        {
            if (text[i] == '}') depth++;
            else if (text[i] == '{')
            {
                depth--;
                if (depth == 0) return text.Substring(i, end - i + 1);
            }
        }
        return null;
    }

    private static int CountTotalPoints(List<List<float[]>> strokes)
    {
        int c = 0;
        foreach (var s in strokes) c += s.Count;
        return c;
    }

    private static List<float[]> DouglasPeucker(List<float[]> pts, float eps)
    {
        if (pts.Count <= 2) return pts;
        float ax = pts[0][0], ay = pts[0][1];
        float bx = pts[pts.Count - 1][0], by = pts[pts.Count - 1][1];
        float dx = bx - ax, dy = by - ay;
        float len = (float)Math.Sqrt(dx * dx + dy * dy);
        float maxD = -1f;
        int maxI = 0;
        for (int i = 1; i < pts.Count - 1; i++)
        {
            float px = pts[i][0], py = pts[i][1];
            float d = len < 1e-5f
                ? (float)Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay))
                : Math.Abs(dy * px - dx * py + bx * ay - by * ax) / len;
            if (d > maxD) { maxD = d; maxI = i; }
        }
        if (maxD > eps)
        {
            var left = DouglasPeucker(pts.GetRange(0, maxI + 1), eps);
            var right = DouglasPeucker(pts.GetRange(maxI, pts.Count - maxI), eps);
            var merged = new List<float[]>(left.Count + right.Count - 1);
            merged.AddRange(left);
            for (int i = 1; i < right.Count; i++) merged.Add(right[i]);
            return merged;
        }
        return new List<float[]> { pts[0], pts[pts.Count - 1] };
    }

    private static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);

    private static string FormatLayoutCn(string l) => l switch
    {
        "center_top" => "居中偏上",
        "center_bottom" => "居中偏下",
        "left" => "靠左对齐",
        "right" => "靠右对齐",
        _ => "纸面居中"
    };

    private static string FormatSizeCn(string s) => s switch
    {
        "large" => "大号",
        "small" => "紧凑小号",
        _ => "标准字号"
    };

    private static List<List<float[]>> BuildDoodleStrokes(string kind)
    {
        List<float[]> P(params float[] coords)
        {
            var list = new List<float[]>(coords.Length / 2);
            for (int i = 0; i + 1 < coords.Length; i += 2)
                list.Add(new[] { coords[i], coords[i + 1] });
            return list;
        }

        return kind switch
        {
            "star" => new List<List<float[]>>
            {
                P(50, 6, 64, 92, 10, 38, 90, 38, 36, 92, 50, 6)
            },
            "heart" => new List<List<float[]>>
            {
                P(50, 30, 34, 14, 14, 24, 14, 46, 50, 88, 86, 46, 86, 24, 66, 14, 50, 30)
            },
            "arrow" => new List<List<float[]>>
            {
                P(12, 50, 88, 50),
                P(62, 24, 88, 50, 62, 76)
            },
            "smile" => new List<List<float[]>>
            {
                P(50, 8, 80, 18, 92, 50, 80, 82, 50, 92, 20, 82, 8, 50, 20, 18, 50, 8),
                P(34, 34, 34, 42),
                P(66, 34, 66, 42),
                P(28, 62, 40, 74, 60, 74, 72, 62)
            },
            "triangle" => new List<List<float[]>> { P(50, 10, 90, 88, 10, 88, 50, 10) },
            "square"   => new List<List<float[]>> { P(14, 14, 86, 14, 86, 86, 14, 86, 14, 14) },
            _          => new List<List<float[]>> { P(50, 10, 90, 50, 50, 90, 10, 50, 50, 10) },
        };
    }

    // Complete crisp single-line polygonal ASCII font (0..100 grid, aligned with Draw_HNUST style)
    private static bool TryGetAsciiStrokes(char c, out List<List<float[]>> strokes)
    {
        List<float[]> P(params float[] v)
        {
            var list = new List<float[]>(v.Length / 2);
            for (int i = 0; i + 1 < v.Length; i += 2) list.Add(new[] { v[i], v[i + 1] });
            return list;
        }
        List<List<float[]>> S(params List<float[]>[] arr) => new List<List<float[]>>(arr);

        strokes = c switch
        {
            'A' => S(P(15, 92, 50, 8, 85, 92), P(28, 62, 72, 62)),
            'B' => S(P(18, 8, 18, 92), P(18, 8, 68, 8, 82, 22, 82, 38, 68, 50, 18, 50), P(68, 50, 84, 62, 84, 80, 68, 92, 18, 92)),
            'C' => S(P(84, 22, 68, 8, 32, 8, 16, 26, 16, 74, 32, 92, 68, 92, 84, 78)),
            'D' => S(P(18, 8, 18, 92), P(18, 8, 62, 8, 84, 28, 84, 72, 62, 92, 18, 92)),
            'E' => S(P(82, 8, 18, 8, 18, 92, 82, 92), P(18, 50, 68, 50)),
            'F' => S(P(82, 8, 18, 8, 18, 92), P(18, 50, 68, 50)),
            'G' => S(P(84, 22, 68, 8, 32, 8, 16, 26, 16, 74, 32, 92, 72, 92, 84, 78, 84, 52, 54, 52)),
            'H' => S(P(18, 8, 18, 92), P(18, 50, 82, 50), P(82, 8, 82, 92)),
            'I' => S(P(30, 8, 70, 8), P(50, 8, 50, 92), P(30, 92, 70, 92)),
            'J' => S(P(28, 8, 78, 8), P(68, 8, 68, 76, 52, 92, 30, 92, 18, 78)),
            'K' => S(P(18, 8, 18, 92), P(82, 8, 18, 54, 84, 92)),
            'L' => S(P(18, 8, 18, 92, 82, 92)),
            'M' => S(P(14, 92, 14, 8, 50, 56, 86, 8, 86, 92)),
            'N' => S(P(18, 92, 18, 8, 82, 92, 82, 8)),
            'O' => S(P(32, 8, 68, 8, 84, 26, 84, 74, 68, 92, 32, 92, 16, 74, 16, 26, 32, 8)),
            'P' => S(P(18, 92, 18, 8, 68, 8, 84, 22, 84, 40, 68, 54, 18, 54)),
            'Q' => S(P(32, 8, 68, 8, 84, 26, 84, 74, 68, 92, 32, 92, 16, 74, 16, 26, 32, 8), P(58, 68, 88, 94)),
            'R' => S(P(18, 92, 18, 8, 68, 8, 84, 22, 84, 40, 68, 54, 18, 54), P(52, 54, 84, 92)),
            'S' => S(P(82, 8, 18, 8, 18, 50, 82, 50, 82, 92, 18, 92)),
            'T' => S(P(14, 8, 86, 8), P(50, 8, 50, 92)),
            'U' => S(P(18, 8, 18, 92, 82, 92, 82, 8)),
            'V' => S(P(14, 8, 50, 92, 86, 8)),
            'W' => S(P(10, 8, 28, 92, 50, 42, 72, 92, 90, 8)),
            'X' => S(P(16, 8, 84, 92), P(84, 8, 16, 92)),
            'Y' => S(P(14, 8, 50, 50, 86, 8), P(50, 50, 50, 92)),
            'Z' => S(P(16, 8, 84, 8, 16, 92, 84, 92)),
            '0' => S(P(30, 8, 70, 8, 82, 24, 82, 76, 70, 92, 30, 92, 18, 76, 18, 24, 30, 8)),
            '1' => S(P(32, 22, 54, 8, 54, 92), P(30, 92, 78, 92)),
            '2' => S(P(18, 24, 34, 8, 68, 8, 82, 24, 82, 42, 18, 92, 84, 92)),
            '3' => S(P(18, 14, 70, 8, 82, 26, 68, 48, 38, 48), P(68, 48, 84, 68, 70, 92, 18, 88)),
            '4' => S(P(68, 92, 68, 8, 16, 64, 86, 64)),
            '5' => S(P(80, 8, 20, 8, 20, 46, 68, 46, 82, 62, 82, 78, 68, 92, 20, 92)),
            '6' => S(P(78, 12, 36, 8, 18, 30, 18, 76, 34, 92, 68, 92, 82, 76, 82, 58, 68, 46, 18, 46)),
            '7' => S(P(16, 8, 84, 8, 42, 92)),
            '8' => S(P(32, 48, 18, 34, 18, 20, 34, 8, 66, 8, 82, 20, 82, 34, 68, 48, 32, 48, 16, 62, 16, 78, 34, 92, 66, 92, 84, 78, 84, 62, 68, 48)),
            '9' => S(P(82, 50, 32, 50, 18, 36, 18, 20, 34, 8, 68, 8, 82, 24, 82, 76, 64, 92, 24, 92)),
            '-' => S(P(22, 50, 78, 50)),
            '+' => S(P(20, 50, 80, 50), P(50, 20, 50, 80)),
            '.' => S(P(46, 84, 54, 84, 54, 92, 46, 92, 46, 84)),
            '!' => S(P(50, 8, 50, 68), P(50, 84, 50, 92)),
            '/' => S(P(22, 92, 78, 8)),
            _   => null
        };
        return strokes != null;
    }
}
