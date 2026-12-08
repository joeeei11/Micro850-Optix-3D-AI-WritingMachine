#region Using directives
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
#endregion

public sealed class RagMediaItem
{
    public string Id { get; set; } = "";
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Caption { get; set; } = "";
    public List<string> Tags { get; set; } = new();
}

public sealed class RagChunk
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public List<string> MediaIds { get; set; } = new();
    public bool IsCustom { get; set; }
}

public sealed class RagHit
{
    public int Rank { get; set; }
    public string Id { get; set; } = "";
    public string Source { get; set; } = "";
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Snippet { get; set; } = "";
    public string Content { get; set; } = "";
    public int ScorePercent { get; set; }
    public double RawScore { get; set; }
    public bool IsCustom { get; set; }
    public List<string> MediaIds { get; set; } = new();
}

public sealed class RagRetrievalResult
{
    public string Query { get; set; } = "";
    public string Method { get; set; } = "BM25 + 中英文分词";
    public long ElapsedMs { get; set; }
    public int TotalIndexedChunks { get; set; }
    public List<RagHit> Hits { get; set; } = new();
    public List<RagMediaItem> Media { get; set; } = new();
    public Dictionary<string, object> LivePlcSnapshot { get; set; }
}

/// <summary>
/// Embedded Lightweight Multimodal Hybrid RAG Engine for Optix 1.4.0.938 (ADR-0008).
/// Zero external vector DB, zero Python sidecar:
///   - Loads offline pre-built rag_index.json + custom hot-uploaded .md/.txt/.csv docs
///   - Okapi BM25 over Chinese unigram/bigram + normalized English/PLC tag tokens + title boost
///   - Multimodal media card recall (engineering diagrams & 3D renders)
///   - Optional OpenAI-compatible Vision input (image_url) & /embeddings RRF rerank
///   - Strictly read-only toward PLC (Live PLC Grounding snapshot injected by caller)
/// </summary>
public sealed class RagKnowledgeEngine
{
    private const double Bm25K1 = 1.5;
    private const double Bm25B = 0.75;
    private const int MaxCustomFileBytes = 512 * 1024;

    private readonly string _webRoot;
    private readonly string _indexPath;
    private readonly string _customDir;
    private readonly object _lock = new();
    private readonly HttpClient _http;

    private readonly List<RagChunk> _chunks = new();
    private readonly Dictionary<string, RagMediaItem> _mediaById = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Dictionary<string, int>> _chunkTermFreqs = new();
    private readonly List<Dictionary<string, int>> _titleTermFreqs = new();
    private readonly List<int> _chunkLengths = new();
    private readonly Dictionary<string, int> _docFreq = new(StringComparer.OrdinalIgnoreCase);
    private double _avgDocLen = 1.0;

    public RagKnowledgeEngine(string webRoot)
    {
        _webRoot = webRoot;
        _indexPath = Path.Combine(webRoot, "data", "rag_index.json");
        _customDir = Path.Combine(webRoot, "data", "custom_docs");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        ReloadAll();
    }

    public int ChunkCount { get { lock (_lock) return _chunks.Count; } }
    public int MediaCount { get { lock (_lock) return _mediaById.Count; } }

