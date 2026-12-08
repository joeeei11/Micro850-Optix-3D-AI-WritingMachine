#region Using directives
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Store;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
#endregion

public sealed class OpsAlarmRecord
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Severity { get; set; } = "中";
    public string Source { get; set; } = "";
    public bool Active { get; set; }
    public bool Acknowledged { get; set; }
    public string LastTriggeredAt { get; set; } = "";
    public string Detail { get; set; } = "";
    public string RagPrompt { get; set; } = "";
}

public sealed class OpsRecipeItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PenType { get; set; } = "";
    public float CharW { get; set; } = 10.0f;
    public float CharH { get; set; } = 20.0f;
    public float CharGap { get; set; } = 3.0f;
    public int SpeedOverride { get; set; } = 100;
    public int TxyMs { get; set; } = 400;
    public int TzMs { get; set; } = 1500;
    public float ZBottom { get; set; } = -18.0f;
    public bool BedLvlEnable { get; set; }
}

public sealed class OpsJobRecord
{
    public string Timestamp { get; set; } = "";
    public string Operator { get; set; } = "Operator";
    public string JobName { get; set; } = "";
    public int Nodes { get; set; }
    public int Strokes { get; set; }
    public float DistanceMm { get; set; }
    public int DurationSec { get; set; }
    public string Result { get; set; } = "完成";
}

public sealed class OpsAuditRecord
{
    public string Timestamp { get; set; } = "";
    public string Role { get; set; } = "Operator";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
}

/// <summary>
/// V5.0 Operations Telemetry, 8-Rule Alarm Engine, Pen-Wear Odometer,
/// Recipes, 3-Tier RBAC Session, and Audit Trail Service (ADR-0010).
/// Persists cleanly under ProjectFiles/web/data/ (gitignored).
/// </summary>
public sealed class OpsTelemetryService
{
    public const float PenWearWarnThresholdMm = 5000.0f;
    public const int PenWearWarnThresholdStrokes = 500;

    // PINs are overridable per machine via environment variables; defaults are for lab demo only.
    private static readonly string EngineerPin = Environment.GetEnvironmentVariable("OPS_ENGINEER_PIN") ?? "1234";
    private static readonly string AdminPin    = Environment.GetEnvironmentVariable("OPS_ADMIN_PIN") ?? "8888";

    private readonly object _lock = new();
    private readonly string _dataDir;
    private readonly string _statePath;
    private readonly DateTime _bootUtc = DateTime.UtcNow;

    private string _currentRole = "Operator"; // Operator | Engineer | Admin
    private string _locale = "zh-CN";         // zh-CN | en-US
    private string _activeRecipeId = "rec_fineliner_05";
    private string _pendingRagAlarmPrompt = "";

    private int _completedJobs;
    private float _penMileageMm;
    private int _penStrokes;
    private double _runningSeconds;
    private DateTime _lastTickUtc = DateTime.UtcNow;

    private readonly List<OpsAlarmRecord> _alarms = new();
    private readonly List<OpsRecipeItem> _recipes = new();
    private readonly List<OpsJobRecord> _jobs = new();
    private readonly List<OpsAuditRecord> _audits = new();

    public OpsTelemetryService(string webRoot)
    {
        _dataDir = Path.Combine(webRoot, "data");
        _statePath = Path.Combine(_dataDir, "ops_telemetry.json");
        InitDefaultAlarms();
        InitDefaultRecipes();
        LoadPersistedState();
        RecordAudit("SystemStart", "V5.0 运维中心服务启动 (默认角色 Operator · zh-CN)");
    }

    public string CurrentRole { get { lock (_lock) return _currentRole; } }
    public string Locale { get { lock (_lock) return _locale; } }

    public int ActiveAlarmCount { get { lock (_lock) return _alarms.Count(a => a.Active); } }
    public bool IsPenWearAlarmActive
    {
        get { lock (_lock) return _penMileageMm >= PenWearWarnThresholdMm || _penStrokes >= PenWearWarnThresholdStrokes; }
    }

    public string ConsumePendingRagPrompt()
    {
        lock (_lock)
        {
            string p = _pendingRagAlarmPrompt;
            _pendingRagAlarmPrompt = "";
            return p;
        }
    }

