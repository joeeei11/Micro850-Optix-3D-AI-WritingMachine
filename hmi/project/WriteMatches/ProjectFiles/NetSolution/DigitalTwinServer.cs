#region Using directives
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Store;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
#endregion

/// <summary>
/// V5.0 Local HTTP Bridge, Chunked Batch Dispatcher & Ops Center Service (http://127.0.0.1:8765/).
///
/// Security invariants (ADR-0006 + ADR-0007 + ADR-0009 + ADR-0010):
///   - Same-origin guard on all mutating POST endpoints (blocks external CSRF).
///   - AI trajectory commits happen exclusively via native Optix [ExportMethod] CommitPendingPlanToPLC().
///   - Hybrid dual-mode dispatch: <=100 nodes single-pack atomic; >100 nodes chunked batch handshake
///     with Seq / Checksum / Ack / IsLastBatch.
///   - 500ms Heartbeat + 8-rule Alarm Evaluation + F5 full-fidelity kinematic simulator.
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
    private Task _monitorTask;
    private string _webRoot;
    private IUANode _plcFolder;
    private IUANode _uiStateFolder;
    private AiWriterEngine _aiEngine;
    private RagKnowledgeEngine _ragEngine;
    private OpsTelemetryService _opsService;
    private volatile bool _simActive;
    private volatile bool _faultInjectCommLoss;
    private volatile bool _faultInjectAxisErr;
    private int _dynSeqCounter;
    private readonly List<(float x, float y, float z)> _bedLevelPts = new();

    public override void Start()
    {
        _webRoot = ResolveWebRoot();
        _plcFolder = Project.Current.Get("Model/PLC_Interface");
        _uiStateFolder = Project.Current.Get("Model/UI_State");
        _aiEngine = new AiWriterEngine(_webRoot);
        _ragEngine = new RagKnowledgeEngine(_webRoot);
        _opsService = new OpsTelemetryService(_webRoot);

        SyncUiStateFromPlan(null, $"就绪 · 已加载 {_aiEngine.LoadedChineseCharCount} 常用汉字笔顺库");
        SyncOpsStateToUi();

        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add(ListenPrefix);

        try
        {
            _listener.Start();
            _serverTask = Task.Run(() => ServeLoopAsync(_cts.Token));
            _monitorTask = Task.Run(() => MonitorLoopAsync(_cts.Token));
            Log.Info("DigitalTwinServer", $"V5.0 Server listening on {ListenPrefix} (zh: {_aiEngine.LoadedChineseCharCount}, ragChunks: {_ragEngine.ChunkCount})");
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
        Log.Info("DigitalTwinServer", "V5.0 DigitalTwinServer stopped.");
    }

    // =========================================================================
    // [ExportMethods] Native Optix Commands (registered in NetLogic.yaml)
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
                return;
            }
            if (!plan.IsSafe || plan.Nodes.Count > AiWriterEngine.MaxTotalPlanNodes)
            {
                SetUiString("AI_StatusText", $"轨迹未通过安全校验 ({plan.NodeCount}/{plan.MaxNodes} 节点)");
                return;
            }

            EnsureFolders();

            if (IsEStopActive())
            {
                SetUiString("AI_StatusText", "软中止/急停激活，已禁止下发！");
                return;
            }
            if (ReadBool("HMI_CommLost"))
            {
                SetUiString("AI_StatusText", "通信看门狗超时 (ALM-04)，已禁止下发！");
                return;
            }
            if (ReadInt("HMI_ErrID1") != 0 || ReadInt("HMI_ErrID2") != 0 || ReadInt("HMI_ErrID3") != 0)
            {
                SetUiString("AI_StatusText", "轴报警激活 (ALM-02)，请先复位！");
                return;
            }
            if (!ReadBool("HMI_CanStart") && !_simActive)
            {
                SetUiString("AI_StatusText", "互锁未就绪 (CanStart=FALSE)");
                return;
            }

            var batches = AiWriterEngine.SplitIntoSafeBatches(plan.Nodes, AiWriterEngine.MaxPlcNodes);
            int firstSeq = WriteBatchToPlc(batches[0], isLast: batches.Count == 1);
            WritePlcVar("HMI_StartDyn", true);

            string modeTag = batches.Count > 1 ? $"分片 {batches.Count} 批" : "单包原子";
            SetUiString("AI_StatusText", $"已下发「{plan.TextLabel}」({plan.NodeCount} 点 · {modeTag})");
            _opsService?.RecordAudit("CommitTrajectory", $"下发「{plan.TextLabel}」({plan.NodeCount}点 / {batches.Count}批, Seq={firstSeq})");

            var planSnapshot = plan;
            var batchesSnapshot = batches;
            var rootToken = _cts != null ? _cts.Token : CancellationToken.None;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(260, rootToken).ConfigureAwait(false);
                    WritePlcVar("HMI_StartDyn", false);

                    await Task.Delay(180, rootToken).ConfigureAwait(false);
                    if (ReadInt("HMI_State") == 0 && !rootToken.IsCancellationRequested)
                    {
                        SetUiString("AI_ExecModeText", $"模式：F5 仿真 ({modeTag})");
                        await RunOfflineKinematicSimulationAsync(planSnapshot, rootToken).ConfigureAwait(false);
                    }
                    else
                    {
                        SetUiString("AI_ExecModeText", $"模式：Micro850 真机 ({modeTag})");
                        if (batchesSnapshot.Count > 1)
                            await StreamRemainingBatchesToPlcAsync(batchesSnapshot, rootToken).ConfigureAwait(false);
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

    [ExportMethod]
    public void DiscardPendingPlan()
    {
        _aiEngine?.ClearPendingPlan();
        SyncUiStateFromPlan(null, "已放弃候选轨迹 · 零写 PLC");
        _opsService?.RecordAudit("DiscardTrajectory", "放弃候选轨迹（零写 PLC）");
    }

    [ExportMethod]
    public void ToggleLocale()
    {
        string loc = _opsService?.ToggleLocale() ?? "zh-CN";
        SetUiString("Ops_Locale", loc);
        try { Session.ActualLocaleId = loc; } catch { }
    }

    [ExportMethod]
    public void CycleUserRole()
    {
        // Privilege escalation must never be passwordless: an elevated session drops back to Operator,
        // while Operator is routed to the 07 Ops Center where the PIN gate lives.
        if (_opsService == null) return;
        if (!string.Equals(_opsService.CurrentRole, "Operator", StringComparison.OrdinalIgnoreCase))
        {
            _opsService.SwitchRole("Operator", "");
            SetUiString("Ops_CurrentRole", _opsService.CurrentRole);
        }
        else
        {
            SwitchOptixScreenByKey("Screen07_NodeId", 6);
            _opsService.RecordAudit("RoleEscalationRequested", "Operator 请求提权，已转入 07 运维中心 PIN 校验");
        }
    }

    [ExportMethod]
    public void AckAllAlarms()
    {
        _opsService?.AckAllAlarms();
        SyncOpsStateToUi();
    }

    [ExportMethod]
    public void ResetPenWearMileage()
    {
        _opsService?.ResetPenWearMileage();
        SyncOpsStateToUi();
    }

    [ExportMethod]
    public void ToggleFaultCommLoss()
    {
        _faultInjectCommLoss = !_faultInjectCommLoss;
        WritePlcVar("HMI_CommLost", _faultInjectCommLoss);
        if (_faultInjectCommLoss)
        {
            WritePlcVar("HMI_JogZDown", false);
            WritePlcVar("HMI_JogZUp", false);
        }
        _opsService?.RecordAudit("FaultInject", _faultInjectCommLoss ? "演练注入：ALM-04 通信看门狗超时" : "演练恢复：通信心跳恢复正常");
        SyncOpsStateToUi();
    }

    [ExportMethod]
    public void ToggleFaultAxisError()
    {
        _faultInjectAxisErr = !_faultInjectAxisErr;
        WritePlcVar("HMI_ErrID1", _faultInjectAxisErr ? 4100 : 0);
        WritePlcVar("HMI_CanStart", !_faultInjectAxisErr && !_faultInjectCommLoss && !IsEStopActive());
        _opsService?.RecordAudit("FaultInject", _faultInjectAxisErr ? "演练注入：ALM-02 X 轴报错 (16#1004)" : "演练恢复：三轴 ErrorID 已复位");
        SyncOpsStateToUi();
    }

    [ExportMethod]
    public void ToggleHold()
    {
        bool next = !ReadBool("HMI_Hold");
        WritePlcVar("HMI_Hold", next);
        _opsService?.RecordAudit("ToggleHold", next ? "触发作业暂停 (HOLD)" : "触发断点续写 (RESUME)");
    }

    [ExportMethod]
    public void ToggleDryRun()
    {
        bool next = !ReadBool("HMI_DryRun");
        WritePlcVar("HMI_DryRun", next);
        _opsService?.RecordAudit("ToggleDryRun", next ? "启用空跑验证 (Dry Run)" : "关闭空跑验证");
    }

    [ExportMethod]
    public void ToggleSingleStep()
    {
        bool next = !ReadBool("HMI_SingleStep");
        WritePlcVar("HMI_SingleStep", next);
        _opsService?.RecordAudit("ToggleSingleStep", next ? "启用单步模式 (Single-Block)" : "关闭单步模式");
    }

    // =========================================================================
    // Three-Point Bed Leveling Teach & Plane Fitting (ADR-0009, Native Optix Only)
    // =========================================================================
    [ExportMethod]
    public void RecordBedLevelPoint()
    {
        EnsureFolders();
        float x = ReadFloat("HMI_ActPos1");
        float y = ReadFloat("HMI_ActPos2");
        float z = ReadFloat("HMI_ZCurPos");

        if (_bedLevelPts.Count >= 3) _bedLevelPts.Clear();
        _bedLevelPts.Add((x, y, z));

        if (_bedLevelPts.Count < 3)
        {
            string msg = $"已记调平点 {_bedLevelPts.Count}/3 ({x:F1}, {y:F1}, {z:F2})";
            SetUiString("BedLvl_StatusText", msg);
            _opsService?.RecordAudit("BedLevelPoint", msg);
            return;
        }

        // Solve tilted plane Z(x, y) = z0 + a*x + b*y from 3 recorded points
        var p1 = _bedLevelPts[0];
        var p2 = _bedLevelPts[1];
        var p3 = _bedLevelPts[2];
        float det = (p2.x - p1.x) * (p3.y - p1.y) - (p3.x - p1.x) * (p2.y - p1.y);
        if (Math.Abs(det) < 10.0f)
        {
            _bedLevelPts.Clear();
            SetUiString("BedLvl_StatusText", "3 点共线或过近，请分散纸面三角重测");
            _opsService?.RecordAudit("BedLevelRejected", $"3 点共线 det={det:F2}");
            return;
        }

        float slopeX = ((p2.z - p1.z) * (p3.y - p1.y) - (p3.z - p1.z) * (p2.y - p1.y)) / det;
        float slopeY = ((p2.x - p1.x) * (p3.z - p1.z) - (p3.x - p1.x) * (p2.z - p1.z)) / det;
        slopeX = Math.Clamp(slopeX, -0.03125f, 0.03125f);
        slopeY = Math.Clamp(slopeY, -0.04166f, 0.04166f);

        WritePlcVar("HMI_BedSlopeX", slopeX);
        WritePlcVar("HMI_BedSlopeY", slopeY);
        WritePlcVar("HMI_BedLvlEnable", true);

        string doneMsg = $"3/3 拟合完成 · ax={slopeX:F4}, by={slopeY:F4}";
        SetUiString("BedLvl_StatusText", doneMsg);
        _opsService?.RecordAudit("BedLevelFitted", doneMsg);
    }

    [ExportMethod]
    public void ToggleBedLeveling()
    {
        bool next = !ReadBool("HMI_BedLvlEnable");
        WritePlcVar("HMI_BedLvlEnable", next);
        SetUiString("BedLvl_StatusText", next ? "三点平面调平：已启用" : "三点平面调平：已关闭");
        _opsService?.RecordAudit("ToggleBedLeveling", next ? "启用三点平面调平" : "关闭三点平面调平");
    }

    [ExportMethod]
    public void ResetBedLeveling()
    {
        _bedLevelPts.Clear();
        WritePlcVar("HMI_BedSlopeX", 0.0f);
        WritePlcVar("HMI_BedSlopeY", 0.0f);
        WritePlcVar("HMI_BedLvlEnable", false);
        SetUiString("BedLvl_StatusText", "调平已清零 (0/3 点)");
        _opsService?.RecordAudit("ResetBedLeveling", "清零三点平面调平斜率");
    }

    // =========================================================================
    // Chunked Batch Atomic Handshake & 500ms Heartbeat Monitor
    // =========================================================================
    private int WriteBatchToPlc(List<TrajectoryNode> chunk, bool isLast)
    {
        var dynX    = new float[AiWriterEngine.MaxPlcNodes];
        var dynY    = new float[AiWriterEngine.MaxPlcNodes];
        var dynPen  = new bool[AiWriterEngine.MaxPlcNodes];
        var dynDiag = new bool[AiWriterEngine.MaxPlcNodes];

        int crc = 0;
        for (int i = 0; i < chunk.Count && i < AiWriterEngine.MaxPlcNodes; i++)
        {
            // Quantize to the 0.1 mm grid so PLC-side REAL->DINT checksum is bit-exact regardless of rounding semantics
            float x = (float)Math.Round(Math.Clamp(chunk[i].X, 0f, 80f), 1);
            float y = (float)Math.Round(Math.Clamp(chunk[i].Y, 0f, 60f), 1);
            dynX[i]    = x;
            dynY[i]    = y;
            dynPen[i]  = chunk[i].Pen;
            dynDiag[i] = chunk[i].Diag;

            crc += (int)(x * 10.0f + 0.25f) + (int)(y * 10.0f + 0.25f);
            if (chunk[i].Pen)  crc += 3;
            if (chunk[i].Diag) crc += 7;
        }

        int seq = Interlocked.Increment(ref _dynSeqCounter);
        WritePlcVar("HMI_DynX", dynX);
        WritePlcVar("HMI_DynY", dynY);
        WritePlcVar("HMI_DynPen", dynPen);
        WritePlcVar("HMI_DynDiag", dynDiag);
        WritePlcVar("HMI_DynCount", chunk.Count);
        WritePlcVar("HMI_DynIsLast", isLast);
        WritePlcVar("HMI_DynCrc", crc);
        WritePlcVar("HMI_DynSeq", seq);
        return seq;
    }

    private async Task StreamRemainingBatchesToPlcAsync(List<List<TrajectoryNode>> batches, CancellationToken ct)
    {
        for (int b = 1; b < batches.Count && !ct.IsCancellationRequested; b++)
        {
            while (!ct.IsCancellationRequested)
            {
                if (IsEStopActive()) return;
                int st = ReadInt("HMI_State");
                if (st == 0) return; // aborted
                if (st == 70 && !ReadBool("HMI_CommLost") && !ReadBool("HMI_Hold"))
                {
                    WriteBatchToPlc(batches[b], isLast: b == batches.Count - 1);
                    break;
                }
                await Task.Delay(80, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        bool hb = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                EnsureFolders();
                // Watchdog must be armed on the PLC side; the PLC default is FALSE, so assert it every cycle
                WritePlcVar("HMI_HbEnable", true);
                if (!_faultInjectCommLoss)
                {
                    hb = !hb;
                    WritePlcVar("HMI_Heartbeat", hb);
                }

                bool estop = IsEStopActive();
                int e1 = ReadInt("HMI_ErrID1"), e2 = ReadInt("HMI_ErrID2"), e3 = ReadInt("HMI_ErrID3");
                bool s1 = ReadBool("Status1"), s2 = ReadBool("Status2"), s3 = ReadBool("Status3");
                bool commLost = ReadBool("HMI_CommLost");
                bool zSoftHit = ReadBool("HMI_ZSoftLimitHit");
                bool zCalReady = ReadBool("HMI_ZCalReady");
                bool dynErr = ReadBool("HMI_DynErr");
                int hmiState = ReadInt("HMI_State");

                _opsService?.UpdateFromPlcTick(estop, e1, e2, e3, s1, s2, s3, commLost, zSoftHit, zCalReady, dynErr, hmiState);

                SetUiBool("Ops_AnyAxisError", e1 != 0 || e2 != 0 || e3 != 0);
                SetUiBool("Ops_AnyAxisDisabled", !(s1 && s2 && s3));
                SetUiBool("Ops_ZCalWarning", !zCalReady);
                SetUiBool("Ops_PenWearAlarm", _opsService?.IsPenWearAlarmActive ?? false);
                SyncOpsStateToUi();
            }
            catch { }

            try { await Task.Delay(500, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void SyncOpsStateToUi()
    {
        if (_opsService == null) return;
        int cnt = _opsService.ActiveAlarmCount;
        SetUiInt("Ops_ActiveAlarmCount", cnt);
        SetUiString("Ops_AlarmBadgeText", cnt > 0 ? $"● {cnt} 条活动报警" : "● 0 条活动报警");
        SetUiString("Ops_CurrentRole", _opsService.CurrentRole);
        SetUiString("Ops_Locale", _opsService.Locale);
    }

    // =========================================================================
    // F5 Dual-Mode Full-Fidelity Kinematic Simulator (ActPos + Hold/Dry/Step/Ov)
    // =========================================================================
    private async Task RunOfflineKinematicSimulationAsync(AiWritingPlan plan, CancellationToken parentCt)
    {
        CancelSimulation();
        _simCts = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
        var ct = _simCts.Token;
        _simActive = true;
        var sw = Stopwatch.StartNew();
        float totalPenDistMm = 0f;

        try
        {
            float zBottom = ReadBool("HMI_ZCalReady") ? ReadFloat("HMI_ZBottom") : -20.0f;
            float zUp = ReadBool("HMI_ZCalReady") ? ReadFloat("HMI_ZMid") : 0.0f;
            if (zUp <= zBottom + 1.0f) zUp = zBottom + 14.0f;

            float curX = ReadFloat("HMI_ActPos1");
            float curY = ReadFloat("HMI_ActPos2");
            float curZ = zUp;

            WritePlcVar("HMI_CanStart", false);
            WritePlcVar("HMI_State", 11);
            WritePlcVar("HMI_CurPen", false);
            WritePlcVar("HMI_ZCurPos", curZ);
            WritePlcVar("Pos3", curZ);
            WritePlcVar("HMI_ActPos3", curZ);
            SetUiString("AI_StatusText", $"F5 联动绘制「{plan.TextLabel}」中...");

            int total = plan.Nodes.Count;
            for (int i = 0; i < total && !ct.IsCancellationRequested; i++)
            {
                if (IsEStopActive()) break;

                // Pause / Hold loop (State 60): lift safely & freeze Idx until HMI_Hold clears
                while ((ReadBool("HMI_Hold") || ReadBool("HMI_CommLost")) && !ct.IsCancellationRequested && !IsEStopActive())
                {
                    WritePlcVar("HMI_State", 60);
                    WritePlcVar("HMI_CurPen", false);
                    curZ = zUp;
                    WritePlcVar("HMI_ZCurPos", curZ);
                    WritePlcVar("HMI_ActPos3", curZ);
                    await Task.Delay(80, ct).ConfigureAwait(false);
                }
                if (IsEStopActive()) break;

                var node = plan.Nodes[i];
                bool dryRun = ReadBool("HMI_DryRun");
                bool targetPen = node.Pen && !dryRun;
                int ovPct = Math.Clamp(ReadInt("HMI_SpeedOverride"), 25, 200);
                if (ovPct < 25) ovPct = 100;

                WritePlcVar("HMI_Idx", i + 1);
                WritePlcVar("HMI_Progress", (int)((i * 100.0) / Math.Max(1, total)));
                WritePlcVar("HMI_DiagActive", node.Diag);

                float bedComp = 0f;
                if (targetPen && ReadBool("HMI_BedLvlEnable"))
                {
                    bedComp = Math.Clamp(ReadFloat("HMI_BedSlopeX") * node.X + ReadFloat("HMI_BedSlopeY") * node.Y, -2.5f, 2.5f);
                }
                float targetZ = targetPen ? (zBottom + bedComp) : zUp;

                if (Math.Abs(targetZ - curZ) > 0.3f)
                {
                    WritePlcVar("HMI_State", 21);
                    const int zSteps = 7;
                    float z0 = curZ;
                    for (int s = 1; s <= zSteps && !ct.IsCancellationRequested; s++)
                    {
                        if (IsEStopActive()) break;
                        curZ = z0 + (targetZ - z0) * (s / (float)zSteps);
                        WritePlcVar("HMI_ZCurPos", curZ);
                        WritePlcVar("Pos3", curZ);
                        WritePlcVar("HMI_ActPos3", curZ);
                        await Task.Delay(22, ct).ConfigureAwait(false);
                    }
                }
                WritePlcVar("HMI_CurPen", targetPen);
                if (IsEStopActive()) break;

                // Target Pos1/2 set immediately (like real PLC), while HMI_ActPos1/2 interpolates smoothly!
                WritePlcVar("Pos1", node.X);
                WritePlcVar("Pos2", node.Y);
                WritePlcVar("HMI_State", node.Diag ? 31 : 30);

                float dist = (float)Math.Sqrt((node.X - curX) * (node.X - curX) + (node.Y - curY) * (node.Y - curY));
                if (targetPen) totalPenDistMm += dist;
                float speedMmPerSec = (targetPen ? 34.0f : 68.0f) * (ovPct / 100.0f);
                int xySteps = Math.Max(3, (int)Math.Ceiling((dist / Math.Max(5f, speedMmPerSec)) / 0.032f));
                float x0 = curX, y0 = curY;

                for (int s = 1; s <= xySteps && !ct.IsCancellationRequested; s++)
                {
                    if (IsEStopActive()) break;
                    float u = s / (float)xySteps;
                    curX = x0 + (node.X - x0) * u;
                    curY = y0 + (node.Y - y0) * u;
                    WritePlcVar("HMI_ActPos1", curX);
                    WritePlcVar("HMI_ActPos2", curY);
                    await Task.Delay(32, ct).ConfigureAwait(false);
                }

                // Single-Block auto-hold after each node
                if (ReadBool("HMI_SingleStep") && i + 1 < total)
                {
                    WritePlcVar("HMI_Hold", true);
                }
            }

            bool aborted = IsEStopActive();
            WritePlcVar("HMI_CurPen", false);
            WritePlcVar("HMI_ZCurPos", zUp);
            WritePlcVar("Pos3", zUp);
            WritePlcVar("HMI_ActPos3", zUp);
            WritePlcVar("HMI_DiagActive", false);
            WritePlcVar("HMI_Hold", false);
            WritePlcVar("HMI_Progress", aborted ? 0 : 100);
            WritePlcVar("HMI_State", 0);
            WritePlcVar("HMI_CanStart", true);

            sw.Stop();
            _opsService?.RecordCompletedJob(
                plan.TextLabel, total, plan.StrokeCount, totalPenDistMm,
                (int)Math.Max(1, sw.Elapsed.TotalSeconds),
                aborted ? "中止" : "完成");

            SetUiString("AI_StatusText", aborted
                ? "已响应软中止 · 仿真停止"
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
        try { if (_listener != null && _listener.IsListening) _listener.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        try { _serverTask?.Wait(TimeSpan.FromMilliseconds(400)); } catch { }
        try { _monitorTask?.Wait(TimeSpan.FromMilliseconds(400)); } catch { }
        try { _cts?.Dispose(); } catch { }
        _listener = null;
        _serverTask = null;
        _monitorTask = null;
        _cts = null;
    }

    private static string ResolveWebRoot()
    {
        var uri = ResourceUri.FromProjectRelativePath("web").Uri;
        return !string.IsNullOrWhiteSpace(uri) ? Path.GetFullPath(uri) : Path.GetFullPath("web");
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { break; }
            catch (HttpListenerException) { break; }
            catch { continue; }

            _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
        }
    }

    private static bool IsTrustedLocalPost(HttpListenerRequest req)
    {
        string origin = req.Headers["Origin"];
        if (string.IsNullOrEmpty(origin)) return true; // local embedded Qt WebEngine / curl
        return origin.Equals("http://127.0.0.1:8765", StringComparison.OrdinalIgnoreCase)
            || origin.Equals("http://localhost:8765", StringComparison.OrdinalIgnoreCase);
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string method = req.HttpMethod?.ToUpperInvariant() ?? "GET";
        string rawPath = req.Url?.AbsolutePath ?? "/";

        try
        {
            if (method == "POST" && !IsTrustedLocalPost(req))
            {
                res.StatusCode = (int)HttpStatusCode.Forbidden;
                res.Close();
                return;
            }

            if (method == "GET" && string.Equals(rawPath, "/api/state", StringComparison.OrdinalIgnoreCase))
            {
                await WriteStateJsonAsync(res).ConfigureAwait(false);
                return;
            }
            if (method == "GET" && string.Equals(rawPath, "/api/twin/stream", StringComparison.OrdinalIgnoreCase))
            {
                await HandleTwinStateSseAsync(res, ct).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ui/jump", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string scr = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("screen", out var s)) scr = s.GetString() ?? ""; } catch { }
                bool ok = scr switch
                {
                    "02" => TryJump("Screen02_NodeId", 1),
                    "03" => TryJump("Screen03_NodeId", 2),
                    "06" => TryJump("Screen06_NodeId", 5),
                    "07" => TryJump("Screen07_NodeId", 6),
                    _ => false
                };
                if (ok) _opsService?.RecordAudit("ControlledJump", $"受控只读页面跳转 -> Screen {scr}");
                await WriteJsonAsync(res, new { ok, screen = scr }).ConfigureAwait(false);
                return;
            }

            // --- Ops Center Endpoints (V5.0) ---
            if (method == "GET" && string.Equals(rawPath, "/api/ops/dashboard", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _opsService.GetDashboardSnapshot()).ConfigureAwait(false);
                return;
            }
            if (method == "GET" && string.Equals(rawPath, "/api/ops/export-jobs.csv", StringComparison.OrdinalIgnoreCase))
            {
                byte[] csv = Encoding.UTF8.GetBytes(_opsService.ExportJobsCsv());
                res.StatusCode = (int)HttpStatusCode.OK;
                res.ContentType = "text/csv; charset=utf-8";
                res.Headers["Content-Disposition"] = "attachment; filename=micro850_jobs.csv";
                res.ContentLength64 = csv.Length;
                await res.OutputStream.WriteAsync(csv, 0, csv.Length).ConfigureAwait(false);
                res.Close();
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/ack-all", StringComparison.OrdinalIgnoreCase))
            {
                AckAllAlarms();
                await WriteJsonAsync(res, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/reset-pen", StringComparison.OrdinalIgnoreCase))
            {
                ResetPenWearMileage();
                await WriteJsonAsync(res, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/locale", StringComparison.OrdinalIgnoreCase))
            {
                ToggleLocale();
                await WriteJsonAsync(res, new { ok = true, locale = _opsService.Locale }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/role", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string role = "Operator", pin = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("role", out var rEl)) role = rEl.GetString() ?? "Operator";
                    if (doc.RootElement.TryGetProperty("pin", out var pEl)) pin = pEl.GetString() ?? "";
                }
                catch { }
                var (ok, curRole, msg) = _opsService.SwitchRole(role, pin);
                SetUiString("Ops_CurrentRole", curRole);
                await WriteJsonAsync(res, new { ok, role = curRole, message = msg }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/recipe/apply", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string id = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("id", out var iEl)) id = iEl.GetString() ?? ""; } catch { }
                var (ok, msg) = WebApplyRecipe(id);
                await WriteJsonAsync(res, new { ok, message = msg }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/fault", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string kind = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("kind", out var kEl)) kind = kEl.GetString() ?? ""; } catch { }
                var (ok, msg) = WebFaultDrill(kind);
                await WriteJsonAsync(res, new { ok, message = msg }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/runctrl", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string kind = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("kind", out var kEl)) kind = kEl.GetString() ?? ""; } catch { }
                var (ok, msg) = WebRunControl(kind);
                await WriteJsonAsync(res, new { ok, message = msg }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ops/ask-rag", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string alarmCode = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("alarmCode", out var aEl)) alarmCode = aEl.GetString() ?? ""; } catch { }
                _opsService.SetPendingRagPrompt(alarmCode);
                SwitchOptixScreenByKey("Screen06_NodeId", 5);
                await WriteJsonAsync(res, new { ok = true, message = $"已携带 {alarmCode} 上下文跳转至 06 RAG 助手" }).ConfigureAwait(false);
                return;
            }
            if (method == "GET" && string.Equals(rawPath, "/api/rag/pending-prompt", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, new { prompt = _opsService.ConsumePendingRagPrompt() }).ConfigureAwait(false);
                return;
            }

            // --- AI Writer Endpoints ---
            if (method == "GET" && string.Equals(rawPath, "/api/ai/config", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _aiEngine.GetMaskedConfigView()).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/config", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                _aiEngine.UpdateConfig(body);
                _opsService?.RecordAudit("UpdateLlmConfig", "更新大模型配置 (DPAPI 加密保存)");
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
            if (method == "POST" && string.Equals(rawPath, "/api/ai/clear-chat", StringComparison.OrdinalIgnoreCase))
            {
                _aiEngine.ClearConversation();
                await WriteJsonAsync(res, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/strokes", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string label = "手绘/矢量", mode = "custom";
                var strokes = new List<List<float[]>>();
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("label", out var l)) label = l.GetString() ?? label;
                    if (r.TryGetProperty("sourceMode", out var m)) mode = m.GetString() ?? mode;
                    if (r.TryGetProperty("strokes", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var stEl in arr.EnumerateArray())
                        {
                            if (stEl.ValueKind != JsonValueKind.Array) continue;
                            var st = new List<float[]>();
                            foreach (var ptEl in stEl.EnumerateArray())
                                if (ptEl.ValueKind == JsonValueKind.Array && ptEl.GetArrayLength() >= 2)
                                    st.Add(new[] { ptEl[0].GetSingle(), ptEl[1].GetSingle() });
                            if (st.Count >= 2) strokes.Add(st);
                        }
                    }
                }
                catch { }
                var plan = _aiEngine.CompileExternalStrokesPlan(label, mode, strokes);
                SyncUiStateFromPlan(plan, plan.IsSafe ? "候选轨迹校验通过" : "轨迹超出安全限制");
                await WriteJsonAsync(res, new { ok = plan.IsSafe, plan }).ConfigureAwait(false);
                return;
            }
            if (method == "GET" && string.Equals(rawPath, "/api/ai/queue", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _aiEngine.GetQueueAndHistory()).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/queue/enqueue", StringComparison.OrdinalIgnoreCase))
            {
                var (ok, message) = _aiEngine.EnqueuePendingPlan();
                await WriteJsonAsync(res, new { ok, message, state = _aiEngine.GetQueueAndHistory() }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/queue/load", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string planId = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("planId", out var p)) planId = p.GetString() ?? ""; } catch { }
                var plan = _aiEngine.LoadPlanById(planId);
                if (plan != null) SyncUiStateFromPlan(plan, $"已载入「{plan.TextLabel}」");
                await WriteJsonAsync(res, new { ok = plan != null, plan }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/queue/next", StringComparison.OrdinalIgnoreCase))
            {
                var plan = _aiEngine.PopNextQueuedPlan();
                if (plan != null) SyncUiStateFromPlan(plan, $"队列出队「{plan.TextLabel}」· 请点右侧确认下发");
                await WriteJsonAsync(res, new { ok = plan != null, plan, state = _aiEngine.GetQueueAndHistory() }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/ai/queue/clear", StringComparison.OrdinalIgnoreCase))
            {
                _aiEngine.ClearQueue();
                await WriteJsonAsync(res, new { ok = true, state = _aiEngine.GetQueueAndHistory() }).ConfigureAwait(false);
                return;
            }

            // --- RAG Endpoints ---
            if (method == "GET" && string.Equals(rawPath, "/api/rag/docs", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(res, _ragEngine.GetKnowledgeInventory()).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/search", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string query = ""; int topK = 4;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("query", out var q)) query = q.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("topK", out var k) && k.ValueKind == JsonValueKind.Number) topK = k.GetInt32();
                }
                catch { }
                await WriteJsonAsync(res, _ragEngine.Retrieve(query, topK, BuildLivePlcSnapshot())).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/upload", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string fileName = "", content = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("fileName", out var f)) fileName = f.GetString() ?? "";
                    if (doc.RootElement.TryGetProperty("content", out var c)) content = c.GetString() ?? "";
                }
                catch { }
                var (ok, message, chunksAdded, totalChunks) = _ragEngine.IngestCustomDocument(fileName, content);
                if (ok) _opsService?.RecordAudit("RagUpload", $"知识库热上传：{fileName} (+{chunksAdded} 块)");
                await WriteJsonAsync(res, new { ok, message, chunksAdded, totalChunks }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/delete", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string source = "";
                try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("source", out var s)) source = s.GetString() ?? ""; } catch { }
                var (ok, message) = _ragEngine.DeleteCustomDocument(source);
                if (ok) _opsService?.RecordAudit("RagDelete", $"移除自定义文档：{source}");
                await WriteJsonAsync(res, new { ok, message }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/chat", StringComparison.OrdinalIgnoreCase))
            {
                await HandleRagChatSseAsync(req, res, ct).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/clear-chat", StringComparison.OrdinalIgnoreCase))
            {
                _ragEngine.ClearHistory();
                await WriteJsonAsync(res, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (method == "POST" && string.Equals(rawPath, "/api/rag/pdf-upload", StringComparison.OrdinalIgnoreCase))
            {
                string body = await ReadBodyAsync(req).ConfigureAwait(false);
                string fileName = "manual.pdf", b64 = "";
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("fileName", out var f)) fileName = f.GetString() ?? fileName;
                    if (doc.RootElement.TryGetProperty("base64Pdf", out var b)) b64 = b.GetString() ?? "";
                }
                catch { }
                var (ok, message, chunksAdded, totalChunks) = _ragEngine.IngestPdfBase64(fileName, b64);
                if (ok) _opsService?.RecordAudit("RagPdfUpload", $"PDF 手册解析入库：{fileName} (+{chunksAdded} 块)");
                await WriteJsonAsync(res, new { ok, message, chunksAdded, totalChunks }).ConfigureAwait(false);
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

    private void SwitchOptixScreenByKey(string screenIdVarName, int tabIndex)
    {
        try
        {
            EnsureFolders();
            var idVar = _uiStateFolder?.GetVariable(screenIdVarName);
            var curScr = _uiStateFolder?.GetVariable("CurrentScreen");
            var activeTab = _uiStateFolder?.GetVariable("ActiveTab");
            if (idVar != null && curScr != null && idVar.Value.Value is NodeId nid && nid != NodeId.Empty)
            {
                curScr.Value = nid;
                if (activeTab != null) activeTab.Value = tabIndex;
            }
        }
        catch { }
    }

    private async Task HandleAiPlanSseAsync(HttpListenerRequest req, HttpListenerResponse res, CancellationToken ct)
    {
        string body = await ReadBodyAsync(req).ConfigureAwait(false);
        string prompt = "";
        try { using var doc = JsonDocument.Parse(body); if (doc.RootElement.TryGetProperty("prompt", out var p)) prompt = p.GetString() ?? ""; } catch { }

        res.StatusCode = (int)HttpStatusCode.OK;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.Headers["Cache-Control"] = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no";
        res.SendChunked = true;

        async Task SendEventAsync(string eventName, object dataObj)
        {
            string frame = $"event: {eventName}\ndata: {JsonSerializer.Serialize(dataObj, CamelJson)}\n\n";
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
        finally { try { res.Close(); } catch { } }
    }

    private async Task HandleRagChatSseAsync(HttpListenerRequest req, HttpListenerResponse res, CancellationToken ct)
    {
        string body = await ReadBodyAsync(req).ConfigureAwait(false);
        string query = "", imageDataUrl = "";
        bool includePlcState = true;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.TryGetProperty("query", out var q)) query = q.GetString() ?? "";
            if (r.TryGetProperty("imageDataUrl", out var img)) imageDataUrl = img.GetString() ?? "";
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
            string frame = $"event: {eventName}\ndata: {JsonSerializer.Serialize(dataObj, CamelJson)}\n\n";
            byte[] bytes = Encoding.UTF8.GetBytes(frame);
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            await res.OutputStream.FlushAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var snapshot = includePlcState ? BuildLivePlcSnapshot() : null;
            await _ragEngine.StreamRagAnswerAsync(
                query, imageDataUrl, includePlcState, _aiEngine.GetConfigSnapshot(), snapshot, SendEventAsync, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await SendEventAsync("error", new { message = ex.Message }).ConfigureAwait(false); } catch { }
        }
        finally { try { res.Close(); } catch { } }
    }

    private Dictionary<string, object> BuildLivePlcSnapshot()
    {
        EnsureFolders();
        return new Dictionary<string, object>
        {
            ["do18Ready"]       = ReadBool("DO_18"),
            ["hmiCanStart"]     = ReadBool("HMI_CanStart"),
            ["di21EStop"]       = IsEStopActive(),
            ["hmiState"]        = ReadInt("HMI_State"),
            ["hmiIdx"]          = ReadInt("HMI_Idx"),
            ["hmiProgress"]     = ReadInt("HMI_Progress"),
            ["hmiZCalReady"]    = ReadBool("HMI_ZCalReady"),
            ["hmiZCalCount"]    = ReadInt("HMI_ZCalCount"),
            ["hmiZBottom"]      = Math.Round(ReadFloat("HMI_ZBottom"), 2),
            ["hmiZMid"]         = Math.Round(ReadFloat("HMI_ZMid"), 2),
            ["hmiZTop"]         = Math.Round(ReadFloat("HMI_ZTop"), 2),
            ["hmiZCurPos"]      = Math.Round(ReadFloat("HMI_ZCurPos"), 2),
            ["actPos1"]         = Math.Round(ReadFloat("HMI_ActPos1"), 2),
            ["actPos2"]         = Math.Round(ReadFloat("HMI_ActPos2"), 2),
            ["actPos3"]         = Math.Round(ReadFloat("HMI_ActPos3"), 2),
            ["errIds"]          = $"{ReadInt("HMI_ErrID1")}/{ReadInt("HMI_ErrID2")}/{ReadInt("HMI_ErrID3")}",
            ["commLost"]        = ReadBool("HMI_CommLost"),
            ["zSoftLimitHit"]   = ReadBool("HMI_ZSoftLimitHit"),
            ["hold"]            = ReadBool("HMI_Hold"),
            ["dryRun"]          = ReadBool("HMI_DryRun"),
            ["speedOverride"]   = ReadInt("HMI_SpeedOverride"),
            ["statusAxes"]      = $"{ReadBool("Status1")}/{ReadBool("Status2")}/{ReadBool("Status3")}",
            ["activeAlarms"]    = _opsService?.ActiveAlarmCount ?? 0,
        };
    }

    private void SyncUiStateFromPlan(AiWritingPlan plan, string statusText)
    {
        EnsureFolders();
        if (plan == null)
        {
            SetUiBool("AI_PlanReady", false);
            SetUiString("AI_StatusText", statusText ?? "等待自然语言规划...");
            SetUiString("AI_NodeStrokeText", "节点：0 · 0 笔 (单包/分片)");
            SetUiString("AI_BoundsText", "范围：等待规划");
        }
        else
        {
            SetUiBool("AI_PlanReady", plan.IsSafe);
            SetUiString("AI_StatusText", statusText ?? "候选轨迹校验通过");
            SetUiString("AI_NodeStrokeText", $"节点：{plan.NodeCount} · {plan.StrokeCount} 笔 ({plan.BatchCount}批)");
            SetUiString("AI_BoundsText", $"范围：{plan.MinX:F0}~{plan.MaxX:F0} / {plan.MinY:F0}~{plan.MaxY:F0}");
        }
    }

    // =========================================================================
    // Web Safe-Write Gate (ADR-0012): the ONLY path through which HTTP may touch Model/PLC_Interface.
    //   1. Allowlist  : only the variables below can ever be written from the Web layer.
    //   2. Role       : every action declares a minimum RBAC role (Operator < Engineer < Admin).
    //   3. State      : "unsafe direction" actions additionally require an idle machine, no E-Stop,
    //                   no watchdog loss and no axis error.
    //   Motion triggers (HMI_StartDyn, Jog*, CalRecord/CalGoMid, Stop, Dyn* arrays) are NOT on the list:
    //   they remain exclusive to native Optix controls. Every grant and every denial is audited.
    // =========================================================================
    private static readonly HashSet<string> WebWriteAllowlist = new(StringComparer.Ordinal)
    {
        // run-control (safe-direction oriented)
        "HMI_Hold", "HMI_DryRun", "HMI_SingleStep",
        // recipe parameters (clamped below, applied only while idle)
        "HMI_SpeedOverride", "HMI_CharW", "HMI_CharH", "HMI_CharGap", "HMI_T_XY_ms", "HMI_T_Z_ms", "HMI_BedLvlEnable",
        // fault drill mirrors (Engineer + idle only)
        "HMI_CommLost", "HMI_ErrID1",
    };

    private bool MachineIdleAndHealthy() =>
        ReadInt("HMI_State") == 0 && !_simActive && !IsEStopActive() && !ReadBool("HMI_CommLost")
        && ReadInt("HMI_ErrID1") == 0 && ReadInt("HMI_ErrID2") == 0 && ReadInt("HMI_ErrID3") == 0;

    private bool Authorize(string action, string minRole, bool requireIdleHealthy, out string reason)
    {
        reason = "";
        if (_opsService == null || !_opsService.HasMinRole(minRole))
        {
            reason = $"权限不足：需要 {minRole} 或更高角色（当前 {_opsService?.CurrentRole ?? "-"}）";
        }
        else if (requireIdleHealthy && !MachineIdleAndHealthy())
        {
            reason = "拒绝：仅在设备空闲且无急停/通信丢失/轴报警时允许";
        }
        if (reason.Length > 0)
            _opsService?.RecordAudit("WebWriteDenied", $"{action} · {reason}");
        return reason.Length == 0;
    }

    private bool WebPlcWrite(string name, object val)
    {
        if (!WebWriteAllowlist.Contains(name))
        {
            _opsService?.RecordAudit("WebWriteDenied", $"变量 {name} 不在 Web 写白名单内");
            return false;
        }
        WritePlcVar(name, val);
        return true;
    }

    private (bool ok, string msg) WebRunControl(string kind)
    {
        string reason;
        switch (kind)
        {
            case "hold":
            {
                bool cur = ReadBool("HMI_Hold");
                if (!cur) // PAUSE is always the safe direction
                {
                    if (!Authorize("Hold", "Operator", false, out reason)) return (false, reason);
                    WebPlcWrite("HMI_Hold", true);
                    _opsService?.RecordAudit("WebRunControl", "触发作业暂停 (HOLD)");
                    return (true, "已暂停 (HOLD)");
                }
                // RESUME restarts motion -> must be healthy
                if (!Authorize("Resume", "Operator", false, out reason)) return (false, reason);
                if (IsEStopActive() || ReadBool("HMI_CommLost") || ReadInt("HMI_ErrID1") != 0 || ReadInt("HMI_ErrID2") != 0 || ReadInt("HMI_ErrID3") != 0)
                {
                    _opsService?.RecordAudit("WebWriteDenied", "Resume · 急停/通信丢失/轴报警未清除");
                    return (false, "拒绝续写：急停、通信丢失或轴报警尚未清除");
                }
                WebPlcWrite("HMI_Hold", false);
                _opsService?.RecordAudit("WebRunControl", "触发断点续写 (RESUME)");
                return (true, "已继续 (RESUME)");
            }
            case "dryrun":
            {
                bool next = !ReadBool("HMI_DryRun");
                // enabling dry-run is safe anytime; switching back to real pen contact needs an idle, healthy machine
                if (!Authorize("DryRun", "Operator", !next, out reason)) return (false, reason);
                WebPlcWrite("HMI_DryRun", next);
                _opsService?.RecordAudit("WebRunControl", next ? "启用空跑验证" : "关闭空跑验证");
                return (true, next ? "空跑验证：开" : "空跑验证：关");
            }
            case "singlestep":
            {
                bool next = !ReadBool("HMI_SingleStep");
                if (!Authorize("SingleStep", "Operator", false, out reason)) return (false, reason);
                WebPlcWrite("HMI_SingleStep", next);
                _opsService?.RecordAudit("WebRunControl", next ? "启用单步模式" : "关闭单步模式");
                return (true, next ? "单步模式：开" : "单步模式：关");
            }
        }
        return (false, "未知运行控制指令");
    }

    private (bool ok, string msg) WebApplyRecipe(string id)
    {
        if (!Authorize("ApplyRecipe", "Engineer", true, out var reason)) return (false, reason);
        var (ok, msg, rec) = _opsService.ApplyRecipe(id);
        if (!ok || rec == null) return (false, msg);

        WebPlcWrite("HMI_CharW",         Math.Clamp(rec.CharW, 4f, 20f));
        WebPlcWrite("HMI_CharH",         Math.Clamp(rec.CharH, 8f, 40f));
        WebPlcWrite("HMI_CharGap",       Math.Clamp(rec.CharGap, 1f, 10f));
        WebPlcWrite("HMI_SpeedOverride", Math.Clamp(rec.SpeedOverride, 25, 200));
        WebPlcWrite("HMI_T_XY_ms",       Math.Clamp(rec.TxyMs, 50, 3000));
        WebPlcWrite("HMI_T_Z_ms",        Math.Clamp(rec.TzMs, 100, 5000));
        WebPlcWrite("HMI_BedLvlEnable",  rec.BedLvlEnable);
        return (true, msg);
    }

    private (bool ok, string msg) WebFaultDrill(string kind)
    {
        if (!Authorize("FaultDrill", "Engineer", true, out var reason))
        {
            // allow clearing an already-injected drill fault even if the machine is now "unhealthy" because of it
            bool clearing = (kind == "comm" && _faultInjectCommLoss) || (kind == "axis" && _faultInjectAxisErr);
            if (!(clearing && _opsService != null && _opsService.HasMinRole("Engineer"))) return (false, reason);
        }
        if (kind == "comm")
        {
            _faultInjectCommLoss = !_faultInjectCommLoss;
            WebPlcWrite("HMI_CommLost", _faultInjectCommLoss);
            _opsService?.RecordAudit("FaultDrill", _faultInjectCommLoss ? "演练注入：ALM-04 通信看门狗超时（停发心跳）" : "演练恢复：通信心跳恢复");
            return (true, _faultInjectCommLoss ? "已注入 ALM-04 通信断线" : "已恢复通信心跳");
        }
        if (kind == "axis")
        {
            _faultInjectAxisErr = !_faultInjectAxisErr;
            WebPlcWrite("HMI_ErrID1", _faultInjectAxisErr ? 4100 : 0);
            _opsService?.RecordAudit("FaultDrill", _faultInjectAxisErr ? "演练注入：ALM-02 X 轴报错 (16#1004)" : "演练恢复：轴报警已复位");
            return (true, _faultInjectAxisErr ? "已注入 ALM-02 轴报错" : "已复位轴报警");
        }
        return (false, "未知演练类型");
    }

    private bool TryJump(string screenIdVarName, int tabIndex)
    {
        SwitchOptixScreenByKey(screenIdVarName, tabIndex);
        return true;
    }

    private async Task HandleTwinStateSseAsync(HttpListenerResponse res, CancellationToken ct)
    {
        res.StatusCode = (int)HttpStatusCode.OK;
        res.ContentType = "text/event-stream; charset=utf-8";
        res.Headers["Cache-Control"] = "no-cache";
        res.Headers["X-Accel-Buffering"] = "no";
        res.SendChunked = true;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var payload = BuildStatePayload();
                string frame = $"event: state\ndata: {JsonSerializer.Serialize(payload, CamelJson)}\n\n";
                byte[] bytes = Encoding.UTF8.GetBytes(frame);
                await res.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
                await res.OutputStream.FlushAsync(ct).ConfigureAwait(false);

                int delayMs = (ReadInt("HMI_State") != 0 || _simActive) ? 33 : 320;
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
        catch { }
        finally { try { res.Close(); } catch { } }
    }

    private object BuildStatePayload()
    {
        EnsureFolders();
        var pending = _aiEngine?.GetPendingPlan();
        return new
        {
            pos1             = ReadFloat("Pos1"),
            pos2             = ReadFloat("Pos2"),
            pos3             = ReadFloat("Pos3"),
            actPos1          = ReadFloat("HMI_ActPos1"),
            actPos2          = ReadFloat("HMI_ActPos2"),
            actPos3          = ReadFloat("HMI_ActPos3"),
            errId1           = ReadInt("HMI_ErrID1"),
            errId2           = ReadInt("HMI_ErrID2"),
            errId3           = ReadInt("HMI_ErrID3"),
            hmiZCurPos       = ReadFloat("HMI_ZCurPos"),
            hmiZBottom       = ReadFloat("HMI_ZBottom"),
            hmiZMid          = ReadFloat("HMI_ZMid"),
            hmiZTop          = ReadFloat("HMI_ZTop"),
            hmiCurPen        = ReadBool("HMI_CurPen"),
            speed1           = ReadFloat("speed1"),
            speed2           = ReadFloat("speed2"),
            hmiState         = ReadInt("HMI_State"),
            hmiIdx           = ReadInt("HMI_Idx"),
            hmiProgress      = ReadFloat("HMI_Progress"),
            hmiCanStart      = ReadBool("HMI_CanStart"),
            hmiZCalReady     = ReadBool("HMI_ZCalReady"),
            hmiDiagActive    = ReadBool("HMI_DiagActive"),
            hmiCommLost      = ReadBool("HMI_CommLost"),
            hmiZSoftLimitHit = ReadBool("HMI_ZSoftLimitHit"),
            hmiBedLvlEnable  = ReadBool("HMI_BedLvlEnable"),
            hmiHold          = ReadBool("HMI_Hold"),
            hmiSingleStep    = ReadBool("HMI_SingleStep"),
            hmiDryRun        = ReadBool("HMI_DryRun"),
            hmiSpeedOverride = ReadInt("HMI_SpeedOverride"),
            do18             = ReadBool("DO_18"),
            aiPlanReady      = pending != null && pending.IsSafe,
            aiSimActive      = _simActive,
            locale           = _opsService?.Locale ?? "zh-CN",
            role             = _opsService?.CurrentRole ?? "Operator",
            activeAlarmCount = _opsService?.ActiveAlarmCount ?? 0,
        };
    }

    private async Task WriteStateJsonAsync(HttpListenerResponse res)
    {
        await WriteJsonAsync(res, BuildStatePayload()).ConfigureAwait(false);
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
        if (string.IsNullOrEmpty(relPath)) relPath = "index.html";

        string fullRoot = Path.GetFullPath(_webRoot);
        string candidate = Path.GetFullPath(Path.Combine(fullRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));

        string fn = Path.GetFileName(candidate);
        if (string.Equals(fn, "llm_config.json", StringComparison.OrdinalIgnoreCase)
            || fn.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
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
        try { var v = _plcFolder?.GetVariable(name); if (v != null) v.Value = new UAValue(val); } catch { }
    }

    private void SetUiString(string name, string val)
    {
        try { var v = _uiStateFolder?.GetVariable(name); if (v != null) v.Value = val; } catch { }
    }

    private void SetUiBool(string name, bool val)
    {
        try { var v = _uiStateFolder?.GetVariable(name); if (v != null) v.Value = val; } catch { }
    }

    private void SetUiInt(string name, int val)
    {
        try { var v = _uiStateFolder?.GetVariable(name); if (v != null) v.Value = val; } catch { }
    }

    private float ReadFloat(string name)
    {
        try { var v = _plcFolder?.GetVariable(name); return v != null ? Convert.ToSingle(v.Value.Value) : 0f; }
        catch { return 0f; }
    }

    private int ReadInt(string name)
    {
        try { var v = _plcFolder?.GetVariable(name); return v != null ? Convert.ToInt32(v.Value.Value) : 0; }
        catch { return 0; }
    }

    private bool ReadBool(string name)
    {
        try { var v = _plcFolder?.GetVariable(name); return v != null && Convert.ToBoolean(v.Value.Value); }
        catch { return false; }
    }
}
