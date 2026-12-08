#region Using directives
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FTOptix.Core;
using FTOptix.HMIProject;
using FTOptix.NetLogic;
using UAManagedCore;
#endregion

/// <summary>
/// Local HTTP Bridge & Two-Phase AI Writing Controller (http://127.0.0.1:8765/).
///
/// Security invariant (ADR-0006 + ADR-0007):
///   - HTTP layer serves static files, read-only GET /api/state, local LLM config (/api/ai/config),
///     and PLC-isolated SSE planning (/api/ai/plan). NO HTTP endpoint EVER writes to Model/PLC_Interface.
///   - All PLC trajectory commits happen exclusively via the native Optix [ExportMethod]
///     CommitPendingPlanToPLC() wired to the right-hand native confirmation button on Screen05_AIWriter.
/// </summary>
public class DigitalTwinServer : BaseNetLogic
{
    private const string ListenPrefix = "http://127.0.0.1:8765/";

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"]  = "text/html; charset=utf-8",
        [".js"]   = "application/javascript; charset=utf-8",
        [".mjs"]  = "application/javascript; charset=utf-8",
        [".css"]  = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".glb"]  = "model/gltf-binary",
        [".gltf"] = "model/gltf+json",
        [".svg"]  = "image/svg+xml",
        [".png"]  = "image/png",
        [".jpg"]  = "image/jpeg",
        [".ico"]  = "image/x-icon",
    };

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private HttpListener _listener;
    private CancellationTokenSource _cts;
    private CancellationTokenSource _simCts;
    private Task _serverTask;
    private string _webRoot;
    private IUANode _plcFolder;
    private IUANode _uiStateFolder;
    private AiWriterEngine _aiEngine;
    private RagKnowledgeEngine _ragEngine;
    private volatile bool _simActive;

    public override void Start()
    {
        _webRoot = ResolveWebRoot();
        _plcFolder = Project.Current.Get("Model/PLC_Interface");
        _uiStateFolder = Project.Current.Get("Model/UI_State");
        _aiEngine = new AiWriterEngine(_webRoot);
        _ragEngine = new RagKnowledgeEngine(_webRoot);

        SyncUiStateFromPlan(null, $"就绪 · 已加载 {_aiEngine.LoadedChineseCharCount} 常用汉字笔顺库");

        if (!Directory.Exists(_webRoot))
        {
            Log.Warning("DigitalTwinServer", $"Web root directory not found: {_webRoot}");
        }

        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add(ListenPrefix);

        try
        {
            _listener.Start();
            _serverTask = Task.Run(() => ServeLoopAsync(_cts.Token));
            Log.Info("DigitalTwinServer", $"3D Twin + AI Writer + RAG server listening on {ListenPrefix} (zh: {_aiEngine.LoadedChineseCharCount}, ragChunks: {_ragEngine.ChunkCount})");
        }
        catch (Exception ex)
        {
            Log.Error("DigitalTwinServer", $"Failed to start HttpListener on {ListenPrefix}: {ex.Message}");
            CleanupListener();
        }
    }

    public override void Stop()
    {
        CancelSimulation();
        CleanupListener();
        Log.Info("DigitalTwinServer", "3D Digital Twin & AI Writer server stopped.");
    }

    // =========================================================================
    // [ExportMethod 1] Native Optix Two-Phase Confirmed Commit (ADR-0007)
    // =========================================================================
    [ExportMethod]
    public void CommitPendingPlanToPLC()
    {
        try
        {
            var plan = _aiEngine?.GetPendingPlan();
            if (plan == null || plan.Nodes == null || plan.Nodes.Count < 2)
            {
                SetUiString("AI_StatusText", "无待下发候选轨迹，请先规划");
                Log.Warning("DigitalTwinServer", "CommitPendingPlanToPLC called with no pending plan.");
                return;
            }
            if (!plan.IsSafe || plan.Nodes.Count > AiWriterEngine.MaxPlcNodes)
            {
                SetUiString("AI_StatusText", $"轨迹未通过安全校验 ({plan.NodeCount}/{plan.MaxNodes} 节点)");
                Log.Warning("DigitalTwinServer", "CommitPendingPlanToPLC blocked: trajectory failed safety validation.");
                return;
            }

            EnsureFolders();

            // Safety interlock check: E-Stop & CanStart
            bool estop = ReadBool("Stop") || ReadBool("DI_21") || ReadBool("HMI_Stop");
            if (estop)
            {
                SetUiString("AI_StatusText", "急停激活，已禁止下发！");
                Log.Warning("DigitalTwinServer", "CommitPendingPlanToPLC blocked by E-Stop.");
                return;
            }

            bool canStart = ReadBool("HMI_CanStart");
            if (!canStart && !_simActive)
            {
                SetUiString("AI_StatusText", "互锁未就绪 (CanStart=FALSE)");
                Log.Warning("DigitalTwinServer", "CommitPendingPlanToPLC blocked: HMI_CanStart is FALSE.");
                return;
            }

            // Prepare fixed-size 100-element arrays for Micro850 dynamic trajectory channel
            var dynX    = new float[AiWriterEngine.MaxPlcNodes];
            var dynY    = new float[AiWriterEngine.MaxPlcNodes];
            var dynPen  = new bool[AiWriterEngine.MaxPlcNodes];
            var dynDiag = new bool[AiWriterEngine.MaxPlcNodes];

            for (int i = 0; i < plan.Nodes.Count; i++)
            {
                dynX[i]    = plan.Nodes[i].X;
                dynY[i]    = plan.Nodes[i].Y;
                dynPen[i]  = plan.Nodes[i].Pen;
                dynDiag[i] = plan.Nodes[i].Diag;
            }

            WritePlcVar("HMI_DynX", dynX);
            WritePlcVar("HMI_DynY", dynY);
            WritePlcVar("HMI_DynPen", dynPen);
            WritePlcVar("HMI_DynDiag", dynDiag);
            WritePlcVar("HMI_DynCount", plan.Nodes.Count);
            WritePlcVar("HMI_StartDyn", true);

            SetUiString("AI_StatusText", $"已下发「{plan.TextLabel}」({plan.NodeCount} 点) · 启动中");
            Log.Info("DigitalTwinServer", $"Committed AI plan '{plan.PlanId}' ({plan.TextLabel}, {plan.NodeCount} nodes) to Model/PLC_Interface.");

            // Pulse HMI_StartDyn off and auto-engage F5 dual-mode local simulator if no physical PLC responds
            var planSnapshot = plan;
            var rootToken = _cts != null ? _cts.Token : CancellationToken.None;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(260, rootToken).ConfigureAwait(false);
                    WritePlcVar("HMI_StartDyn", false);

                    // Wait briefly to see if a live Micro850 advances HMI_State
                    await Task.Delay(180, rootToken).ConfigureAwait(false);
                    if (ReadInt("HMI_State") == 0 && !rootToken.IsCancellationRequested)
                    {
                        SetUiString("AI_ExecModeText", "模式：F5 离线联动仿真中");
                        await RunOfflineKinematicSimulationAsync(planSnapshot, rootToken).ConfigureAwait(false);
                    }
                    else
                    {
                        SetUiString("AI_ExecModeText", "模式：Micro850 真机执行中");
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Warning("DigitalTwinServer", $"Post-commit monitor warning: {ex.Message}");
                }
            }, rootToken);
        }
        catch (Exception ex)
        {
            SetUiString("AI_StatusText", $"下发异常：{ex.Message}");
            Log.Error("DigitalTwinServer", $"CommitPendingPlanToPLC error: {ex.Message}");
        }
    }

    // =========================================================================
    // [ExportMethod 2] Discard Candidate Plan (Zero PLC Writes)
    // =========================================================================
    [ExportMethod]
    public void DiscardPendingPlan()
    {
        _aiEngine?.ClearPendingPlan();
        SyncUiStateFromPlan(null, "已放弃候选轨迹 · 零写 PLC");
        Log.Info("DigitalTwinServer", "Candidate AI trajectory discarded (zero PLC writes).");
    }

    private async Task RunOfflineKinematicSimulationAsync(AiWritingPlan plan, CancellationToken parentCt)
    {
        CancelSimulation();
        _simCts = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
        var ct = _simCts.Token;
        _simActive = true;

        try
        {
            float zBottom = ReadBool("HMI_ZCalReady") ? ReadFloat("HMI_ZBottom") : -20.0f;
            float zUp = ReadBool("HMI_ZCalReady") ? ReadFloat("HMI_ZMid") : 0.0f;
            if (zUp <= zBottom + 1.0f) zUp = zBottom + 14.0f;

            float curX = ReadFloat("Pos1");
            float curY = ReadFloat("Pos2");
            float curZ = zUp;

            WritePlcVar("HMI_CanStart", false);
            WritePlcVar("HMI_State", 11);
            WritePlcVar("HMI_CurPen", false);
            WritePlcVar("HMI_ZCurPos", curZ);
            WritePlcVar("Pos3", curZ);
            SetUiString("AI_StatusText", $"F5 联动绘制「{plan.TextLabel}」中...");

            int total = plan.Nodes.Count;
            for (int i = 0; i < total && !ct.IsCancellationRequested; i++)
            {
                if (IsEStopActive()) break;

                var node = plan.Nodes[i];
                WritePlcVar("HMI_Idx", i + 1);
                WritePlcVar("HMI_Progress", (int)((i * 100.0) / Math.Max(1, total)));
                WritePlcVar("HMI_DiagActive", node.Diag);

                // 1. Z transition if needed
                float targetZ = node.Pen ? zBottom : zUp;
                if (Math.Abs(targetZ - curZ) > 0.5f)
                {
                    WritePlcVar("HMI_State", 21);
                    const int zSteps = 8;
                    float z0 = curZ;
                    for (int s = 1; s <= zSteps && !ct.IsCancellationRequested; s++)
                    {
                        if (IsEStopActive()) break;
                        curZ = z0 + (targetZ - z0) * (s / (float)zSteps);
                        WritePlcVar("HMI_ZCurPos", curZ);
                        WritePlcVar("Pos3", curZ);
                        await Task.Delay(24, ct).ConfigureAwait(false);
                    }
                    WritePlcVar("HMI_CurPen", node.Pen);
                }
                else
                {
                    WritePlcVar("HMI_CurPen", node.Pen);
                }

                if (IsEStopActive()) break;

                // 2. Smooth XY linear interpolation (~30 Hz)
                WritePlcVar("HMI_State", node.Diag ? 31 : 30);
                float dist = (float)Math.Sqrt((node.X - curX) * (node.X - curX) + (node.Y - curY) * (node.Y - curY));
                float speedMmPerSec = node.Pen ? 34.0f : 68.0f;
                int xySteps = Math.Max(3, (int)Math.Ceiling((dist / speedMmPerSec) / 0.032f));
                float x0 = curX, y0 = curY;

                for (int s = 1; s <= xySteps && !ct.IsCancellationRequested; s++)
                {
                    if (IsEStopActive()) break;
                    float u = s / (float)xySteps;
                    curX = x0 + (node.X - x0) * u;
                    curY = y0 + (node.Y - y0) * u;
                    WritePlcVar("Pos1", curX);
                    WritePlcVar("Pos2", curY);
                    await Task.Delay(32, ct).ConfigureAwait(false);
                }
            }

            // Finish & lift safely
            WritePlcVar("HMI_CurPen", false);
            WritePlcVar("HMI_ZCurPos", zUp);
            WritePlcVar("Pos3", zUp);
            WritePlcVar("HMI_DiagActive", false);
            WritePlcVar("HMI_Progress", IsEStopActive() ? 0 : 100);
            WritePlcVar("HMI_State", 0);
            WritePlcVar("HMI_CanStart", true);

            SetUiString("AI_StatusText", IsEStopActive()
                ? "已响应急停 · 仿真中止"
                : $"「{plan.TextLabel}」绘制完成 ({total} 节点)");
            SetUiString("AI_ExecModeText", "模式：真机 / F5 自动联动");
        }
        catch (OperationCanceledException) { }
        finally
        {
            _simActive = false;
        }
    }

    private bool IsEStopActive() => ReadBool("Stop") || ReadBool("DI_21") || ReadBool("HMI_Stop");

    private void CancelSimulation()
    {
        try { _simCts?.Cancel(); } catch { }
        try { _simCts?.Dispose(); } catch { }
        _simCts = null;
        _simActive = false;
    }

    private void CleanupListener()
    {
        try { _cts?.Cancel(); } catch { }
        try
        {
            if (_listener != null && _listener.IsListening)
                _listener.Stop();
        }
        catch { }
        try { _listener?.Close(); } catch { }
        try { _serverTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        try { _cts?.Dispose(); } catch { }

        _listener = null;
        _serverTask = null;
        _cts = null;
    }

    private static string ResolveWebRoot()
    {
        var uri = ResourceUri.FromProjectRelativePath("web").Uri;
        if (!string.IsNullOrWhiteSpace(uri))
            return Path.GetFullPath(uri);
        return Path.GetFullPath("web");
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { break; }
            catch (HttpListenerException) { break; }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Log.Warning("DigitalTwinServer", $"Listener error: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string method = req.HttpMethod?.ToUpperInvariant() ?? "GET";
        string rawPath = req.Url?.AbsolutePath ?? "/";

        try
        {
            if (method == "GET" && string.Equals(rawPath, "/api/state", StringComparison.OrdinalIgnoreCase))
            {
                await WriteStateJsonAsync(res).ConfigureAwait(false);
                return;
            }

            if (method == "GET" && string.Equals(rawPath, "/api/ai/config", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _aiEngine.GetMaskedConfigView()).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/ai/config", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                _aiEngine.UpdateConfig(body);
                await WriteJsonAsync(res, new { ok = true, config = _aiEngine.GetMaskedConfigView() }).ConfigureAwait(false);
                return;
            }

            if (method == "GET" && string.Equals(rawPath, "/api/ai/pending", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, new { plan = _aiEngine.GetPendingPlan() }).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/ai/plan", StringComparison.OrdinalIgnoreCase))
            {
                await HandleAiPlanSseAsync(req, res, ct).ConfigureAwait(false);
                return;
            }

            // --- Multimodal Lightweight RAG Endpoints (100% read-only toward PLC, ADR-0008) ---
            if (method == "GET" && string.Equals(rawPath, "/api/rag/docs", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _ragEngine.GetKnowledgeInventory()).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/rag/search", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string query = "";
                int topK = 4;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String) query = q.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("topK", out var k) && k.ValueKind == JsonValueKind.Number) topK = k.GetInt32();
                }
                catch { }
                var result = _ragEngine.Retrieve(query, topK, BuildLivePlcSnapshot());
                await WriteJsonAsync(res, result).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/rag/upload", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string fileName = "", content = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("fileName", out var f) && f.ValueKind == JsonValueKind.String) fileName = f.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) content = c.GetString() ?? "";
                }
                catch { }
                var (ok, message, chunksAdded, totalChunks) = _ragEngine.IngestCustomDocument(fileName, content);
                await WriteJsonAsync(res, new { ok, message, chunksAdded, totalChunks }).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/rag/delete", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string source = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String) source = s.GetString() ?? "";
                }
                catch { }
                var (ok, message) = _ragEngine.DeleteCustomDocument(source);
                await WriteJsonAsync(res, new { ok, message }).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && string.Equals(rawPath, "/api/rag/chat", StringComparison.OrdinalIgnoreCase))
            {
                await HandleRagChatSseAsync(req, res, ct).ConfigureAwait(false);
                return;
            }

            if (method != "GET" && method != "HEAD")
            {
                res.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                res.Close();
                return;
            }

            await ServeStaticFileAsync(rawPath, method == "HEAD", res).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                res.StatusCode = (int)HttpStatusCode.InternalServerError;
                byte[] errBytes = Encoding.UTF8.GetBytes($"Internal Error: {ex.Message}");
                res.ContentType = "text/plain; charset=utf-8";
                res.ContentLength64 = errBytes.Length;
                await res.OutputStream.WriteAsync(errBytes, 0, errBytes.Length).ConfigureAwait(false);
                res.Close();
            }
            catch { }
        }
    }

    private async Task HandleAiPlanSseAsync(HttpListenerRequest req, HttpListenerResponse res, CancellationToken ct)
    {
        string body = await ReadBodyAsync(req).ConfigureAwait(false);
        string prompt = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("prompt", out var p) && p.ValueKind == JsonValueKind.String)
                prompt = p.GetString() ?? "";
        }
        catch { }

        res.StatusCode = (int)HttpStatusCode.OK;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.Headers["Cache-Control"] = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no";
        res.SendChunked = true;

        async Task SendEventAsync(string eventName, object dataObj)
        {
            string json = JsonSerializer.Serialize(dataObj, CamelJson);
            string frame = $"event: {eventName}\ndata: {json}\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(frame);
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            await res.OutputStream.FlushAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await _aiEngine.StreamPlanAsync(
                prompt,
                SendEventAsync,
                plan => SyncUiStateFromPlan(plan, plan.IsSafe ? "候选轨迹校验通过" : "轨迹超出安全限制"),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await SendEventAsync("error", new { message = ex.Message }).ConfigureAwait(false); } catch { }
        }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private async Task HandleRagChatSseAsync(HttpListenerRequest req, HttpListenerResponse res, CancellationToken ct)
    {
        string body = await ReadBodyAsync(req).ConfigureAwait(false);
        string query = "";
        string imageDataUrl = "";
        bool includePlcState = true;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String) query = q.GetString() ?? "";
            if (r.TryGetProperty("imageDataUrl", out var img) && img.ValueKind == JsonValueKind.String) imageDataUrl = img.GetString() ?? "";
            if (r.TryGetProperty("includePlcState", out var p) && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False))
                includePlcState = p.GetBoolean();
        }
        catch { }

        res.StatusCode = (int)HttpStatusCode.OK;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.Headers["Cache-Control"] = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no";
        res.SendChunked = true;

        async Task SendEventAsync(string eventName, object dataObj)
        {
            string json = JsonSerializer.Serialize(dataObj, CamelJson);
            string frame = $"event: {eventName}\ndata: {json}\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(frame);
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            await res.OutputStream.FlushAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var snapshot = includePlcState ? BuildLivePlcSnapshot() : null;
            await _ragEngine.StreamRagAnswerAsync(
                query,
                imageDataUrl,
                includePlcState,
                _aiEngine.GetConfigSnapshot(),
                snapshot,
                SendEventAsync,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await SendEventAsync("error", new { message = ex.Message }).ConfigureAwait(false); } catch { }
        }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private Dictionary<string, object> BuildLivePlcSnapshot()
    {
        EnsureFolders();
        return new Dictionary<string, object>
        {
            ["do18Ready"]      = ReadBool("DO_18"),
            ["hmiCanStart"]    = ReadBool("HMI_CanStart"),
            ["di21EStop"]      = ReadBool("DI_21") || ReadBool("Stop") || ReadBool("HMI_Stop"),
            ["hmiState"]       = ReadInt("HMI_State"),
            ["hmiIdx"]         = ReadInt("HMI_Idx"),
            ["hmiProgress"]    = ReadInt("HMI_Progress"),
            ["hmiZCalReady"]   = ReadBool("HMI_ZCalReady"),
            ["hmiZCalCount"]   = ReadInt("HMI_ZCalCount"),
            ["hmiZBottom"]     = Math.Round(ReadFloat("HMI_ZBottom"), 2),
            ["hmiZMid"]        = Math.Round(ReadFloat("HMI_ZMid"), 2),
            ["hmiZTop"]        = Math.Round(ReadFloat("HMI_ZTop"), 2),
            ["hmiZCurPos"]     = Math.Round(ReadFloat("HMI_ZCurPos"), 2),
            ["pos1"]           = Math.Round(ReadFloat("Pos1"), 2),
            ["pos2"]           = Math.Round(ReadFloat("Pos2"), 2),
            ["statusAxes"]     = $"{ReadBool("Status1")}/{ReadBool("Status2")}/{ReadBool("Status3")}",
        };
    }

    private void SyncUiStateFromPlan(AiWritingPlan plan, string statusText)
    {
        EnsureFolders();
        if (plan == null)
        {
            SetUiBool("AI_PlanReady", false);
            SetUiString("AI_StatusText", statusText ?? "等待自然语言规划...");
            SetUiString("AI_NodeStrokeText", "节点：0 / 100 · 0 笔");
            SetUiString("AI_BoundsText", "范围：等待规划");
        }
        else
        {
            SetUiBool("AI_PlanReady", plan.IsSafe);
            SetUiString("AI_StatusText", statusText ?? "候选轨迹校验通过");
            SetUiString("AI_NodeStrokeText", $"节点：{plan.NodeCount} / {plan.MaxNodes} · {plan.StrokeCount} 笔");
            SetUiString("AI_BoundsText", $"范围：{plan.MinX:F0}~{plan.MaxX:F0} / {plan.MinY:F0}~{plan.MaxY:F0}");
        }
    }

    private async Task WriteStateJsonAsync(HttpListenerResponse res)
    {
        EnsureFolders();
        var pending = _aiEngine?.GetPendingPlan();

        var payload = new
        {
            pos1          = ReadFloat("Pos1"),
            pos2          = ReadFloat("Pos2"),
            pos3          = ReadFloat("Pos3"),
            hmiZCurPos    = ReadFloat("HMI_ZCurPos"),
            hmiZBottom    = ReadFloat("HMI_ZBottom"),
            hmiZMid       = ReadFloat("HMI_ZMid"),
            hmiZTop       = ReadFloat("HMI_ZTop"),
            hmiCurPen     = ReadBool("HMI_CurPen"),
            speed1        = ReadFloat("speed1"),
            speed2        = ReadFloat("speed2"),
            hmiState      = ReadInt("HMI_State"),
            hmiIdx        = ReadInt("HMI_Idx"),
            hmiProgress   = ReadFloat("HMI_Progress"),
            hmiCanStart   = ReadBool("HMI_CanStart"),
            hmiZCalReady  = ReadBool("HMI_ZCalReady"),
            hmiDiagActive = ReadBool("HMI_DiagActive"),
            do18          = ReadBool("DO_18"),
            aiPlanReady   = pending != null && pending.IsSafe,
            aiSimActive   = _simActive,
        };

        await WriteJsonAsync(res, payload).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, object obj)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(obj, CamelJson);
        res.StatusCode = (int)HttpStatusCode.OK;
        res.ContentType = "application/json; charset=utf-8";
        res.Headers["Cache-Control"] = "no-store";
        res.ContentLength64 = jsonBytes.Length;
        await res.OutputStream.WriteAsync(jsonBytes, 0, jsonBytes.Length).ConfigureAwait(false);
        res.Close();
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private async Task ServeStaticFileAsync(string rawPath, bool headOnly, HttpListenerResponse res)
    {
        string relPath = Uri.UnescapeDataString(rawPath).TrimStart('/');
        if (string.IsNullOrEmpty(relPath))
            relPath = "index.html";

        string fullRoot = Path.GetFullPath(_webRoot);
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));

        // Never expose local API key config file via static file serving!
        if (string.Equals(Path.GetFileName(candidate), "llm_config.json", StringComparison.OrdinalIgnoreCase))
        {
            res.StatusCode = (int)HttpStatusCode.Forbidden;
            res.Close();
            return;
        }

        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
        {
            res.StatusCode = (int)HttpStatusCode.NotFound;
            res.Close();
            return;
        }

        string ext = Path.GetExtension(candidate);
        res.ContentType = MimeTypes.TryGetValue(ext, out string mime) ? mime : "application/octet-stream";
        res.Headers["Cache-Control"] = "no-cache";
        res.StatusCode = (int)HttpStatusCode.OK;

        if (headOnly)
        {
            res.ContentLength64 = new FileInfo(candidate).Length;
            res.Close();
            return;
        }

        byte[] bytes = await File.ReadAllBytesAsync(candidate).ConfigureAwait(false);
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        res.Close();
    }

    private void EnsureFolders()
    {
        _plcFolder ??= Project.Current.Get("Model/PLC_Interface");
        _uiStateFolder ??= Project.Current.Get("Model/UI_State");
    }

    private void WritePlcVar(string name, object val)
    {
        try
        {
            var v = _plcFolder?.GetVariable(name);
            if (v != null) v.Value = new UAValue(val);
        }
        catch { }
    }

    private void SetUiString(string name, string val)
    {
        try
        {
            var v = _uiStateFolder?.GetVariable(name);
            if (v != null) v.Value = val;
        }
        catch { }
    }

    private void SetUiBool(string name, bool val)
    {
        try
        {
            var v = _uiStateFolder?.GetVariable(name);
            if (v != null) v.Value = val;
        }
        catch { }
    }

    private float ReadFloat(string name)
    {
        try
        {
            var v = _plcFolder?.GetVariable(name);
            return v != null ? Convert.ToSingle(v.Value.Value) : 0f;
        }
        catch { return 0f; }
    }

    private int ReadInt(string name)
    {
        try
        {
            var v = _plcFolder?.GetVariable(name);
            return v != null ? Convert.ToInt32(v.Value.Value) : 0;
        }
        catch { return 0; }
    }

    private bool ReadBool(string name)
    {
        try
        {
            var v = _plcFolder?.GetVariable(name);
            return v != null && Convert.ToBoolean(v.Value.Value);
        }
        catch { return false; }
    }
}