    public void SetPendingRagPrompt(string alarmCode)
    {
        lock (_lock)
        {
            var alm = _alarms.FirstOrDefault(a => string.Equals(a.Code, alarmCode, StringComparison.OrdinalIgnoreCase));
            _pendingRagAlarmPrompt = alm != null
                ? alm.RagPrompt
                : $"请结合当前 Live PLC 工况排查报警 {alarmCode} 的原因与处理步骤。";
            RecordAuditUnlocked("AskRagFromAlarm", $"一键联动 RAG 诊断：{alarmCode}");
        }
    }

    public string ToggleLocale()
    {
        lock (_lock)
        {
            _locale = _locale == "zh-CN" ? "en-US" : "zh-CN";
            RecordAuditUnlocked("ToggleLocale", $"切换界面语言 -> {_locale}");
            SavePersistedStateUnlocked();
            return _locale;
        }
    }

    public (bool ok, string role, string message) SwitchRole(string targetRole, string pin)
    {
        lock (_lock)
        {
            targetRole = (targetRole ?? "Operator").Trim();
            if (string.Equals(targetRole, "Operator", StringComparison.OrdinalIgnoreCase))
            {
                _currentRole = "Operator";
                RecordAuditUnlocked("SwitchRole", "切换至 Operator (默认免密)");
                return (true, _currentRole, "已切换为操作员 (Operator)");
            }
            if (string.Equals(targetRole, "Engineer", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(pin) && pin == EngineerPin)
                {
                    _currentRole = "Engineer";
                    RecordAuditUnlocked("SwitchRole", "提权至 Engineer (工艺工程师)");
                    return (true, _currentRole, "已切换为工艺工程师 (Engineer)");
                }
                RecordAuditUnlocked("SwitchRoleDenied", "Engineer 提权失败：PIN 错误或为空");
                return (false, _currentRole, "Engineer PIN 错误");
            }
            if (string.Equals(targetRole, "Admin", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(pin) && pin == AdminPin)
                {
                    _currentRole = "Admin";
                    RecordAuditUnlocked("SwitchRole", "提权至 Admin (系统管理员)");
                    return (true, _currentRole, "已切换为系统管理员 (Admin)");
                }
                RecordAuditUnlocked("SwitchRoleDenied", "Admin 提权失败：PIN 错误或为空");
                return (false, _currentRole, "Admin PIN 错误");
            }
            return (false, _currentRole, $"未知角色：{targetRole}");
        }
    }

    public string CycleRoleForNativeButton()
    {
        lock (_lock)
        {
            _currentRole = _currentRole switch
            {
                "Operator" => "Engineer",
                "Engineer" => "Admin",
                _ => "Operator"
            };
            RecordAuditUnlocked("CycleRole", $"快捷切换角色 -> {_currentRole}");
            return _currentRole;
        }
    }

    public bool HasMinRole(string requiredRole)
    {
        int Rank(string r) => r switch
        {
            "Admin" => 3,
            "Engineer" => 2,
            _ => 1
        };
        lock (_lock) return Rank(_currentRole) >= Rank(requiredRole);
    }

    public void UpdateFromPlcTick(
        bool estop,
        int err1, int err2, int err3,
        bool st1, bool st2, bool st3,
        bool commLost,
        bool zSoftLimitHit,
        bool zCalReady,
        bool dynErr,
        int hmiState)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            double dt = Math.Max(0, Math.Min(2.0, (now - _lastTickUtc).TotalSeconds));
            _lastTickUtc = now;
            if (hmiState >= 11 && hmiState <= 32)
                _runningSeconds += dt;

            bool anyErr = err1 != 0 || err2 != 0 || err3 != 0;
            bool anyDis = !(st1 && st2 && st3);
            bool penWarn = _penMileageMm >= PenWearWarnThresholdMm || _penStrokes >= PenWearWarnThresholdStrokes;