    public void ReloadAll()
    {
        lock (_lock)
        {
            _chunks.Clear();
            _mediaById.Clear();

            if (File.Exists(_indexPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_indexPath, Encoding.UTF8));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("media", out var mediaEl) && mediaEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in mediaEl.EnumerateArray())
                        {
                            var item = new RagMediaItem
                            {
                                Id = m.TryGetProperty("id", out var a) ? (a.GetString() ?? "") : "",
                                Url = m.TryGetProperty("url", out var b) ? (b.GetString() ?? "") : "",
                                Title = m.TryGetProperty("title", out var c) ? (c.GetString() ?? "") : "",
                                Caption = m.TryGetProperty("caption", out var d) ? (d.GetString() ?? "") : "",
                            };
                            if (m.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var tg in t.EnumerateArray())
                                    if (tg.ValueKind == JsonValueKind.String) item.Tags.Add(tg.GetString() ?? "");
                            }
                            if (!string.IsNullOrEmpty(item.Id)) _mediaById[item.Id] = item;
                        }
                    }
                    if (root.TryGetProperty("chunks", out var chunksEl) && chunksEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ch in chunksEl.EnumerateArray())
                        {
                            var rc = new RagChunk
                            {
                                Id = ch.TryGetProperty("id", out var a) ? (a.GetString() ?? "") : "",
                                Source = ch.TryGetProperty("source", out var b) ? (b.GetString() ?? "") : "",
                                Category = ch.TryGetProperty("category", out var c) ? (c.GetString() ?? "") : "",
                                Title = ch.TryGetProperty("title", out var d) ? (d.GetString() ?? "") : "",
                                Content = ch.TryGetProperty("content", out var e) ? (e.GetString() ?? "") : "",
                                IsCustom = ch.TryGetProperty("isCustom", out var f) && f.ValueKind == JsonValueKind.True,
                            };
                            if (ch.TryGetProperty("mediaIds", out var mi) && mi.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var mid in mi.EnumerateArray())
                                    if (mid.ValueKind == JsonValueKind.String) rc.MediaIds.Add(mid.GetString() ?? "");
                            }
                            if (!string.IsNullOrEmpty(rc.Content)) _chunks.Add(rc);
                        }
                    }
                }
                catch { }
            }

            // Load persisted custom hot-uploaded docs if any
            if (Directory.Exists(_customDir))
            {
                foreach (var file in Directory.GetFiles(_customDir))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext != ".md" && ext != ".txt" && ext != ".csv") continue;
                    try
                    {
                        string content = File.ReadAllText(file, Encoding.UTF8);
                        AppendCustomChunksUnlocked(Path.GetFileName(file), content);
                    }
                    catch { }
                }
            }

            RebuildBm25StatsUnlocked();
        }
    }

    public object GetKnowledgeInventory()
    {
        lock (_lock)
        {
            var docs = _chunks
                .GroupBy(c => new { c.Source, c.Category, c.IsCustom })
                .Select(g => new
                {
                    source = g.Key.Source,
                    category = g.Key.Category,
                    isCustom = g.Key.IsCustom,
                    chunks = g.Count(),
                })
                .OrderByDescending(x => x.isCustom)
                .ThenBy(x => x.category)
                .ThenBy(x => x.source)
                .ToList();

            return new
            {
                totalChunks = _chunks.Count,
                totalMedia = _mediaById.Count,
                documents = docs,
                media = _mediaById.Values.ToList(),
            };
        }
    }

    public (bool ok, string message, int chunksAdded, int totalChunks) IngestCustomDocument(string fileName, string content)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(content))
            return (false, "文件名与内容不能为空", 0, ChunkCount);

        string safeName = Regex.Replace(Path.GetFileName(fileName).Trim(), @"[^a-zA-Z0-9\u4e00-\u9fa5_\-\.]", "_");
        string ext = Path.GetExtension(safeName).ToLowerInvariant();
        if (ext != ".md" && ext != ".txt" && ext != ".csv")
            safeName += ".txt";

        if (Encoding.UTF8.GetByteCount(content) > MaxCustomFileBytes)
            return (false, "单文档大小不能超过 512 KB", 0, ChunkCount);

        Directory.CreateDirectory(_customDir);
        string destPath = Path.Combine(_customDir, safeName);
        File.WriteAllText(destPath, content, Encoding.UTF8);

        lock (_lock)
        {
            string sourceTag = $"custom/{safeName}";
            _chunks.RemoveAll(c => c.IsCustom && string.Equals(c.Source, sourceTag, StringComparison.OrdinalIgnoreCase));
            int added = AppendCustomChunksUnlocked(safeName, content);
            RebuildBm25StatsUnlocked();
            return (true, $"已实时切块入库：{safeName}（新增 {added} 个知识块）", added, _chunks.Count);
        }
    }

    public (bool ok, string message) DeleteCustomDocument(string sourceOrFileName)
    {
        string safeName = Path.GetFileName((sourceOrFileName ?? "").Replace("custom/", ""));
        if (string.IsNullOrWhiteSpace(safeName)) return (false, "无效文件名");

        string path = Path.Combine(_customDir, safeName);
        if (File.Exists(path))
        {
            try { File.Delete(path); } catch { }
        }

        lock (_lock)
        {
            string sourceTag = $"custom/{safeName}";
            int removed = _chunks.RemoveAll(c => c.IsCustom && string.Equals(c.Source, sourceTag, StringComparison.OrdinalIgnoreCase));
            RebuildBm25StatsUnlocked();
            return (removed > 0, removed > 0 ? $"已移除自定义文档 {safeName}" : "未找到指定自定义文档");
        }
    }

    public RagRetrievalResult Retrieve(string query, int topK = 4, Dictionary<string, object> livePlc = null)
    {
        var sw = Stopwatch.StartNew();
        query = (query ?? string.Empty).Trim();
        var qTokens = Tokenize(query);
        string qLower = query.ToLowerInvariant();

        List<RagHit> hits = new();
        List<RagMediaItem> mediaList = new();
        int totalChunks;

        lock (_lock)
        {
            totalChunks = _chunks.Count;
            if (totalChunks > 0 && qTokens.Count > 0)
            {
                int nDocs = _chunks.Count;
                var scored = new List<(int idx, double score)>(nDocs);

                // Extract meaningful literal phrases/identifiers for exact-match bonus
                var exactKeys = Regex.Matches(qLower, @"[a-z0-9_]+(?:-[a-z0-9_]+)?|[\u4e00-\u9fa5]{2,6}")
                    .Cast<Match>()
                    .Select(m => m.Value)
                    .Distinct()
                    .ToList();

                for (int i = 0; i < nDocs; i++)
                {
                    double score = 0.0;
                    var tfBody = _chunkTermFreqs[i];
                    var tfTitle = _titleTermFreqs[i];
                    double docLen = _chunkLengths[i];

                    foreach (var qt in qTokens.Distinct())
                    {
                        if (!_docFreq.TryGetValue(qt, out int df)) continue;
                        double idf = Math.Log(1.0 + (nDocs - df + 0.5) / (df + 0.5));

                        if (tfBody.TryGetValue(qt, out int fBody))
                        {
                            double num = fBody * (Bm25K1 + 1.0);
                            double den = fBody + Bm25K1 * (1.0 - Bm25B + Bm25B * (docLen / _avgDocLen));
                            score += idf * (num / den);
                        }
                        if (tfTitle.TryGetValue(qt, out int fTitle))
                        {
                            score += idf * Math.Min(2.0, fTitle) * 1.45;
                        }
                    }

                    // Exact identifier / Chinese phrase bonus
                    string blobLower = (_chunks[i].Title + " " + _chunks[i].Content).ToLowerInvariant();
                    foreach (var ek in exactKeys)
                    {
                        if (ek.Length >= 2 && blobLower.Contains(ek))
                            score += ek.Length >= 4 ? 1.8 : 0.9;
                    }

                    // Slight recency preference for user's hot-uploaded custom documents when matched
                    if (_chunks[i].IsCustom && score > 0.5)
                        score *= 1.18;

                    if (score > 0.05)
                        scored.Add((i, score));
                }

                scored.Sort((a, b) => b.score.CompareTo(a.score));
                double topScore = scored.Count > 0 ? scored[0].score : 1.0;

                int rank = 1;
                foreach (var (idx, sc) in scored.Take(Math.Max(1, Math.Min(8, topK))))
                {
                    var ch = _chunks[idx];
                    int pct = Math.Max(35, Math.Min(99, (int)Math.Round(45.0 + 53.0 * (sc / Math.Max(0.01, topScore)))));
                    hits.Add(new RagHit
                    {
                        Rank = rank++,
                        Id = ch.Id,
                        Source = ch.Source,
                        Category = ch.Category,
                        Title = ch.Title,
                        Snippet = MakeSnippet(ch.Content, exactKeys),
                        Content = ch.Content,
                        ScorePercent = pct,
                        RawScore = Math.Round(sc, 3),
                        IsCustom = ch.IsCustom,
                        MediaIds = ch.MediaIds.ToList(),
                    });
                }
            }

            // Multimodal media recall: combine media linked from top hits + direct tag scoring
            var mediaScores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in hits)
            {
                foreach (var mid in h.MediaIds)
                {
                    if (!_mediaById.ContainsKey(mid)) continue;
                    mediaScores[mid] = mediaScores.GetValueOrDefault(mid) + (h.ScorePercent / 100.0) * 2.0;
                }
            }
            foreach (var kv in _mediaById)
            {
                var m = kv.Value;
                int tagMatches = m.Tags.Count(t => qLower.Contains(t.ToLowerInvariant()));
                if (tagMatches > 0)
                    mediaScores[kv.Key] = mediaScores.GetValueOrDefault(kv.Key) + tagMatches * 1.6;
            }
            foreach (var mid in mediaScores.OrderByDescending(x => x.Value).Take(2).Select(x => x.Key))
            {
                mediaList.Add(_mediaById[mid]);
            }
        }

        sw.Stop();
        return new RagRetrievalResult
        {
            Query = query,
            Method = "BM25 + 中英文分词 + 多模态图谱",
            ElapsedMs = Math.Max(1, sw.ElapsedMilliseconds),
            TotalIndexedChunks = totalChunks,
            Hits = hits,
            Media = mediaList,
            LivePlcSnapshot = livePlc,
        };
    }

    public async Task StreamRagAnswerAsync(
        string query,
        string imageDataUrl,
        bool includePlcState,
        AiLlmConfig cfg,
        Dictionary<string, object> livePlcSnapshot,
        Func<string, object, Task> sendEventAsync,
        CancellationToken ct)
    {
        query = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(query))
            query = "请介绍 Micro850 三轴写字机的核心功能与操作流程";

        // 1. RETRIEVE FIRST — strictly before any generation!
        var retrieval = Retrieve(query, topK: 4, livePlc: includePlcState ? livePlcSnapshot : null);

        // Optional online embedding rerank if user explicitly configured EmbeddingModel
        bool usedEmbedding = false;
        if (!string.IsNullOrWhiteSpace(cfg?.EmbeddingModel) &&
            !string.Equals(cfg.Provider, "offline", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(cfg.BaseUrl) &&
            !string.IsNullOrWhiteSpace(cfg.ApiKey) &&
            retrieval.Hits.Count >= 2)
        {
            usedEmbedding = await TryEmbeddingRerankAsync(cfg, query, retrieval, ct).ConfigureAwait(false);
            if (usedEmbedding)
                retrieval.Method = $"混合检索 (BM25 + {cfg.EmbeddingModel} RRF)";
        }

        await sendEventAsync("retrieval", retrieval).ConfigureAwait(false);

        // 2. AUGMENT & GENERATE
        bool canCallLlm = cfg != null &&
            !string.Equals(cfg.Provider, "offline", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(cfg.BaseUrl) &&
            !string.IsNullOrWhiteSpace(cfg.Model) &&
            (!string.IsNullOrWhiteSpace(cfg.ApiKey) || string.Equals(cfg.Provider, "ollama", StringComparison.OrdinalIgnoreCase));

        if (canCallLlm)
        {
            try
            {
                await StreamOnlineRagLlmAsync(cfg, query, imageDataUrl, retrieval, sendEventAsync, ct).ConfigureAwait(false);
                await sendEventAsync("done", new { ok = true, mode = cfg.Provider, hitCount = retrieval.Hits.Count }).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                if (!cfg.OfflineFallback)
                {
                    await sendEventAsync("error", new { message = $"大模型生成失败且未开启离线兜底：{ex.Message}" }).ConfigureAwait(false);
                    return;
                }
                await sendEventAsync("notice", new { text = $"云端不可达 ({ex.Message})，已自动降级为本地抽取式引用回答" }).ConfigureAwait(false);
            }
        }

        // Offline extractive cited synthesis (100% deterministic, zero hallucination!)
        string offlineAnswer = BuildOfflineExtractiveAnswer(query, imageDataUrl, retrieval);
        for (int i = 0; i < offlineAnswer.Length; i += 6)
        {
            int len = Math.Min(6, offlineAnswer.Length - i);
            await sendEventAsync("delta", new { text = offlineAnswer.Substring(i, len) }).ConfigureAwait(false);
            await Task.Delay(14, ct).ConfigureAwait(false);
        }
        await sendEventAsync("done", new { ok = true, mode = "offline-extractive", hitCount = retrieval.Hits.Count }).ConfigureAwait(false);
    }

    private async Task<bool> TryEmbeddingRerankAsync(
        AiLlmConfig cfg,
        string query,
        RagRetrievalResult retrieval,
        CancellationToken ct)
    {
        try
        {
            string endpoint = cfg.BaseUrl.TrimEnd('/') + "/embeddings";
            var inputs = new List<string> { query };
            foreach (var h in retrieval.Hits)
                inputs.Add(h.Title + "\n" + h.Snippet);

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Content = new StringContent(JsonSerializer.Serialize(new { model = cfg.EmbeddingModel, input = inputs }), Encoding.UTF8, "application/json");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            var data = doc.RootElement.GetProperty("data");
            if (data.GetArrayLength() != inputs.Count) return false;

            float[] ReadVec(JsonElement el) => el.GetProperty("embedding").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var qVec = ReadVec(data[0]);
            var cosScores = new List<(RagHit hit, double cos)>();
            for (int i = 0; i < retrieval.Hits.Count; i++)
                cosScores.Add((retrieval.Hits[i], Cosine(qVec, ReadVec(data[i + 1]))));

            var byCos = cosScores.OrderByDescending(x => x.cos).Select((x, idx) => (x.hit.Id, r: idx + 1)).ToDictionary(x => x.Id, x => x.r);
            var fused = retrieval.Hits
                .Select(h => (hit: h, rrf: 1.0 / (60.0 + h.Rank) + 1.0 / (60.0 + byCos[h.Id])))
                .OrderByDescending(x => x.rrf)
                .ToList();

            for (int i = 0; i < fused.Count; i++)
            {
                fused[i].hit.Rank = i + 1;
            }
            retrieval.Hits = fused.Select(x => x.hit).ToList();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task StreamOnlineRagLlmAsync(
        AiLlmConfig cfg,
        string query,
        string imageDataUrl,
        RagRetrievalResult retrieval,
        Func<string, object, Task> sendEventAsync,
        CancellationToken ct)
    {
        string endpoint = cfg.BaseUrl.TrimEnd('/') + "/chat/completions";
        var ctxSb = new StringBuilder();
        ctxSb.AppendLine("以下是本机 RAG 检索命中的权威知识库片段，请严格基于这些片段与实时工况回答用户问题，并在对应句末标注引用编号如 [1]、[2]；若片段中未提及，请诚实说明：");
        foreach (var h in retrieval.Hits)
        {
            ctxSb.AppendLine($"\n[{h.Rank}] 来源：{h.Source} | 标题：{h.Title} (相关度 {h.ScorePercent}%)");
            ctxSb.AppendLine(h.Content);
        }
        if (retrieval.LivePlcSnapshot != null)
        {
            ctxSb.AppendLine("\n【Live PLC 实时只读工况快照】");
            ctxSb.AppendLine(JsonSerializer.Serialize(retrieval.LivePlcSnapshot));
        }

        object userContent;
        if (!string.IsNullOrWhiteSpace(imageDataUrl) && imageDataUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            userContent = new object[]
            {
                new { type = "text", text = $"用户问题：{query}\n\n请结合附带图片与上方检索到的设备文档及实时工况给出诊断与解答。" },
                new { type = "image_url", image_url = new { url = imageDataUrl } }
            };
        }
        else
        {
            userContent = query;
        }

        var reqBody = new
        {
            model = cfg.Model,
            stream = true,
            temperature = 0.2,
            messages = new object[]
            {
                new { role = "system", content = ctxSb.ToString() },
                new { role = "user", content = userContent }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Content = new StringContent(JsonSerializer.Serialize(reqBody), Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!reader.EndOfStream && !ct.IsCancellationRequested)
        {
            string line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string payload = line.Substring(5).Trim();
            if (payload == "[DONE]" || string.IsNullOrEmpty(payload)) continue;

            try
            {
                using var doc = JsonDocument.Parse(payload);
                if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
                var delta = choices[0].GetProperty("delta");
                if (delta.TryGetProperty("content", out var cEl) && cEl.ValueKind == JsonValueKind.String)
                {
                    string chunk = cEl.GetString() ?? "";
                    if (chunk.Length > 0)
                        await sendEventAsync("delta", new { text = chunk }).ConfigureAwait(false);
                }
            }
            catch { }
        }
    }

    private static string BuildOfflineExtractiveAnswer(string query, string imageDataUrl, RagRetrievalResult retrieval)
    {
        var sb = new StringBuilder();
        if (retrieval.Hits.Count == 0)
        {
            sb.AppendLine("在当前离线知识库中未检索到与该问题高匹配的片段。你可以尝试包含具体关键词（如 `Z轴示教`、`CanStart`、`DI-24`、`Blender`、`HNUST`），或在右侧「知识库管理」中热导入新的 `.md/.txt` 文档。");
        }
        else
        {
            sb.AppendLine($"已基于本地知识库检索到 **{retrieval.Hits.Count} 条高相关依据**（离线抽取式引用回答，零幻觉）：\n");
            foreach (var h in retrieval.Hits.Take(3))
            {
                string clean = Regex.Replace(h.Snippet, @"\s+", " ").Trim();
                sb.AppendLine($"- **[{h.Rank}] {h.Title}**（{h.Source}，匹配 {h.ScorePercent}%）：{clean}");
            }
        }

        if (retrieval.LivePlcSnapshot != null)
        {
            sb.AppendLine("\n**Live PLC 实时工况核查（只读）：**");
            retrieval.LivePlcSnapshot.TryGetValue("hmiCanStart", out var canStart);
            retrieval.LivePlcSnapshot.TryGetValue("hmiZCalReady", out var zCal);
            retrieval.LivePlcSnapshot.TryGetValue("pos1", out var p1);
            retrieval.LivePlcSnapshot.TryGetValue("pos2", out var p2);
            retrieval.LivePlcSnapshot.TryGetValue("hmiZCurPos", out var pz);
            retrieval.LivePlcSnapshot.TryGetValue("di21EStop", out var estop);
            sb.AppendLine($"- 启动互锁 `CanStart` = `{canStart}`，急停 `DI-21` = `{estop}`，Z 轴标定就绪 `HMI_ZCalReady` = `{zCal}`");
            sb.AppendLine($"- 当前三轴坐标：`X = {p1} mm`，`Y = {p2} mm`，`Z = {pz} mm`");
        }

        if (retrieval.Media.Count > 0)
        {
            sb.AppendLine($"\n已在右侧同步召回 **{retrieval.Media.Count} 张关联工程图**（{string.Join("、", retrieval.Media.Select(m => m.Title))}），点击缩略图可放大查看。");
        }
        if (!string.IsNullOrWhiteSpace(imageDataUrl))
        {
            sb.AppendLine("\n> 提示：你附带了一张图片；当前处于离线抽取模式，若需对图片内容做视觉识别分析，请在「⚙ 模型配置」中填入支持视觉的模型（如 `qwen-vl-plus` / `gpt-4o-mini`）。");
        }
        return sb.ToString().Trim();
    }

    private int AppendCustomChunksUnlocked(string fileName, string content)
    {
        string sourceTag = $"custom/{fileName}";
        string normalized = content.Replace("\r\n", "\n");
        var sections = Regex.Split(normalized, @"(?=^#{1,3}\s+)", RegexOptions.Multiline)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        if (sections.Count == 0) sections.Add(normalized);

        int added = 0;
        foreach (var sec in sections)
        {
            var lines = sec.Trim().Split('\n');
            string title = lines[0].StartsWith("#") ? lines[0].TrimStart('#', ' ') : fileName;
            string body = lines[0].StartsWith("#") && lines.Length > 1 ? string.Join("\n", lines.Skip(1)).Trim() : sec.Trim();
            if (body.Length < 8) body = sec.Trim();

            for (int start = 0; start < body.Length; start += 600)
            {
                int len = Math.Min(680, body.Length - start);
                string seg = body.Substring(start, len).Trim();
                if (seg.Length < 4) continue;
                added++;
                _chunks.Add(new RagChunk
                {
                    Id = $"custom_{Guid.NewGuid().ToString("N").Substring(0, 8)}",
                    Source = sourceTag,
                    Category = "CUSTOM",
                    Title = added > 1 ? $"{title} ({added})" : title,
                    Content = seg,
                    IsCustom = true,
                });
            }
        }
        return added;
    }

    private void RebuildBm25StatsUnlocked()
    {
        _chunkTermFreqs.Clear();
        _titleTermFreqs.Clear();
        _chunkLengths.Clear();
        _docFreq.Clear();

        long totalLen = 0;
        foreach (var ch in _chunks)
        {
            var bodyTokens = Tokenize(ch.Content);
            var titleTokens = Tokenize(ch.Title + " " + ch.Source);
            var tfBody = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in bodyTokens) tfBody[t] = tfBody.GetValueOrDefault(t) + 1;
            var tfTitle = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in titleTokens) tfTitle[t] = tfTitle.GetValueOrDefault(t) + 1;

            _chunkTermFreqs.Add(tfBody);
            _titleTermFreqs.Add(tfTitle);
            int len = Math.Max(1, bodyTokens.Count);
            _chunkLengths.Add(len);
            totalLen += len;

            var unique = new HashSet<string>(tfBody.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var k in tfTitle.Keys) unique.Add(k);
            foreach (var u in unique) _docFreq[u] = _docFreq.GetValueOrDefault(u) + 1;
        }
        _avgDocLen = _chunks.Count > 0 ? Math.Max(1.0, (double)totalLen / _chunks.Count) : 1.0;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return tokens;

        string lower = text.ToLowerInvariant();
        // 1. ASCII / PLC tag tokens (keep hyphenated forms like di-24 AND split parts)
        foreach (Match m in Regex.Matches(lower, @"[a-z0-9_]+(?:-[a-z0-9_]+)*"))
        {
            string val = m.Value;
            if (val.Length >= 2) tokens.Add(val);
            if (val.Contains('-') || val.Contains('_'))
            {
                string compact = val.Replace("-", "").Replace("_", "");
                if (compact.Length >= 2) tokens.Add(compact);
                foreach (var p in val.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
                    if (p.Length >= 2) tokens.Add(p);
            }
        }

        // 2. Chinese character runs -> unigrams + bigrams (zero external CJK segmenter needed!)
        foreach (Match m in Regex.Matches(lower, @"[\u4e00-\u9fa5]+"))
        {
            string run = m.Value;
            for (int i = 0; i < run.Length; i++)
            {
                tokens.Add(run.Substring(i, 1));
                if (i + 1 < run.Length)
                    tokens.Add(run.Substring(i, 2));
            }
        }
        return tokens;
    }

    private static string MakeSnippet(string content, List<string> keys)
    {
        string flat = Regex.Replace(content ?? "", @"\s+", " ").Trim();
        if (flat.Length <= 190) return flat;
        string lower = flat.ToLowerInvariant();
        int bestPos = 0;
        foreach (var k in keys)
        {
            int idx = lower.IndexOf(k, StringComparison.Ordinal);
            if (idx >= 0) { bestPos = Math.Max(0, idx - 35); break; }
        }
        int len = Math.Min(190, flat.Length - bestPos);
        string sub = flat.Substring(bestPos, len).Trim();
        return (bestPos > 0 ? "…" : "") + sub + (bestPos + len < flat.Length ? "…" : "");
    }

    private static double Cosine(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < n; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        double denom = Math.Sqrt(na) * Math.Sqrt(nb);
        return denom > 1e-9 ? dot / denom : 0.0;
    }
}
