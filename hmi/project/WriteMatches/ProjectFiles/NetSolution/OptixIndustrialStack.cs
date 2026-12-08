#region Using directives
using System;
using System.Collections.Generic;
using System.Linq;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;
using FTOptix.Core;
using FTOptix.CoreBase;
using FTOptix.HMIProject;
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
using FTOptix.Store;
#endregion

/// <summary>
/// V5.0 Optix 1.4.0.938 Native Industrial Stack Builder (ADR-0010):
/// Configures Alarms (8 rules), SQLiteStore, RecipeSchema, DataLogger,
/// OPC UA Server, 3-Tier RBAC Users/Groups, and zh-CN / en-US LocalizationDictionary.
/// </summary>
public partial class GenerateHMI
{
    private void BuildIndustrialStack(
        Dictionary<string, IUAVariable> plc,
        Dictionary<string, IUAVariable> uiState)
    {
        // Each native module is isolated: a design-time API mismatch in one module (e.g. Recipe schema)
        // must never abort BuildLightHMI and leave the operator without a MainWindow.
        int ok = 0, failed = 0;
        void Step(string name, Action act)
        {
            try { act(); ok++; }
            catch (Exception ex)
            {
                failed++;
                Log.Warning(LogCat, $"[IndustrialStack] {name} skipped: {ex.Message}");
            }
        }

        SQLiteStore db = null;
        Step("Alarms",       () => BuildNativeAlarms(plc, uiState));
        Step("SQLiteStore",  () => db = BuildNativeSQLiteStore());
        Step("Recipes",      () => BuildNativeRecipes(db));
        Step("DataLogger",   () => BuildNativeDataLogger(db, plc));
        Step("OPCUAServer",  () => BuildNativeOpcUaServer());
        Step("RBAC",         () => BuildNativeRbacSecurity());
        Step("Localization", () => BuildLocalizationDictionary());
        Log.Info(LogCat, $"Optix V5.0 native industrial stack: {ok} module(s) built, {failed} skipped (see warnings).");
    }

    private void BuildNativeAlarms(
        Dictionary<string, IUAVariable> plc,
        Dictionary<string, IUAVariable> uiState)
    {
        var alarmsFolder = Project.Current.Get("Alarms");
        if (alarmsFolder == null) return;

        foreach (var child in alarmsFolder.Children.ToList())
            child.Delete();

        void AddDigitalAlarm(string browseName, string msg, ushort severity, IUAVariable triggerVar)
        {
            var alm = InformationModel.Make<DigitalAlarm>(browseName);
            alm.Message = msg;
            alm.Severity = severity;
            alm.NormalStateValue = 0;
            alm.AutoAcknowledge = false;
            alm.AutoConfirm = true;
            alm.Enabled = true;
            alarmsFolder.Add(alm);
            alm.InputValueVariable.SetDynamicLink(triggerVar, DynamicLinkMode.Read);
        }

        // 8 Core Industrial Alarm Rules (ADR-0010)
        AddDigitalAlarm("ALM01_EStopCycleStop", "ALM-01 物理急停 / 软中止触发 (DI-21 / HMI_Stop)", 900, plc["HMI_Stop"]);
        AddDigitalAlarm("ALM02_AxisPtoError",   "ALM-02 三轴伺服/PTO 报错 (HMI_ErrID1..3 <> 0)",   850, uiState["Ops_AnyAxisError"]);
        AddDigitalAlarm("ALM03_AxisDisabled",   "ALM-03 伺服轴掉使能 (Status1..3 = FALSE)",         800, uiState["Ops_AnyAxisDisabled"]);
        AddDigitalAlarm("ALM04_CommWatchdog",   "ALM-04 PLC<->HMI 通信看门狗超时 (HMI_CommLost)",   850, plc["HMI_CommLost"]);
        AddDigitalAlarm("ALM05_ZSoftLimit",     "ALM-05 Z 轴点动触发软件行程限位 (HMI_ZSoftLimitHit)", 600, plc["HMI_ZSoftLimitHit"]);
        AddDigitalAlarm("ALM06_ZNotCalibrated", "ALM-06 Z 轴未完成示教标定 (HMI_ZCalReady = FALSE)", 400, uiState["Ops_ZCalWarning"]);
        AddDigitalAlarm("ALM07_DynHandshakeErr","ALM-07 动态轨迹原子校验或分片续传异常 (HMI_DynErr)", 700, plc["HMI_DynErr"]);
        AddDigitalAlarm("ALM08_PenWearLimit",   "ALM-08 笔芯耗材里程超预警阈值 (建议更换笔芯)",       350, uiState["Ops_PenWearAlarm"]);
    }

    private SQLiteStore BuildNativeSQLiteStore()
    {
        var storesFolder = Project.Current.Get("DataStores");
        if (storesFolder == null) return null;

        var existing = storesFolder.Get("OpsHistorianDB");
        if (existing != null) existing.Delete();

        var db = InformationModel.Make<SQLiteStore>("OpsHistorianDB");
        db.Filename = "ops_historian";
        db.InMemory = false;
        storesFolder.Add(db);
        return db;
    }

    private void BuildNativeRecipes(SQLiteStore db)
    {
        var recipesFolder = Project.Current.Get("Recipes");
        var plcFolder = Project.Current.Get("Model/PLC_Interface");
        if (recipesFolder == null || plcFolder == null || db == null) return;

        var existing = recipesFolder.Get("WritingProcessRecipes");
        if (existing != null) existing.Delete();

        var schema = InformationModel.Make<RecipeSchema>("WritingProcessRecipes");
        schema.Store = db.NodeId;
        schema.TableName = "WritingRecipes";
        schema.TargetNode = plcFolder.NodeId;
        recipesFolder.Add(schema);
    }