            SetAlarmStateUnlocked("ALM-01", estop, estop ? "物理急停 DI-21 或 HMI 软中止激活" : "正常");
            SetAlarmStateUnlocked("ALM-02", anyErr, anyErr ? $"轴报警码 Err1={err1}, Err2={err2}, Err3={err3}" : "三轴无报警");
            SetAlarmStateUnlocked("ALM-03", anyDis, anyDis ? $"使能状态 {st1}/{st2}/{st3}" : "三轴使能正常");
            SetAlarmStateUnlocked("ALM-04", commLost, commLost ? "超过 1500ms 未收到心跳翻转，已清零点动位" : "通信心跳正常");
            SetAlarmStateUnlocked("ALM-05", zSoftLimitHit, zSoftLimitHit ? "Z 轴点动触及软件行程硬钳位" : "行程正常");
            SetAlarmStateUnlocked("ALM-06", !zCalReady, !zCalReady ? "Z 轴尚未完成 DI-27 归中标定" : "已标定就绪");
            SetAlarmStateUnlocked("ALM-07", dynErr, dynErr ? "动态轨迹原子 CRC 校验或分片续传失败" : "动态通道正常");
            SetAlarmStateUnlocked("ALM-08", penWarn, penWarn ? $"累计落笔 {_penMileageMm:F0}mm / {_penStrokes} 笔，建议换笔" : $"当前里程 {_penMileageMm:F0}mm");
        }
    }

    public void RecordCompletedJob(string jobName, int nodes, int strokes, float penDistanceMm, int durationSec, string result = "完成")
    {
        lock (_lock)
        {
            _completedJobs++;
            _penMileageMm += Math.Max(0f, penDistanceMm);
            _penStrokes += Math.Max(0, strokes);
            _jobs.Insert(0, new OpsJobRecord
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Operator = _currentRole,
                JobName = string.IsNullOrWhiteSpace(jobName) ? "自定义轨迹" : jobName,
                Nodes = nodes,
                Strokes = strokes,
                DistanceMm = (float)Math.Round(penDistanceMm, 1),
                DurationSec = Math.Max(1, durationSec),
                Result = result
            });
            if (_jobs.Count > 100) _jobs.RemoveRange(100, _jobs.Count - 100);
            RecordAuditUnlocked("JobCompleted", $"作业「{jobName}」{result} ({nodes}点/{strokes}笔/{penDistanceMm:F1}mm)");
            SavePersistedStateUnlocked();
        }
    }

    public void AckAllAlarms()
    {
        lock (_lock)
        {
            foreach (var a in _alarms)
                a.Acknowledged = true;
            RecordAuditUnlocked("AckAllAlarms", "确认全部工业报警");
            SavePersistedStateUnlocked();
        }
    }

    public void ResetPenWearMileage()
    {
        lock (_lock)
        {
            _penMileageMm = 0f;
            _penStrokes = 0;
            SetAlarmStateUnlocked("ALM-08", false, "已更换新笔芯，里程已归零");
            RecordAuditUnlocked("ResetPenWear", "更换笔芯并清零耗材里程");
            SavePersistedStateUnlocked();
        }
    }

    public void RecordAudit(string action, string detail)
    {
        lock (_lock)
        {
            RecordAuditUnlocked(action, detail);
            SavePersistedStateUnlocked();
        }
    }

    public OpsRecipeItem GetRecipe(string id)
    {
        lock (_lock) return _recipes.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public (bool ok, string message, OpsRecipeItem recipe) ApplyRecipe(string id)
    {
        lock (_lock)
        {
            var r = _recipes.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (r == null) return (false, "未找到指定工艺配方", null);
            _activeRecipeId = r.Id;
            RecordAuditUnlocked("ApplyRecipe", $"应用工艺配方「{r.Name}」(倍率 {r.SpeedOverride}%, Z_Bottom {r.ZBottom}mm)");
            SavePersistedStateUnlocked();
            return (true, $"已下发配方「{r.Name}」", r);
        }
    }

    public (bool ok, string message) SaveRecipe(OpsRecipeItem item)
    {
        if (!HasMinRole("Engineer"))
            return (false, "权限不足：保存配方需要 Engineer 或 Admin 角色");
        if (item == null || string.IsNullOrWhiteSpace(item.Name))
            return (false, "配方名称不能为空");

        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(item.Id))
                item.Id = "rec_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            int idx = _recipes.FindIndex(x => string.Equals(x.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _recipes[idx] = item;
            else _recipes.Add(item);
            RecordAuditUnlocked("SaveRecipe", $"保存工艺配方「{item.Name}」");
            SavePersistedStateUnlocked();
            return (true, $"已保存配方「{item.Name}」");
        }
    }

    public object GetDashboardSnapshot()
    {
        lock (_lock)
        {
            double uptimeSec = Math.Max(1.0, (DateTime.UtcNow - _bootUtc).TotalSeconds);
            double oeePct = Math.Min(99.9, Math.Max(0.0, (_runningSeconds / uptimeSec) * 100.0));

            int lifePct = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * (1.0 - _penMileageMm / PenWearWarnThresholdMm))));
            var activeRec = _recipes.FirstOrDefault(r => r.Id == _activeRecipeId) ?? _recipes.FirstOrDefault();

            return new
            {
                role = _currentRole,
                locale = _locale,
                activeAlarmCount = _alarms.Count(a => a.Active),
                unackedAlarmCount = _alarms.Count(a => a.Active && !a.Acknowledged),
                completedJobs = _completedJobs,
                penMileageMm = Math.Round(_penMileageMm, 1),
                penThresholdMm = PenWearWarnThresholdMm,
                penStrokes = _penStrokes,
                penLifePercent = lifePct,
                oeePercent = Math.Round(oeePct, 1),
                opcUaEndpoint = "opc.tcp://127.0.0.1:4840",
                activeRecipeId = _activeRecipeId,
                activeRecipeName = activeRec?.Name ?? "默认配方",
                alarms = _alarms.ToList(),
                recipes = _recipes.ToList(),
                jobs = _jobs.Take(30).ToList(),
                audits = _audits.Take(40).ToList()
            };
        }
    }

    public string ExportJobsCsv()
    {
        lock (_lock)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Timestamp,Operator,JobName,Nodes,Strokes,DistanceMm,DurationSec,Result");
            foreach (var j in _jobs)
                sb.AppendLine($"\"{j.Timestamp}\",\"{j.Operator}\",\"{j.JobName.Replace("\"", "'")}\",{j.Nodes},{j.Strokes},{j.DistanceMm},{j.DurationSec},\"{j.Result}\"");
            return sb.ToString();
        }
    }

    private void SetAlarmStateUnlocked(string code, bool active, string detail)
    {
        var alm = _alarms.FirstOrDefault(a => a.Code == code);
        if (alm == null) return;
        if (active && !alm.Active)
        {
            alm.LastTriggeredAt = DateTime.Now.ToString("HH:mm:ss");
            alm.Acknowledged = false;
            RecordAuditUnlocked("AlarmTriggered", $"{code} {alm.Name}: {detail}");
        }
        alm.Active = active;
        alm.Detail = detail;
    }

    private void RecordAuditUnlocked(string action, string detail)
    {
        _audits.Insert(0, new OpsAuditRecord
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Role = _currentRole,
            Action = action,
            Detail = detail
        });
        if (_audits.Count > 120) _audits.RemoveRange(120, _audits.Count - 120);
    }

    private void InitDefaultAlarms()
    {
        _alarms.Clear();
        _alarms.AddRange(new[]
        {
            new OpsAlarmRecord { Code = "ALM-01", Name = "物理急停 / 软中止触发", Severity = "高", Source = "DI-21 / HMI_Stop", RagPrompt = "当前触发了 ALM-01 急停或软中止，请结合 Live PLC 工况给出安全复位与恢复操作步骤。" },
            new OpsAlarmRecord { Code = "ALM-02", Name = "三轴伺服 / PTO 报错", Severity = "高", Source = "HMI_ErrID1..3", RagPrompt = "当前触发了 ALM-02 轴报错，请结合当前 HMI_ErrID1..3 与 Status1..3 分析故障原因及复位方法。" },
            new OpsAlarmRecord { Code = "ALM-03", Name = "伺服轴掉使能", Severity = "高", Source = "Status1..3", RagPrompt = "当前触发了 ALM-03 伺服掉使能，请检查 DI-19 上电置零流程与安全互锁条件。" },
            new OpsAlarmRecord { Code = "ALM-04", Name = "PLC↔HMI 通信看门狗超时", Severity = "高", Source = "HMI_CommLost", RagPrompt = "当前触发了 ALM-04 通信心跳看门狗超时，请解释看门狗保护动作以及如何排查 EtherNet/IP 断线。" },
            new OpsAlarmRecord { Code = "ALM-05", Name = "Z 轴点动触发软件行程限位", Severity = "中", Source = "HMI_ZSoftLimitHit", RagPrompt = "当前触发了 ALM-05 Z 轴点动软限位保护，请说明 Z 轴极性、软限位参数及恢复步骤。" },
            new OpsAlarmRecord { Code = "ALM-06", Name = "Z 轴尚未完成示教标定", Severity = "低", Source = "HMI_ZCalReady", RagPrompt = "当前提示 ALM-06 Z 轴未标定，请给出 DI-24~27 四键示教与三点平面调平的操作步骤。" },
            new OpsAlarmRecord { Code = "ALM-07", Name = "动态轨迹原子校验/分片异常", Severity = "中", Source = "HMI_DynErr", RagPrompt = "当前触发了 ALM-07 动态轨迹原子校验或分片续传异常，请说明 Seq/Crc/Ack 握手原理与排查建议。" },
            new OpsAlarmRecord { Code = "ALM-08", Name = "笔芯耗材寿命预警", Severity = "低", Source = "PenMileage", RagPrompt = "当前触发了 ALM-08 笔芯耗材寿命预警，请说明更换笔芯、重新对刀与里程归零的标准流程。" },
        });
    }

    private void InitDefaultRecipes()
    {
        _recipes.Clear();
        _recipes.AddRange(new[]
        {
            new OpsRecipeItem { Id = "rec_fineliner_05", Name = "0.5mm 针管笔 · 标准精写", PenType = "0.5mm 针管笔", CharW = 10f, CharH = 20f, CharGap = 3f, SpeedOverride = 100, TxyMs = 400, TzMs = 1500, ZBottom = -18.0f, BedLvlEnable = false },
            new OpsRecipeItem { Id = "rec_marker_10",    Name = "1.0mm 白板笔 · 高速演示", PenType = "1.0mm 白板笔", CharW = 12f, CharH = 22f, CharGap = 3.5f, SpeedOverride = 140, TxyMs = 250, TzMs = 1000, ZBottom = -17.5f, BedLvlEnable = false },
            new OpsRecipeItem { Id = "rec_calligraphy",  Name = "0.3mm 细字 · 调平精刻",   PenType = "0.3mm 细签字笔", CharW = 8f, CharH = 16f, CharGap = 2.5f, SpeedOverride = 75, TxyMs = 450, TzMs = 1600, ZBottom = -18.5f, BedLvlEnable = true },
        });
    }

    private sealed class PersistedOpsState
    {
        public int CompletedJobs { get; set; }
        public float PenMileageMm { get; set; }
        public int PenStrokes { get; set; }
        public string ActiveRecipeId { get; set; } = "rec_fineliner_05";
        public string Locale { get; set; } = "zh-CN";
        public List<OpsRecipeItem> Recipes { get; set; }
        public List<OpsJobRecord> Jobs { get; set; }
        public List<OpsAuditRecord> Audits { get; set; }
    }

    private void LoadPersistedState()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var s = JsonSerializer.Deserialize<PersistedOpsState>(File.ReadAllText(_statePath, Encoding.UTF8));
            if (s == null) return;
            _completedJobs = s.CompletedJobs;
            _penMileageMm = s.PenMileageMm;
            _penStrokes = s.PenStrokes;
            if (!string.IsNullOrWhiteSpace(s.ActiveRecipeId)) _activeRecipeId = s.ActiveRecipeId;
            if (!string.IsNullOrWhiteSpace(s.Locale)) _locale = s.Locale;
            if (s.Recipes != null && s.Recipes.Count > 0) { _recipes.Clear(); _recipes.AddRange(s.Recipes); }
            if (s.Jobs != null) { _jobs.Clear(); _jobs.AddRange(s.Jobs.Take(100)); }
            if (s.Audits != null) { _audits.Clear(); _audits.AddRange(s.Audits.Take(120)); }
        }
        catch { }
    }

    private void SavePersistedStateUnlocked()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            var s = new PersistedOpsState
            {
                CompletedJobs = _completedJobs,
                PenMileageMm = _penMileageMm,
                PenStrokes = _penStrokes,
                ActiveRecipeId = _activeRecipeId,
                Locale = _locale,
                Recipes = _recipes,
                Jobs = _jobs,
                Audits = _audits
            };
            File.WriteAllText(_statePath, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        catch { }
    }
}