    private void BuildNativeDataLogger(SQLiteStore db, Dictionary<string, IUAVariable> plc)
    {
        var loggersFolder = Project.Current.Get("Loggers");
        if (loggersFolder == null || db == null) return;

        var existing = loggersFolder.Get("AxisTelemetryLogger");
        if (existing != null) existing.Delete();

        var logger = InformationModel.Make<DataLogger>("AxisTelemetryLogger");
        logger.Store = db.NodeId;
        logger.TableName = "AxisTelemetry";
        logger.SamplingMode = SamplingMode.Periodic;
        logger.SamplingPeriod = 500;
        logger.LogLocalTime = true;
        loggersFolder.Add(logger);

        void AddLogVar(string name, IUAVariable src)
        {
            var v = InformationModel.MakeVariable<VariableToLog>(name, src.DataType);
            logger.VariablesToLog.Add(v);
            v.SetDynamicLink(src, DynamicLinkMode.Read);
        }

        AddLogVar("ActPos1",  plc["HMI_ActPos1"]);
        AddLogVar("ActPos2",  plc["HMI_ActPos2"]);
        AddLogVar("ActPos3",  plc["HMI_ActPos3"]);
        AddLogVar("State",    plc["HMI_State"]);
        AddLogVar("Progress", plc["HMI_Progress"]);
    }

    private void BuildNativeOpcUaServer()
    {
        var opcFolder = Project.Current.Get("OPC-UA");
        var modelFolder = Project.Current.Get("Model");
        if (opcFolder == null || modelFolder == null) return;

        var existing = opcFolder.Get("Micro850OpcUaServer");
        if (existing != null) existing.Delete();

        var srv = InformationModel.Make<OPCUAServer>("Micro850OpcUaServer");
        srv.EndpointURL = ResourceUri.FromUri("opc.tcp://127.0.0.1:4840");
        srv.AllowMultipleConnection = true;
        srv.ProductName = "Micro850 Writing Machine Optix V5";
        srv.ManufacturerName = "HNUST Automation Lab";
        srv.MinimumMessageSecurityMode = MessageSecurityMode.None;
        srv.MinimumSecurityPolicy = SecurityPolicy.None;
        opcFolder.Add(srv);

        var entry = InformationModel.Make<NodesToPublishConfigurationEntry>("PublishModelEntry");
        srv.NodesToPublish.Add(entry);
        var ptr = InformationModel.MakeVariable<NodePointer>("ModelRoot", OpcUa.DataTypes.NodeId);
        ptr.Value = modelFolder.NodeId;
        entry.Nodes.Add(ptr);
    }

    private void BuildNativeRbacSecurity()
    {
        var usersFolder = Project.Current.Get("Security/Users");
        var groupsFolder = Project.Current.Get("Security/Groups");
        if (usersFolder == null || groupsFolder == null) return;

        void EnsureGroup(string name)
        {
            if (groupsFolder.Get(name) == null)
                groupsFolder.Add(InformationModel.Make<Group>(name));
        }

        void EnsureUser(string name, string locale)
        {
            if (usersFolder.Get(name) == null)
            {
                var u = InformationModel.Make<User>(name);
                u.LocaleId = locale;
                usersFolder.Add(u);
            }
        }

        EnsureGroup("Operators");
        EnsureGroup("Engineers");
        EnsureGroup("Admins");

        EnsureUser("Operator", "zh-CN");
        EnsureUser("Engineer", "zh-CN");
        EnsureUser("Admin",    "zh-CN");
    }

    private void BuildLocalizationDictionary()
    {
        var dict = Project.Current.GetVariable("Translations/LocalizationDictionary1");
        if (dict == null) return;

        var entries = new string[,]
        {
            { "",               "en-US",                                      "zh-CN" },
            { "Tab01",          "01 Main",                                    "01 主监控" },
            { "Tab02",          "02 Z-Teach",                                 "02 Z 示教" },
            { "Tab03",          "03 Params/IO",                               "03 参数 I/O" },
            { "Tab04",          "04 3D Twin",                                 "04 3D 孪生" },
            { "Tab05",          "05 AI Writer",                               "05 AI 书写" },
            { "Tab06",          "06 RAG Help",                                "06 RAG 助手" },
            { "Tab07",          "07 Ops Center",                              "07 运维中心" },
            { "CycleStop",      "Cycle Stop (DI-21)",                         "软中止 STOP (DI-21)" },
            { "Header01",       "3-Axis Writing Machine · Micro850 HMI",      "三轴自动写字机 · Micro850 HMI" },
            { "Header02",       "Z-Axis Teach Calibration & Bed Leveling",    "Z 轴示教标定与三点平面调平" },
            { "Header03",       "Process Parameters & Hardware I/O",          "工艺参数设定与硬件 I/O 诊断" },
            { "Header04",       "3D Digital Twin · Real-Time Simulation",     "3D 数字孪生 · 十字滑台实时仿真" },
            { "Header05",       "AI Smart Writer · Multi-Source Workspace",   "AI 智能书写 · 自然语言路径规划" },
            { "Header06",       "RAG Industrial Assistant · Retrieve-First",  "RAG 工业知识库 · 先检索后回答" },
            { "Header07",       "Operations Center · Alarms / SQLite / RBAC", "运维中心 · 报警 / 配方 / 历史 / 权限" }
        };

        // Keep the declared ArrayDimensions in sync with the actual payload (rows x 3 columns)
        dict.ArrayDimensions = new uint[] { (uint)entries.GetLength(0), (uint)entries.GetLength(1) };
        dict.Value = new UAValue(entries);
    }
}
