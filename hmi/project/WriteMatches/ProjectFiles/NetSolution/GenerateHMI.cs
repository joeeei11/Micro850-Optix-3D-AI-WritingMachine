#region Using directives
using System;
using System.Collections.Generic;
using System.Linq;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;
using FTOptix.Core;
using FTOptix.CoreBase;
using OptixEventHandler = FTOptix.CoreBase.EventHandler;
using FTOptix.HMIProject;
using FTOptix.UI;
using FTOptix.NativeUI;
using FTOptix.NetLogic;
using FTOptix.CommunicationDriver;
using FTOptix.MicroController;
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Store;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
using MC = FTOptix.MicroController;
#endregion

/// <summary>
/// FactoryTalk Optix 1.4.0.938 DesignTimeNetLogic — Model-First Light Low-Saturation HMI Generator
/// for Rockwell Micro850 Three-Axis Writing Machine ("HNUST" + Legacy "中" + Z-Axis 4-Button Teach).
///
/// Golden Rule observed throughout: ATTACH FIRST, BIND SECOND — every UI widget and Converter is
/// attached to the live Project.Current tree BEFORE SetDynamicLink() is called, guaranteeing valid
/// OPC UA NodePaths inside ScreenTypes and MainWindow.
///
/// Usage in Optix Studio:
///   1. Right-click NetLogic/GenerateHMI -> BuildLightHMI
///        Builds Model/PLC_Interface (demo defaults) + 3 light 1024x600 screens; F5 preview ready!
///   2. Right-click NetLogic/GenerateHMI -> SetupOfflineMicro850AndBind
///        Offline-creates MicroControllerDriver (M800/Ethernet) + Micro850 station + all 57 real CIP tags
///        and binds Model/PLC_Interface 57/57 to real PLC tags (just update IPAddress when connecting PLC!).
///   3. Alternatively, after importing tags manually under CommDrivers -> BindModelToPLC
/// </summary>
public partial class GenerateHMI : BaseNetLogic
{
    private const string LogCat = "GenerateHMI";

    // Low-Saturation Light Industrial Palette (aligned with Figma light previews)
    private static readonly Color ColBg           = new Color(0xFFF1F4F8u);
    private static readonly Color ColCard         = new Color(0xFFFFFFFFu);
    private static readonly Color ColWell         = new Color(0xFFF6F8FBu);
    private static readonly Color ColTableHdr     = new Color(0xFFEEF2F7u);
    private static readonly Color ColBorder       = new Color(0xFFDCE3ECu);
    private static readonly Color ColTextPrimary  = new Color(0xFF1E293Bu);
    private static readonly Color ColTextSecond   = new Color(0xFF475569u);
    private static readonly Color ColTextMuted    = new Color(0xFF64748Bu);
    private static readonly Color ColWhite        = new Color(0xFFFFFFFFu);
    private static readonly Color ColTransparent  = new Color(0x00000000u);

    private static readonly Color ColBlue         = new Color(0xFF3B6E9Cu);
    private static readonly Color ColBlueDark     = new Color(0xFF244A6Eu);
    private static readonly Color ColBlueSoft     = new Color(0xFFEAF1F8u);
    private static readonly Color ColBlueBorder   = new Color(0xFFB8D0E6u);
    private static readonly Color ColBlueHalo     = new Color(0x403B6E9Cu);

    private static readonly Color ColGreen        = new Color(0xFF2F7D63u);
    private static readonly Color ColGreenSoft    = new Color(0xFFE7F4EEu);
    private static readonly Color ColGreenBorder  = new Color(0xFFA8D5C2u);
    private static readonly Color ColGreenHalo    = new Color(0x402F7D63u);

    private static readonly Color ColAmber        = new Color(0xFFA67328u);
    private static readonly Color ColAmberSoft    = new Color(0xFFFAF3E6u);
    private static readonly Color ColAmberBorder  = new Color(0xFFE6CFA3u);

    private static readonly Color ColRed          = new Color(0xFFC44D4Du);
    private static readonly Color ColRedDark      = new Color(0xFF9E3838u);
    private static readonly Color ColRedSoft      = new Color(0xFFFDECECu);
    private static readonly Color ColRedBorder    = new Color(0xFFE5B4B4u);

    // =========================================================================
    // [ExportMethod 1] BuildLightHMI — Model-First Full 3-Screen HMI Generation
    // =========================================================================
    [ExportMethod]
    public void BuildLightHMI()
    {
        try
        {
            Log.Info(LogCat, "=== Starting BuildLightHMI (Model-First 1024x600 Light Industrial HMI) ===");

            var plc = BuildPlcInterfaceModel();
            var uiState = BuildUiStateModel();

            var screensFolder = Project.Current.Get<Folder>("UI/Screens");
            if (screensFolder == null)
            {
                screensFolder = InformationModel.Make<Folder>("Screens");
                Project.Current.Get("UI").Add(screensFolder);
            }

            // Build all 7 Screen Types (V5.0: 01~07)
            var scrMain      = BuildScreen01Main(screensFolder, plc);
            var scrZCal      = BuildScreen02ZCal(screensFolder, plc, uiState);
            var scrParams    = BuildScreen03Params(screensFolder, plc);
            var scrTwin      = BuildScreen04DigitalTwin(screensFolder, plc);
            var scrAiWriter  = BuildScreen05AiWriter(screensFolder, plc, uiState, scrTwin.NodeId);
            var scrRagChat   = BuildScreen06RagChat(screensFolder);
            var scrOpsCenter = BuildScreen07OpsCenter(screensFolder);

            // Wire Screen01 quick-nav cards & persist Screen NodeIds for safe RAG/Alarm screen-jump
            WireScreen01QuickNav(scrMain, uiState, scrZCal.NodeId, scrParams.NodeId);
            uiState["Screen02_NodeId"].Value = scrZCal.NodeId;
            uiState["Screen03_NodeId"].Value = scrParams.NodeId;
            uiState["Screen06_NodeId"].Value = scrRagChat.NodeId;
            uiState["Screen07_NodeId"].Value = scrOpsCenter.NodeId;

            // Set default active screen to Screen01_Main
            uiState["CurrentScreen"].Value = scrMain.NodeId;
            uiState["ActiveTab"].Value = 0;

            // Build Optix V5.0 Native Industrial Stack (Alarms / SQLite / Recipes / DataLogger / OPC UA / RBAC / i18n)
            BuildIndustrialStack(plc, uiState);

            // Configure MainWindow (1024x600) with Top Alarm/Role/Locale/CycleStop Bar + PanelLoader + Bottom 7-Tab Bar
            BuildMainWindowV5(plc, uiState, scrMain, scrZCal, scrParams, scrTwin, scrAiWriter, scrRagChat, scrOpsCenter);

            Log.Info(LogCat, "=== BuildLightHMI (V5.0 7-Tab) completed successfully! Press F5 (Emulator) to preview immediately. ===");
        }
        catch (Exception ex)
        {
            Log.Error(LogCat, $"BuildLightHMI failed: {ex.Message}\n{ex.StackTrace}");
        }
    }

    // =========================================================================
    // [ExportMethod 2] BindModelToPLC — One-Click Re-Link Model -> Micro850 CIP
    // =========================================================================
    [ExportMethod]
    public void BindModelToPLC()
    {
        try
        {
            Log.Info(LogCat, "=== Starting BindModelToPLC (Auto-discovering CommDrivers tags) ===");

            var plcFolder = Project.Current.Get<Folder>("Model/PLC_Interface");
            if (plcFolder == null)
            {
                Log.Error(LogCat, "Model/PLC_Interface not found. Run BuildLightHMI() first.");
                return;
            }

            var commDrivers = Project.Current.Get("CommDrivers");
            if (commDrivers == null)
            {
                Log.Error(LogCat, "CommDrivers folder not found in project.");
                return;
            }

            var plcTagMap = new Dictionary<string, IUAVariable>(StringComparer.OrdinalIgnoreCase);
            CollectPlcTags(commDrivers, plcTagMap);

            if (plcTagMap.Count == 0)
            {
                Log.Warning(LogCat, "No PLC tags found under CommDrivers. Please add MicroControllerDriver or RAEtherNetIPDriver and import Micro850 tags first.");
                return;
            }

            Log.Info(LogCat, $"Discovered {plcTagMap.Count} PLC tag candidates under CommDrivers.");

            var aliasCandidates = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["Start_0"] = new[] { "Start.0", "Start/0", "Start_0", "Start[0]" },
                ["Next_0"]  = new[] { "Next.0",  "Next/0",  "Next_0",  "Next[0]" },
                ["DI_19"]   = new[] { "_IO_EM_DI_19", "DI_19" },
                ["DI_20"]   = new[] { "_IO_EM_DI_20", "DI_20" },
                ["DI_21"]   = new[] { "_IO_EM_DI_21", "DI_21" },
                ["DI_22"]   = new[] { "_IO_EM_DI_22", "DI_22" },
                ["DI_23"]   = new[] { "_IO_EM_DI_23", "DI_23" },
                ["DI_24"]   = new[] { "_IO_EM_DI_24", "DI_24" },
                ["DI_25"]   = new[] { "_IO_EM_DI_25", "DI_25" },
                ["DI_26"]   = new[] { "_IO_EM_DI_26", "DI_26" },
                ["DI_27"]   = new[] { "_IO_EM_DI_27", "DI_27" },
                ["DO_18"]   = new[] { "_IO_EM_DO_18", "DO_18" },
            };

            var readOnlySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "HMI_State", "HMI_Idx", "HMI_Progress", "HMI_CanStart", "HMI_CurPen", "HMI_DiagActive",
                "HMI_ZCalCount", "HMI_ZCalReady", "HMI_ZCurPos", "HMI_ZBottom", "HMI_ZTop", "HMI_ZMid",
                "HMI_FootprintX2", "HMI_FootprintY2",
                "HMI_ActPos1", "HMI_ActPos2", "HMI_ActPos3",
                "HMI_ErrID1", "HMI_ErrID2", "HMI_ErrID3",
                "HMI_CommLost", "HMI_ZSoftLimitHit", "HMI_DynAckSeq", "HMI_DynErr",
                "Pos1", "Pos2", "Pos3", "speed1", "speed2",
                "Status1", "Status2", "Status3", "Done1", "Done2", "Done3",
                "Next_0", "Stop",
                "DI_19", "DI_20", "DI_21", "DI_22", "DI_23", "DI_24", "DI_25", "DI_26", "DI_27", "DO_18"
            };

            int boundCount = 0;
            int totalCount = 0;
            var missing = new List<string>();

            foreach (var modelVar in plcFolder.Children.OfType<IUAVariable>())
            {
                totalCount++;
                string name = modelVar.BrowseName;
                IUAVariable matched = null;

                if (aliasCandidates.TryGetValue(name, out var candidates))
                {
                    foreach (var cand in candidates)
                    {
                        if (plcTagMap.TryGetValue(cand, out matched))
                            break;
                    }
                }
                else
                {
                    plcTagMap.TryGetValue(name, out matched);
                }

                if (matched != null)
                {
                    var mode = readOnlySet.Contains(name) ? DynamicLinkMode.Read : DynamicLinkMode.ReadWrite;
                    modelVar.ResetDynamicLink();
                    modelVar.SetDynamicLink(matched, mode);
                    boundCount++;
                }
                else
                {
                    missing.Add(name);
                }
            }

            Log.Info(LogCat, $"=== BindModelToPLC finished: Bound {boundCount}/{totalCount} tags. ===");
            if (missing.Count > 0)
                Log.Warning(LogCat, $"Unmatched Model tags ({missing.Count}): {string.Join(", ", missing)}");
        }
        catch (Exception ex)
        {
            Log.Error(LogCat, $"BindModelToPLC failed: {ex.Message}\n{ex.StackTrace}");
        }
    }

    // =========================================================================
    // [ExportMethod 3] SetupOfflineMicro850AndBind — Full Offline CIP Setup
    // =========================================================================
    [ExportMethod]
    public void SetupOfflineMicro850AndBind()
    {
        try
        {
            Log.Info(LogCat, "=== Starting SetupOfflineMicro850AndBind (Offline Micro850 CIP Driver + 57 Tags + Full Binding) ===");

            // If Model/PLC_Interface does not exist yet, build the complete HMI first so 1-click works end-to-end
            if (Project.Current.Get<Folder>("Model/PLC_Interface") == null)
            {
                Log.Info(LogCat, "Model/PLC_Interface not found — running BuildLightHMI() first...");
                BuildLightHMI();
            }

            var commDrivers = Project.Current.Get("CommDrivers");
            if (commDrivers == null)
                throw new InvalidOperationException("CommDrivers folder not found in project.");

            var existingDrv = commDrivers.Get("MicroControllerDriver");
            if (existingDrv != null)
                existingDrv.Delete();

            // 1. Create RA MicroController Driver (Micro800 / EtherNet/IP)
            var driver = InformationModel.Make<MC.Driver>("MicroControllerDriver");
            driver.ControllerType = MC.ControllerType.M800;
            driver.Protocol = MC.Protocol.Ethernet;
            commDrivers.Add(driver);

            // 2. Create Micro850 Station (default IP 192.168.1.10 — change to real PLC IP when connecting)
            var station = InformationModel.Make<MC.Station>("Micro850");
            station.IPAddress = "192.168.1.10";
            station.Timeout = 10000;
            station.MaxRetries = 3;
            driver.Add(station);

            var tagsFolder = station.Get<Folder>("Tags");
            if (tagsFolder == null)
            {
                tagsFolder = InformationModel.Make<Folder>("Tags");
                station.Add(tagsFolder);
            }

            void AddMcTag(string browseName, NodeId dataType, string symbolName = null, uint arrayLen = 0)
            {
                var tag = arrayLen > 0
                    ? InformationModel.MakeVariable<MC.Tag>(browseName, dataType, new uint[] { arrayLen })
                    : InformationModel.MakeVariable<MC.Tag>(browseName, dataType);
                tag.SymbolName = string.IsNullOrEmpty(symbolName) ? browseName : symbolName;
                if (arrayLen > 0)
                    tag.ArrayUpdateMode = TagArrayUpdateMode.Array;
                tagsFolder.Add(tag);
            }

            // --- 35 HMI_* Global Tags (aligned with Optix_GlobalVars.csv & Draw_HNUST.st) ---
            AddMcTag("HMI_StartHNUST",  OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_JogZDown",    OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_JogZUp",      OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_CalRecord",   OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_CalGoMid",    OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_Stop",        OpcUa.DataTypes.Boolean);

            AddMcTag("HMI_State",       OpcUa.DataTypes.Int32);
            AddMcTag("HMI_Idx",         OpcUa.DataTypes.Int32);
            AddMcTag("HMI_Progress",    OpcUa.DataTypes.Int32);
            AddMcTag("HMI_CanStart",    OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_CurPen",      OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_DiagActive",  OpcUa.DataTypes.Boolean);

            AddMcTag("HMI_ZCalCount",   OpcUa.DataTypes.Int32);
            AddMcTag("HMI_ZCalReady",   OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_ZCurPos",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZBottom",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZTop",        OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZMid",        OpcUa.DataTypes.Float);

            AddMcTag("HMI_OriginX",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_OriginY",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_CharW",       OpcUa.DataTypes.Float);
            AddMcTag("HMI_CharH",       OpcUa.DataTypes.Float);
            AddMcTag("HMI_CharGap",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZJogStep",    OpcUa.DataTypes.Float);

            AddMcTag("HMI_T_XY_ms",     OpcUa.DataTypes.Int32);
            AddMcTag("HMI_T_Z_ms",      OpcUa.DataTypes.Int32);
            AddMcTag("HMI_T_Gap_ms",    OpcUa.DataTypes.Int32);

            AddMcTag("HMI_FootprintX2", OpcUa.DataTypes.Float);
            AddMcTag("HMI_FootprintY2", OpcUa.DataTypes.Float);

            // --- 6 AI Dynamic Trajectory Channel Tags (ADR-0007, 100-node fixed parallel arrays) ---
            AddMcTag("HMI_StartDyn",    OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_DynCount",    OpcUa.DataTypes.Int32);
            AddMcTag("HMI_DynX",        OpcUa.DataTypes.Float,   null, 100);
            AddMcTag("HMI_DynY",        OpcUa.DataTypes.Float,   null, 100);
            AddMcTag("HMI_DynPen",      OpcUa.DataTypes.Boolean, null, 100);
            AddMcTag("HMI_DynDiag",     OpcUa.DataTypes.Boolean, null, 100);

            // --- 24 V5.0 PLC Engineering & Chunked Handshake Tags (ADR-0009) ---
            AddMcTag("HMI_ActPos1",       OpcUa.DataTypes.Float);
            AddMcTag("HMI_ActPos2",       OpcUa.DataTypes.Float);
            AddMcTag("HMI_ActPos3",       OpcUa.DataTypes.Float);
            AddMcTag("HMI_ErrID1",        OpcUa.DataTypes.Int32);
            AddMcTag("HMI_ErrID2",        OpcUa.DataTypes.Int32);
            AddMcTag("HMI_ErrID3",        OpcUa.DataTypes.Int32);
            AddMcTag("HMI_Heartbeat",     OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_HbEnable",      OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_CommLost",      OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_ZSoftMin",      OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZSoftMax",      OpcUa.DataTypes.Float);
            AddMcTag("HMI_ZSoftLimitHit", OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_BedLvlEnable",  OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_BedSlopeX",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_BedSlopeY",     OpcUa.DataTypes.Float);
            AddMcTag("HMI_Hold",          OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_SingleStep",    OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_DryRun",        OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_SpeedOverride", OpcUa.DataTypes.Int32);
            AddMcTag("HMI_DynSeq",        OpcUa.DataTypes.Int32);
            AddMcTag("HMI_DynCrc",        OpcUa.DataTypes.Int32);
            AddMcTag("HMI_DynIsLast",     OpcUa.DataTypes.Boolean);
            AddMcTag("HMI_DynAckSeq",     OpcUa.DataTypes.Int32);
            AddMcTag("HMI_DynErr",        OpcUa.DataTypes.Boolean);

            // --- 16 Existing Micro850 Global Tags (Main + Action) ---
            AddMcTag("Pos1",    OpcUa.DataTypes.Float);
            AddMcTag("Pos2",    OpcUa.DataTypes.Float);
            AddMcTag("Pos3",    OpcUa.DataTypes.Float);
            AddMcTag("speed1",  OpcUa.DataTypes.Float);
            AddMcTag("speed2",  OpcUa.DataTypes.Float);

            AddMcTag("Status1", OpcUa.DataTypes.Boolean);
            AddMcTag("Status2", OpcUa.DataTypes.Boolean);
            AddMcTag("Status3", OpcUa.DataTypes.Boolean);
            AddMcTag("Done1",   OpcUa.DataTypes.Boolean);
            AddMcTag("Done2",   OpcUa.DataTypes.Boolean);
            AddMcTag("Done3",   OpcUa.DataTypes.Boolean);

            AddMcTag("Start_0", OpcUa.DataTypes.Boolean, "Start.0");
            AddMcTag("Next_0",  OpcUa.DataTypes.Boolean, "Next.0");
            AddMcTag("Stop",    OpcUa.DataTypes.Boolean);
            AddMcTag("A1",      OpcUa.DataTypes.Boolean);
            AddMcTag("A2",      OpcUa.DataTypes.Boolean);
            AddMcTag("dis1",    OpcUa.DataTypes.Float);
            AddMcTag("dis2",    OpcUa.DataTypes.Float);

            // --- 10 Embedded Hardware I/O Tags (DI-19~27 / DO-18) ---
            AddMcTag("_IO_EM_DI_19", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_20", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_21", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_22", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_23", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_24", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_25", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_26", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DI_27", OpcUa.DataTypes.Boolean);
            AddMcTag("_IO_EM_DO_18", OpcUa.DataTypes.Boolean);

            Log.Info(LogCat, $"Created MicroControllerDriver/Micro850 (IP={station.IPAddress}) with {tagsFolder.Children.Count} real CIP tags.");

            // 3. Re-link Model/PLC_Interface -> real MicroControllerTags
            BindModelToPLC();

            Log.Info(LogCat, "=== SetupOfflineMicro850AndBind complete! Update CommDrivers/MicroControllerDriver/Micro850/IPAddress when connecting to the physical PLC. ===");
        }
        catch (Exception ex)
        {
            Log.Error(LogCat, $"SetupOfflineMicro850AndBind failed: {ex.Message}\n{ex.StackTrace}");
        }
    }

    private static void CollectPlcTags(IUANode root, Dictionary<string, IUAVariable> map)
    {
        foreach (var child in root.Children)
        {
            if (child is IUAVariable v)
            {
                string path = GetRelativePathFromCommDrivers(v);
                if (path.IndexOf("/Tags/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!map.ContainsKey(v.BrowseName))
                        map[v.BrowseName] = v;

                    if (v.Owner is IUANode owner && owner.BrowseName != "Tags")
                    {
                        string dotted = $"{owner.BrowseName}.{v.BrowseName}";
                        if (!map.ContainsKey(dotted))
                            map[dotted] = v;
                        string slashed = $"{owner.BrowseName}/{v.BrowseName}";
                        if (!map.ContainsKey(slashed))
                            map[slashed] = v;
                    }
                }
            }

            if (child.Children.Count > 0)
                CollectPlcTags(child, map);
        }
    }

    private static string GetRelativePathFromCommDrivers(IUANode node)
    {
        var parts = new Stack<string>();
        var cur = node;
        while (cur != null && cur.BrowseName != "CommDrivers")
        {
            parts.Push(cur.BrowseName);
            cur = cur.Owner;
        }
        return "/" + string.Join("/", parts);
    }

    // =========================================================================
    // 1. Data Model Construction (Model/PLC_Interface & Model/UI_State)
    // =========================================================================
    private Dictionary<string, IUAVariable> BuildPlcInterfaceModel()
    {
        var modelRoot = Project.Current.Get("Model");
        var existing = modelRoot.Get("PLC_Interface");
        if (existing != null) existing.Delete();

        var folder = InformationModel.Make<Folder>("PLC_Interface");
        modelRoot.Add(folder);

        var vars = new Dictionary<string, IUAVariable>(StringComparer.OrdinalIgnoreCase);

        void AddBool(string name, bool def)
        {
            var v = InformationModel.MakeVariable(name, OpcUa.DataTypes.Boolean);
            v.Value = def;
            folder.Add(v);
            vars[name] = v;
        }

        void AddInt32(string name, int def)
        {
            var v = InformationModel.MakeVariable(name, OpcUa.DataTypes.Int32);
            v.Value = def;
            folder.Add(v);
            vars[name] = v;
        }

        void AddFloat(string name, float def)
        {
            var v = InformationModel.MakeVariable(name, OpcUa.DataTypes.Float);
            v.Value = def;
            folder.Add(v);
            vars[name] = v;
        }

        void AddFloatArray(string name, uint len)
        {
            var v = InformationModel.MakeVariable(name, OpcUa.DataTypes.Float, new uint[] { len });
            v.Value = new float[len];
            folder.Add(v);
            vars[name] = v;
        }

        void AddBoolArray(string name, uint len)
        {
            var v = InformationModel.MakeVariable(name, OpcUa.DataTypes.Boolean, new uint[] { len });
            v.Value = new bool[len];
            folder.Add(v);
            vars[name] = v;
        }

        // --- 35 HMI_* Global Variables (with realistic demo defaults for immediate F5 preview) ---
        AddBool("HMI_StartHNUST", false);
        AddBool("HMI_JogZDown",   false);
        AddBool("HMI_JogZUp",     false);
        AddBool("HMI_CalRecord",  false);
        AddBool("HMI_CalGoMid",   false);
        AddBool("HMI_Stop",       false);

        AddInt32("HMI_State",      31);
        AddInt32("HMI_Idx",        9);
        AddInt32("HMI_Progress",   36);
        AddBool("HMI_CanStart",    true);
        AddBool("HMI_CurPen",      true);
        AddBool("HMI_DiagActive",  true);

        AddInt32("HMI_ZCalCount",  2);
        AddBool("HMI_ZCalReady",   true);
        AddFloat("HMI_ZCurPos",    -18.0f);
        AddFloat("HMI_ZBottom",    -18.0f);
        AddFloat("HMI_ZTop",       12.0f);
        AddFloat("HMI_ZMid",       -3.0f);

        AddFloat("HMI_OriginX",    4.0f);
        AddFloat("HMI_OriginY",    20.0f);
        AddFloat("HMI_CharW",      10.0f);
        AddFloat("HMI_CharH",      20.0f);
        AddFloat("HMI_CharGap",    3.0f);
        AddFloat("HMI_ZJogStep",   1.0f);

        AddInt32("HMI_T_XY_ms",    400);
        AddInt32("HMI_T_Z_ms",     1500);
        AddInt32("HMI_T_Gap_ms",   400);

        AddFloat("HMI_FootprintX2", 66.0f);
        AddFloat("HMI_FootprintY2", 40.0f);

        // --- 6 AI Dynamic Trajectory Channel Variables (ADR-0007) ---
        AddBool("HMI_StartDyn",     false);
        AddInt32("HMI_DynCount",    0);
        AddFloatArray("HMI_DynX",   100);
        AddFloatArray("HMI_DynY",   100);
        AddBoolArray("HMI_DynPen",  100);
        AddBoolArray("HMI_DynDiag", 100);

        // --- 24 V5.0 PLC Engineering & Chunked Handshake Variables (ADR-0009) ---
        AddFloat("HMI_ActPos1",       27.0f);
        AddFloat("HMI_ActPos2",       40.0f);
        AddFloat("HMI_ActPos3",       -18.0f);
        AddInt32("HMI_ErrID1",        0);
        AddInt32("HMI_ErrID2",        0);
        AddInt32("HMI_ErrID3",        0);
        AddBool("HMI_Heartbeat",      false);
        AddBool("HMI_HbEnable",       true);
        AddBool("HMI_CommLost",       false);
        AddFloat("HMI_ZSoftMin",      -35.0f);
        AddFloat("HMI_ZSoftMax",      25.0f);
        AddBool("HMI_ZSoftLimitHit",  false);
        AddBool("HMI_BedLvlEnable",   false);
        AddFloat("HMI_BedSlopeX",     0.0f);
        AddFloat("HMI_BedSlopeY",     0.0f);
        AddBool("HMI_Hold",           false);
        AddBool("HMI_SingleStep",     false);
        AddBool("HMI_DryRun",         false);
        AddInt32("HMI_SpeedOverride", 100);
        AddInt32("HMI_DynSeq",        0);
        AddInt32("HMI_DynCrc",        0);
        AddBool("HMI_DynIsLast",      true);
        AddInt32("HMI_DynAckSeq",     0);
        AddBool("HMI_DynErr",         false);

        // --- 26 Existing Micro850 Global Variables (Main + Action + Hardware I/O) ---
        AddFloat("Pos1",    27.0f);
        AddFloat("Pos2",    40.0f);
        AddFloat("Pos3",    -18.0f);
        AddFloat("speed1",  10.0f);
        AddFloat("speed2",  20.0f);

        AddBool("Status1",  true);
        AddBool("Status2",  true);
        AddBool("Status3",  true);
        AddBool("Done1",    true);
        AddBool("Done2",    true);
        AddBool("Done3",    true);

        AddBool("Start_0",  false);
        AddBool("Next_0",   false);
        AddBool("Stop",     false);
        AddBool("A1",       false);
        AddBool("A2",       false);
        AddFloat("dis1",    5.0f);
        AddFloat("dis2",    5.0f);

        AddBool("DI_19",    false);
        AddBool("DI_20",    false);
        AddBool("DI_21",    false);
        AddBool("DI_22",    false);
        AddBool("DI_23",    true);
        AddBool("DI_24",    false);
        AddBool("DI_25",    false);
        AddBool("DI_26",    true);
        AddBool("DI_27",    true);
        AddBool("DO_18",    true);

        Log.Info(LogCat, $"Created Model/PLC_Interface with {vars.Count} mirrored variables.");
        return vars;
    }

    private Dictionary<string, IUAVariable> BuildUiStateModel()
    {
        var modelRoot = Project.Current.Get("Model");
        var existing = modelRoot.Get("UI_State");
        if (existing != null) existing.Delete();

        var folder = InformationModel.Make<Folder>("UI_State");
        modelRoot.Add(folder);

        var activeTab = InformationModel.MakeVariable("ActiveTab", OpcUa.DataTypes.Int32);
        activeTab.Value = 0;
        folder.Add(activeTab);

        var currentScreen = InformationModel.MakeVariable("CurrentScreen", OpcUa.DataTypes.NodeId);
        currentScreen.Value = NodeId.Empty;
        folder.Add(currentScreen);

        var aiPlanReady = InformationModel.MakeVariable("AI_PlanReady", OpcUa.DataTypes.Boolean);
        aiPlanReady.Value = false;
        folder.Add(aiPlanReady);

        var aiStatusText = InformationModel.MakeVariable("AI_StatusText", OpcUa.DataTypes.String);
        aiStatusText.Value = "等待自然语言规划...";
        folder.Add(aiStatusText);

        var aiNodeStrokeText = InformationModel.MakeVariable("AI_NodeStrokeText", OpcUa.DataTypes.String);
        aiNodeStrokeText.Value = "节点：0 / 100 · 0 笔";
        folder.Add(aiNodeStrokeText);

        var aiBoundsText = InformationModel.MakeVariable("AI_BoundsText", OpcUa.DataTypes.String);
        aiBoundsText.Value = "范围：等待规划";
        folder.Add(aiBoundsText);

        var aiExecModeText = InformationModel.MakeVariable("AI_ExecModeText", OpcUa.DataTypes.String);
        aiExecModeText.Value = "模式：真机 / F5 自动联动";
        folder.Add(aiExecModeText);

        IUAVariable AddUiVar(string name, NodeId dt, object def)
        {
            var v = InformationModel.MakeVariable(name, dt);
            v.Value = new UAValue(def);
            folder.Add(v);
            return v;
        }

        var opsAlarmCnt   = AddUiVar("Ops_ActiveAlarmCount", OpcUa.DataTypes.Int32, 0);
        var opsAlarmBadge = AddUiVar("Ops_AlarmBadgeText",   OpcUa.DataTypes.String, "● 0 条活动报警");
        var opsAnyErr     = AddUiVar("Ops_AnyAxisError",     OpcUa.DataTypes.Boolean, false);
        var opsAnyDis     = AddUiVar("Ops_AnyAxisDisabled",  OpcUa.DataTypes.Boolean, false);
        var opsZCalWarn   = AddUiVar("Ops_ZCalWarning",      OpcUa.DataTypes.Boolean, false);
        var opsPenWarn    = AddUiVar("Ops_PenWearAlarm",     OpcUa.DataTypes.Boolean, false);
        var opsRole       = AddUiVar("Ops_CurrentRole",      OpcUa.DataTypes.String, "Operator");
        var opsLocale     = AddUiVar("Ops_Locale",           OpcUa.DataTypes.String, "zh-CN");
        var ragPending    = AddUiVar("Rag_PendingPrompt",    OpcUa.DataTypes.String, "");
        var scr02Id       = AddUiVar("Screen02_NodeId",      OpcUa.DataTypes.NodeId, NodeId.Empty);
        var scr03Id       = AddUiVar("Screen03_NodeId",      OpcUa.DataTypes.NodeId, NodeId.Empty);
        var scr06Id       = AddUiVar("Screen06_NodeId",      OpcUa.DataTypes.NodeId, NodeId.Empty);
        var scr07Id       = AddUiVar("Screen07_NodeId",      OpcUa.DataTypes.NodeId, NodeId.Empty);
        var bedLvlStatus  = AddUiVar("BedLvl_StatusText",    OpcUa.DataTypes.String, "三点平面调平：未记录 (0/3 点)");

        return new Dictionary<string, IUAVariable>
        {
            ["ActiveTab"]            = activeTab,
            ["CurrentScreen"]        = currentScreen,
            ["AI_PlanReady"]         = aiPlanReady,
            ["AI_StatusText"]        = aiStatusText,
            ["AI_NodeStrokeText"]    = aiNodeStrokeText,
            ["AI_BoundsText"]        = aiBoundsText,
            ["AI_ExecModeText"]      = aiExecModeText,
            ["Ops_ActiveAlarmCount"] = opsAlarmCnt,
            ["Ops_AlarmBadgeText"]   = opsAlarmBadge,
            ["Ops_AnyAxisError"]     = opsAnyErr,
            ["Ops_AnyAxisDisabled"]  = opsAnyDis,
            ["Ops_ZCalWarning"]      = opsZCalWarn,
            ["Ops_PenWearAlarm"]     = opsPenWarn,
            ["Ops_CurrentRole"]      = opsRole,
            ["Ops_Locale"]           = opsLocale,
            ["Rag_PendingPrompt"]    = ragPending,
            ["Screen02_NodeId"]      = scr02Id,
            ["Screen03_NodeId"]      = scr03Id,
            ["Screen06_NodeId"]      = scr06Id,
            ["Screen07_NodeId"]      = scr07Id,
            ["BedLvl_StatusText"]    = bedLvlStatus,
        };
    }

    // =========================================================================
    // 2. MainWindow (1024x600 Shared Header + PanelLoader + Bottom 6-Tab Bar)
    // =========================================================================
    private void BuildMainWindow(
        Dictionary<string, IUAVariable> plc,
        Dictionary<string, IUAVariable> uiState,
        ScreenType scrMain,
        ScreenType scrZCal,
        ScreenType scrParams,
        ScreenType scrTwin,
        ScreenType scrAiWriter,
        ScreenType scrRagChat)
    {
        var mainWin = Project.Current.Get<WindowType>("UI/MainWindow");
        if (mainWin == null)
            throw new InvalidOperationException("UI/MainWindow not found.");

        mainWin.Width = 1024;
        mainWin.Height = 600;
        mainWin.Caption = "三轴自动写字机 · Micro850 HMI";

        foreach (var child in mainWin.Children.ToList())
        {
            if (child is Item)
                child.Delete();
        }

        // Root backdrop
        var rootBg = MakeRect("RootBg", 0, 0, 1024, 600, ColBg, ColTransparent, 0, 0);
        mainWin.Add(rootBg);

        // ---------------- TOP HEADER BAR (0..56) ----------------
        var header = MakeRect("TopHeader", 0, 0, 1024, 56, ColCard, ColTransparent, 0, 0);
        mainWin.Add(header);
        header.Add(MakeRect("HeaderDivider", 0, 55, 1024, 1, ColBorder, ColTransparent, 0, 0));

        // Brand badge "M8"
        var m8Badge = MakeRect("BrandBadge", 18, 13, 30, 30, ColBlue, ColTransparent, 0, 6);
        header.Add(m8Badge);
        m8Badge.Add(MakeLabel("BrandText", "M8", 0, 0, 30, 30, 12, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        // Dynamic Header Title synced to ActiveTab
        var headerTitle = MakeLabel("HeaderTitle", "三轴自动写字机 · Micro850 HMI", 58, 12, 330, 32, 16, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        header.Add(headerTitle);
        BindValueMapString(headerTitle.TextVariable, uiState["ActiveTab"], new Dictionary<int, string>
        {
            [0] = "三轴自动写字机 · Micro850 HMI",
            [1] = "Z 轴四键示教标定与手动微调",
            [2] = "工艺参数设定与硬件 I/O 诊断",
            [3] = "3D 数字孪生 · 十字滑台实时仿真",
            [4] = "AI 智能书写 · 自然语言路径规划",
            [5] = "RAG 工业知识库 · 先检索后回答"
        });

        // Status Pill 1: PLC Ready (DO_18)
        var pillPlc = MakeRect("PillPlcReady", 408, 14, 168, 28, ColGreenSoft, ColGreenBorder, 1, 14);
        header.Add(pillPlc);
        BindCondColor(pillPlc.FillColorVariable, plc["DO_18"], ColGreenSoft, ColWell);
        BindCondColor(pillPlc.BorderColorVariable, plc["DO_18"], ColGreenBorder, ColBorder);
        AddLed(pillPlc, "LedPlcReady", 10, 9, 10, ColGreen, plc["DO_18"]);

        var lblPlc = MakeLabel("LblPlcReady", "PLC 运行中 · DO-18 就绪", 24, 0, 138, 28, 11, FontWeight.SemiBold, ColGreen,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        pillPlc.Add(lblPlc);
        BindCondText(lblPlc.TextVariable, plc["DO_18"], "PLC 运行中 · DO-18 就绪", "PLC 未就绪 · DO-18 OFF");
        BindCondColor(lblPlc.TextColorVariable, plc["DO_18"], ColGreen, ColTextMuted);

        // Status Pill 2: Z Calibration Ready (HMI_ZCalReady)
        var pillZ = MakeRect("PillZCal", 586, 14, 152, 28, ColBlueSoft, ColBlueBorder, 1, 14);
        header.Add(pillZ);
        BindCondColor(pillZ.FillColorVariable, plc["HMI_ZCalReady"], ColBlueSoft, ColWell);
        BindCondColor(pillZ.BorderColorVariable, plc["HMI_ZCalReady"], ColBlueBorder, ColBorder);
        AddLed(pillZ, "LedZCal", 10, 9, 10, ColBlue, plc["HMI_ZCalReady"]);

        var lblZ = MakeLabel("LblZCal", "Z 轴已标定 (Z_Mid)", 24, 0, 122, 28, 11, FontWeight.SemiBold, ColBlue,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        pillZ.Add(lblZ);
        BindCondText(lblZ.TextVariable, plc["HMI_ZCalReady"], "Z 轴已标定 (Z_Mid)", "Z 轴待标定 (未归中)");
        BindCondColor(lblZ.TextColorVariable, plc["HMI_ZCalReady"], ColBlue, ColTextMuted);

        // Right E-STOP Button (Momentary HMI_Stop + blink on Stop/DI_21)
        var estopCard = MakeRect("EStopCard", 848, 10, 158, 36, ColRed, ColRedDark, 1, 7);
        header.Add(estopCard);
        BindCondExprBool(estopCard.BlinkVariable, "{0} || {1}", plc["Stop"], plc["DI_21"]);
        estopCard.Add(MakeLabel("EStopLabel", "急停 E-STOP (DI-21)", 0, 0, 158, 36, 12.5f, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var estopBtn = MakeOverlayButton("BtnEStop", 158, 36);
        estopCard.Add(estopBtn);
        AttachMomentaryBool(estopBtn, plc["HMI_Stop"]);

        // ---------------- CENTER PANEL LOADER (56..548, h=492) ----------------
        var loader = InformationModel.Make<PanelLoader>("MainPanelLoader");
        loader.LeftMargin = 0;
        loader.TopMargin = 56;
        loader.Width = 1024;
        loader.Height = 492;
        loader.Panel = scrMain.NodeId;
        mainWin.Add(loader);
        loader.PanelVariable.SetDynamicLink(uiState["CurrentScreen"], DynamicLinkMode.Read);

        // ---------------- BOTTOM NAVIGATION BAR (548..600, h=52) ----------------
        var footer = MakeRect("BottomBar", 0, 548, 1024, 52, ColCard, ColTransparent, 0, 0);
        mainWin.Add(footer);
        footer.Add(MakeRect("FooterDivider", 0, 0, 1024, 1, ColBorder, ColTransparent, 0, 0));

        AddNavTab(footer, "Tab01Main",   16,  10, 104, 32, "01 主监控",   0, scrMain.NodeId,     uiState);
        AddNavTab(footer, "Tab02ZCal",   126, 10, 112, 32, "02 Z 轴示教", 1, scrZCal.NodeId,     uiState);
        AddNavTab(footer, "Tab03Params", 244, 10, 110, 32, "03 参数 I/O", 2, scrParams.NodeId,   uiState);
        AddNavTab(footer, "Tab04Twin",   360, 10, 110, 32, "04 3D 孪生",  3, scrTwin.NodeId,     uiState);
        AddNavTab(footer, "Tab05Ai",     476, 10, 110, 32, "05 AI 书写",  4, scrAiWriter.NodeId, uiState);
        AddNavTab(footer, "Tab06Rag",    592, 10, 116, 32, "06 RAG 助手", 5, scrRagChat.NodeId,  uiState);

        // Right Interlock Status Text
        var interlockLbl = MakeLabel("InterlockStatus", "互锁正常 · CanStart = TRUE · EtherNet/IP", 716, 14, 292, 24, 10, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        footer.Add(interlockLbl);
        BindCondText(interlockLbl.TextVariable, plc["HMI_CanStart"],
            "互锁正常 · CanStart = TRUE · EtherNet/IP 在线",
            "设备忙碌或互锁保护 · CanStart = FALSE");
        BindCondColor(interlockLbl.TextColorVariable, plc["HMI_CanStart"], ColTextMuted, ColAmber);
    }

    private void AddNavTab(
        Rectangle footer, string name, float x, float y, float w, float h,
        string caption, int tabIndex, NodeId targetScreenId, Dictionary<string, IUAVariable> uiState)
    {
        var tabRect = MakeRect(name, x, y, w, h, ColWell, ColBorder, 1, 7);
        footer.Add(tabRect);
        BindTabColor(tabRect.FillColorVariable,   uiState["ActiveTab"], tabIndex, ColBlue, ColWell);
        BindTabColor(tabRect.BorderColorVariable, uiState["ActiveTab"], tabIndex, ColBlue, ColBorder);

        var tabLbl = MakeLabel(name + "Lbl", caption, 0, 0, w, h, 12, FontWeight.SemiBold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        tabRect.Add(tabLbl);
        BindTabColor(tabLbl.TextColorVariable, uiState["ActiveTab"], tabIndex, ColWhite, ColTextSecond);

        var btn = MakeOverlayButton(name + "Btn", w, h);
        tabRect.Add(btn);
        AttachSwitchScreen(btn, uiState, targetScreenId, tabIndex);
    }

    // =========================================================================
    // 3. Screen 01 — 主监控与作业画面 (1024x492)
    // =========================================================================
    private ScreenType BuildScreen01Main(Folder screensFolder, Dictionary<string, IUAVariable> plc)
    {
        var screen = ResetScreenType(screensFolder, "Screen01_Main");

        // ---------- LEFT CARD: XY 平面实时轨迹监视 + 3轴卡片 ----------
        var leftCard = MakeRect("CardXYMonitor", 18, 14, 554, 464, ColCard, ColBorder, 1, 10);
        screen.Add(leftCard);
        leftCard.Add(MakeLabel("TitleXY", "XY 平面实时轨迹监视 (+X向右 · +Y向下)", 16, 12, 340, 26, 14, FontWeight.Bold, ColTextPrimary));

        // Top-right Job Badge
        var jobBadge = MakeRect("JobBadge", 374, 11, 164, 26, ColBlueSoft, ColBlueBorder, 1, 6);
        leftCard.Add(jobBadge);
        var jobLbl = MakeLabel("JobBadgeLbl", "HNUST · 节点 9/25", 4, 0, 156, 26, 11, FontWeight.SemiBold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        jobBadge.Add(jobLbl);
        BindStringFormat(jobLbl.TextVariable, "HNUST · 节点 {0}/25 · S{1}", plc["HMI_Idx"], plc["HMI_State"]);

        // Hybrid XY Canvas Container (522 x 296)
        var xyWrap = MakeRect("XYCanvasContainer", 16, 46, 522, 296, ColWell, ColBorder, 1, 8);
        leftCard.Add(xyWrap);

        var xyImg = InformationModel.Make<Image>("XYBackdropSvg");
        xyImg.LeftMargin = 0;
        xyImg.TopMargin = 0;
        xyImg.Width = 522;
        xyImg.Height = 296;
        xyImg.FillMode = FillMode.Stretch;
        xyImg.Path = ResourceUri.FromProjectRelativePath("res/xy_grid_backdrop.svg");
        xyWrap.Add(xyImg);

        // Dynamic Pen Cursor Overlay: SVG Origin (0,0) at (44,34), Scale = 5.6 px/mm
        // Cursor container is 22x22 -> center offset = -11 -> InterceptX = 33.0, InterceptY = 23.0
        var cursorWrap = InformationModel.Make<Panel>("DynamicPenCursor");
        cursorWrap.Width = 22;
        cursorWrap.Height = 22;
        xyWrap.Add(cursorWrap);
        BindLinear(cursorWrap.LeftMarginVariable, plc["HMI_ActPos1"], 5.6, 33.0);
        BindLinear(cursorWrap.TopMarginVariable,  plc["HMI_ActPos2"], 5.6, 23.0);

        var cursorHalo = MakeRect("CursorHalo", 0, 0, 22, 22, ColGreenHalo, ColTransparent, 0, 11);
        cursorWrap.Add(cursorHalo);
        BindCondColor(cursorHalo.FillColorVariable, plc["HMI_CurPen"], ColGreenHalo, ColBlueHalo);

        var cursorDot = MakeRect("CursorDot", 5, 5, 12, 12, ColGreen, ColWhite, 2, 6);
        cursorWrap.Add(cursorDot);
        BindCondColor(cursorDot.FillColorVariable, plc["HMI_CurPen"], ColGreen, ColBlue);

        xyWrap.Add(MakeLabel("XYLegend", "● 绿=落笔书写   ● 蓝=抬笔空移", 316, 274, 198, 18, 10, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center));

        // 3 Axis Readout Cards (y=354, h=96, w=166, gap=12; bound to real ActPos1/2)
        AddAxisCard(leftCard, "CardAxisX", 16,  354, 166, 96, "X 轴 · Axis1", plc["HMI_ActPos1"], plc["Status1"], plc["speed1"], "ActPos1 · 速 {0:F1}", ColBlue, ColBlueDark);
        AddAxisCard(leftCard, "CardAxisY", 194, 354, 166, 96, "Y 轴 · Axis2", plc["HMI_ActPos2"], plc["Status2"], plc["speed2"], "ActPos2 · 速 {0:F1}", ColBlue, ColBlueDark);

        // Z Axis Card (reacts to HMI_CurPen)
        var cardZ = MakeRect("CardAxisZ", 372, 354, 166, 96, ColGreenSoft, ColGreenBorder, 1, 8);
        leftCard.Add(cardZ);
        BindCondColor(cardZ.FillColorVariable,   plc["HMI_CurPen"], ColGreenSoft, ColWell);
        BindCondColor(cardZ.BorderColorVariable, plc["HMI_CurPen"], ColGreenBorder, ColBorder);
        AddLed(cardZ, "LedAxisZ", 12, 14, 9, ColGreen, plc["Status3"]);
        cardZ.Add(MakeLabel("TitleAxisZ", "Z 轴 · Axis3", 26, 9, 128, 18, 11.5f, FontWeight.SemiBold, ColGreen));

        var valZ = MakeLabel("ValAxisZ", "-18.00 mm", 12, 32, 144, 32, 20, FontWeight.Bold, ColGreen);
        cardZ.Add(valZ);
        BindStringFormat(valZ.TextVariable, "{0:F2} mm", plc["HMI_ZCurPos"]);
        BindCondColor(valZ.TextColorVariable, plc["HMI_CurPen"], ColGreen, ColBlueDark);

        var subZ = MakeLabel("SubAxisZ", "● 落笔中 (Z_Bottom)", 12, 70, 144, 18, 10.5f, FontWeight.SemiBold, ColGreen);
        cardZ.Add(subZ);
        BindCondText(subZ.TextVariable, plc["HMI_CurPen"], "● 落笔中 (Z_Bottom)", "○ 抬笔中 (Z_Mid)");
        BindCondColor(subZ.TextColorVariable, plc["HMI_CurPen"], ColGreen, ColTextMuted);

        // ---------- RIGHT TOP CARD: 写字作业控制 + V5.0 CNC 运行控制条 ----------
        var jobCard = MakeRect("CardJobControl", 586, 14, 420, 244, ColCard, ColBorder, 1, 10);
        screen.Add(jobCard);
        jobCard.Add(MakeLabel("TitleJob", "写字作业控制 (双流程零冲突 · V5 CNC)", 16, 12, 360, 24, 13.5f, FontWeight.Bold, ColTextPrimary));

        // Primary Button: 绘制 "HNUST" (Momentary HMI_StartHNUST)
        var btnHnustCard = MakeRect("CardBtnHNUST", 16, 42, 188, 78, ColBlue, ColBlueDark, 1, 9);
        jobCard.Add(btnHnustCard);
        btnHnustCard.Add(MakeLabel("HnustSubTop", "DI-23 · ST 引擎", 14, 8, 160, 16, 10f, FontWeight.Medium, new Color(0xFFD6E6F5u)));
        btnHnustCard.Add(MakeLabel("HnustMain",   "绘制 \"HNUST\"", 14, 26, 160, 26, 15.5f, FontWeight.Bold, ColWhite));
        btnHnustCard.Add(MakeLabel("HnustSubBot", "8 笔 · 25 点 · 斜线同步", 14, 54, 160, 16, 9.5f, FontWeight.Normal, new Color(0xFFD6E6F5u)));
        var btnHnust = MakeOverlayButton("BtnStartHNUST", 188, 78);
        btnHnustCard.Add(btnHnust);
        AttachMomentaryBool(btnHnust, plc["HMI_StartHNUST"]);

        // Secondary Button: 绘制 "中" 字 (Momentary Start_0)
        var btnZhongCard = MakeRect("CardBtnZhong", 216, 42, 188, 78, ColWell, ColBorder, 1, 9);
        jobCard.Add(btnZhongCard);
        btnZhongCard.Add(MakeLabel("ZhongSubTop", "DI-22 · 原有 LD", 14, 8, 160, 16, 10f, FontWeight.Medium, ColTextMuted));
        btnZhongCard.Add(MakeLabel("ZhongMain",   "绘制 \"中\" 字", 14, 26, 160, 26, 15.5f, FontWeight.Bold, ColTextPrimary));
        btnZhongCard.Add(MakeLabel("ZhongSubBot", "4 笔 · 原课程设计流程", 14, 54, 160, 16, 9.5f, FontWeight.Normal, ColTextMuted));
        var btnZhong = MakeOverlayButton("BtnStartZhong", 188, 78);
        btnZhongCard.Add(btnZhong);
        AttachMomentaryBool(btnZhong, plc["Start_0"]);

        // Progress Bar Well
        var progWell = MakeRect("ProgressWell", 16, 130, 388, 48, ColWell, ColBorder, 1, 8);
        jobCard.Add(progWell);

        var progInfo = MakeLabel("ProgressInfo", "当前状态 State=31 · 节点 9/25", 12, 5, 260, 18, 10.5f, FontWeight.Normal, ColTextSecond);
        progWell.Add(progInfo);
        BindStringFormat(progInfo.TextVariable, "当前状态 State={0} · 节点 {1}", plc["HMI_State"], plc["HMI_Idx"]);

        var progPct = MakeLabel("ProgressPct", "36%", 290, 5, 86, 18, 11.5f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        progWell.Add(progPct);
        BindStringFormat(progPct.TextVariable, "{0}%", plc["HMI_Progress"]);

        var gauge = InformationModel.Make<LinearGauge>("ProgressGauge");
        gauge.LeftMargin = 12;
        gauge.TopMargin = 26;
        gauge.Width = 364;
        gauge.Height = 14;
        gauge.MinValue = 0;
        gauge.MaxValue = 100;
        gauge.Editable = false;
        gauge.LabelVisible = false;
        gauge.Orientation = Orientation.Horizontal;
        gauge.FillColor = ColBlue;
        progWell.Add(gauge);
        gauge.ValueVariable.SetDynamicLink(plc["HMI_Progress"], DynamicLinkMode.Read);

        // V5.0 Native CNC Run Control Strip (DryRun / Single-Block / Speed Override)
        var twinSrv01 = Project.Current.Get("NetLogic/DigitalTwinServer");
        var dryCard = MakeRect("CardDryRun", 16, 188, 112, 42, ColWell, ColBorder, 1, 7);
        jobCard.Add(dryCard);
        BindCondColor(dryCard.FillColorVariable, plc["HMI_DryRun"], ColBlue, ColWell);
        var dryLbl = MakeLabel("LblDryRun", "空跑 DryRun", 0, 0, 112, 42, 11, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        dryCard.Add(dryLbl);
        BindCondText(dryLbl.TextVariable, plc["HMI_DryRun"], "● 空跑: 开", "○ 空跑: 关");
        BindCondColor(dryLbl.TextColorVariable, plc["HMI_DryRun"], ColWhite, ColTextSecond);
        var btnDry = MakeOverlayButton("BtnDryRun", 112, 42);
        dryCard.Add(btnDry);
        if (twinSrv01 != null) AttachNetLogicMethodCall(btnDry, twinSrv01.NodeId, "ToggleDryRun");

        var stepCard = MakeRect("CardSingleStep", 136, 188, 112, 42, ColWell, ColBorder, 1, 7);
        jobCard.Add(stepCard);
        BindCondColor(stepCard.FillColorVariable, plc["HMI_SingleStep"], ColAmber, ColWell);
        var stepLbl = MakeLabel("LblSingleStep", "单步 Step", 0, 0, 112, 42, 11, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        stepCard.Add(stepLbl);
        BindCondText(stepLbl.TextVariable, plc["HMI_SingleStep"], "● 单步: 开", "○ 单步: 关");
        BindCondColor(stepLbl.TextColorVariable, plc["HMI_SingleStep"], ColWhite, ColTextSecond);
        var btnStep = MakeOverlayButton("BtnSingleStep", 112, 42);
        stepCard.Add(btnStep);
        if (twinSrv01 != null) AttachNetLogicMethodCall(btnStep, twinSrv01.NodeId, "ToggleSingleStep");

        var ovWrap = MakeRect("CardSpeedOverride", 256, 188, 148, 42, ColWell, ColBorder, 1, 7);
        jobCard.Add(ovWrap);
        ovWrap.Add(MakeLabel("LblOvCap", "倍率%", 6, 0, 44, 42, 10.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center));
        var spinOv = InformationModel.Make<SpinBox>("SpinSpeedOverride");
        spinOv.LeftMargin = 50;
        spinOv.TopMargin = 6;
        spinOv.Width = 92;
        spinOv.Height = 30;
        spinOv.MinValue = 25;
        spinOv.MaxValue = 200;
        spinOv.Increment = 5;
        spinOv.Format = "f0";
        spinOv.Editable = true;
        spinOv.ShowButtons = true;
        spinOv.FontSize = 12;
        spinOv.FontWeight = FontWeight.Bold;
        spinOv.TextColor = ColBlueDark;
        ovWrap.Add(spinOv);
        spinOv.ValueVariable.SetDynamicLink(plc["HMI_SpeedOverride"], DynamicLinkMode.ReadWrite);

        // ---------- RIGHT BOTTOM CARD: 设备基础控制与快捷入口 ----------
        var quickCard = MakeRect("CardQuickAccess", 586, 268, 420, 210, ColCard, ColBorder, 1, 10);
        screen.Add(quickCard);
        quickCard.Add(MakeLabel("TitleQuick", "设备基础控制与快捷入口", 16, 10, 360, 24, 13.5f, FontWeight.Bold, ColTextPrimary));

        // Tile 1 (Read-Only): 上电 / 原地置零 (DI-19 / DO-18)
        var tileHome = MakeRect("TilePowerHome", 16, 42, 188, 72, ColGreenSoft, ColGreenBorder, 1, 9);
        quickCard.Add(tileHome);
        BindCondColor(tileHome.FillColorVariable,   plc["DO_18"], ColGreenSoft, ColWell);
        BindCondColor(tileHome.BorderColorVariable, plc["DO_18"], ColGreenBorder, ColBorder);
        AddLed(tileHome, "LedDI19Tile", 168, 10, 10, ColGreen, plc["DI_19"]);
        tileHome.Add(MakeLabel("TitleHome", "上电 / 原地置零", 10, 14, 168, 22, 13f, FontWeight.Bold, ColGreen,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tileHome.Add(MakeLabel("SubHome", "长按柜门 DI-19 ≥ 1s (Mode 4)", 8, 40, 172, 18, 9.5f, FontWeight.Normal, ColGreen,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        // Tile 2 (Read-Only): 故障复位 (DI-20)
        var tileReset = MakeRect("TileReset", 216, 42, 188, 72, ColAmberSoft, ColAmberBorder, 1, 9);
        quickCard.Add(tileReset);
        AddLed(tileReset, "LedDI20Tile", 168, 10, 10, ColAmber, plc["DI_20"]);
        tileReset.Add(MakeLabel("TitleReset", "故障复位", 10, 14, 168, 22, 13f, FontWeight.Bold, ColAmber,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tileReset.Add(MakeLabel("SubReset", "柜门 DI-20 · MC_Reset 三轴", 8, 40, 172, 18, 9.5f, FontWeight.Normal, ColAmber,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        // Tile 3 (Nav Button): Z 轴示教标定 ->
        var tileZNav = MakeRect("TileNavZCal", 16, 124, 188, 72, ColBlueSoft, ColBlueBorder, 1, 9);
        quickCard.Add(tileZNav);
        tileZNav.Add(MakeLabel("TitleNavZ", "Z 轴示教与调平 →", 10, 14, 168, 22, 13f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tileZNav.Add(MakeLabel("SubNavZ", "DI-24~27 对刀 / 三点调平", 8, 40, 172, 18, 9.5f, FontWeight.Normal, ColBlue,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tileZNav.Add(MakeOverlayButton("BtnQuickNavZCal", 188, 72));

        // Tile 4 (Nav Button): 工艺参数与诊断 ->
        var tilePNav = MakeRect("TileNavParams", 216, 124, 188, 72, ColWell, ColBorder, 1, 9);
        quickCard.Add(tilePNav);
        tilePNav.Add(MakeLabel("TitleNavP", "工艺参数与诊断 →", 10, 14, 168, 22, 13f, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tilePNav.Add(MakeLabel("SubNavP", "软限位 / 延时 / ErrID 监视", 8, 40, 172, 18, 9.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        tilePNav.Add(MakeOverlayButton("BtnQuickNavParams", 188, 72));

        return screen;
    }

    private void WireScreen01QuickNav(ScreenType scrMain, Dictionary<string, IUAVariable> uiState, NodeId zCalId, NodeId paramsId)
    {
        var btnZ = scrMain.Get<Button>("CardQuickAccess/TileNavZCal/BtnQuickNavZCal");
        if (btnZ != null) AttachSwitchScreen(btnZ, uiState, zCalId, 1);

        var btnP = scrMain.Get<Button>("CardQuickAccess/TileNavParams/BtnQuickNavParams");
        if (btnP != null) AttachSwitchScreen(btnP, uiState, paramsId, 2);
    }

    private void AddAxisCard(
        Rectangle parent, string name, float x, float y, float w, float h,
        string title, IUAVariable posVar, IUAVariable statusVar, IUAVariable speedVar,
        string subFormat, Color ledColor, Color valColor)
    {
        var card = MakeRect(name, x, y, w, h, ColWell, ColBorder, 1, 8);
        parent.Add(card);

        AddLed(card, name + "Led", 12, 14, 9, ledColor, statusVar);
        card.Add(MakeLabel(name + "Title", title, 26, 9, w - 34, 18, 11.5f, FontWeight.SemiBold, ColTextSecond));

        var valLbl = MakeLabel(name + "Val", "0.00 mm", 12, 32, w - 20, 32, 20, FontWeight.Bold, valColor);
        card.Add(valLbl);
        BindStringFormat(valLbl.TextVariable, "{0:F2} mm", posVar);

        var subLbl = MakeLabel(name + "Sub", "Pos · 速度 10.0", 12, 70, w - 20, 18, 10.5f, FontWeight.Normal, ColTextMuted);
        card.Add(subLbl);
        BindStringFormat(subLbl.TextVariable, subFormat, speedVar);
    }

    // =========================================================================
    // 4. Screen 02 — Z 轴示教标定与手动微调 (1024x492)
    // =========================================================================
    private ScreenType BuildScreen02ZCal(Folder screensFolder, Dictionary<string, IUAVariable> plc, Dictionary<string, IUAVariable> uiState)
    {
        var screen = ResetScreenType(screensFolder, "Screen02_ZCal");

        // ---------- LEFT CARD: Z 轴丝杆高度剖面标尺 ----------
        var leftCard = MakeRect("CardZProfile", 18, 14, 348, 464, ColCard, ColBorder, 1, 10);
        screen.Add(leftCard);
        leftCard.Add(MakeLabel("TitleZProf", "Z 轴丝杆高度剖面标尺 (实时追踪)", 16, 12, 316, 24, 14, FontWeight.Bold, ColTextPrimary));

        // Hybrid Lead-Screw Container (316 x 330)
        var zWrap = MakeRect("ZLeadScrewContainer", 16, 44, 316, 330, ColWell, ColBorder, 1, 8);
        leftCard.Add(zWrap);

        var zImg = InformationModel.Make<Image>("ZBackdropSvg");
        zImg.LeftMargin = 0;
        zImg.TopMargin = 0;
        zImg.Width = 316;
        zImg.Height = 330;
        zImg.FillMode = FillMode.Stretch;
        zImg.Path = ResourceUri.FromProjectRelativePath("res/z_leadscrew_backdrop.svg");
        zWrap.Add(zImg);

        // Overlaid Live Rail Labels (SVG rails: Top y=74, Mid y=170, Bottom y=266)
        var lblZTopRail = MakeLabel("RailLblTop", "顶层 Z_Top = +12.0", 136, 54, 170, 18, 11, FontWeight.Bold, ColTextPrimary);
        zWrap.Add(lblZTopRail);
        BindStringFormat(lblZTopRail.TextVariable, "顶层 Z_Top = {0:F1}", plc["HMI_ZTop"]);
        zWrap.Add(MakeLabel("RailSubTop", "上方安全上限 (+Z 方向)", 136, 75, 170, 16, 9.5f, FontWeight.Normal, ColTextMuted));

        var lblZMidRail = MakeLabel("RailLblMid", "中层 Z_Mid = -3.0 ★", 136, 150, 170, 18, 11, FontWeight.Bold, ColBlueDark);
        zWrap.Add(lblZMidRail);
        BindStringFormat(lblZMidRail.TextVariable, "中层 Z_Mid = {0:F1} ★", plc["HMI_ZMid"]);
        zWrap.Add(MakeLabel("RailSubMid", "DI-27 自动归中 · 抬笔位 Z_UP", 136, 171, 170, 16, 9.5f, FontWeight.Normal, ColBlue));

        var lblZBotRail = MakeLabel("RailLblBot", "底层 Z_Bottom = -18.0", 136, 246, 170, 18, 11, FontWeight.Bold, ColGreen);
        zWrap.Add(lblZBotRail);
        BindStringFormat(lblZBotRail.TextVariable, "底层 Z_Bottom = {0:F1}", plc["HMI_ZBottom"]);
        zWrap.Add(MakeLabel("RailSubBot", "纸面基准 · 落笔位 Z_DOWN", 136, 269, 170, 16, 9.5f, FontWeight.Normal, ColGreen));

        // Dynamic Z Carriage Slider (maps +12mm -> Top=61, -3mm -> Top=157, -18mm -> Top=253)
        var carriage = MakeRect("ZCarriageSlider", 38, 157, 74, 26, ColBlue, ColWhite, 1.5f, 5);
        zWrap.Add(carriage);
        BindLinear(carriage.TopMarginVariable, plc["HMI_ZCurPos"], -6.4, 137.8);
        carriage.Add(MakeLabel("CarriageText", "当前笔座", 0, 0, 74, 26, 10.5f, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        // Live ZCurPos footer inside SVG well
        var zFoot = MakeLabel("ZCurFooter", "当前坐标 ZCurPos = -3.00 mm · 已记 2/2 点", 10, 304, 296, 20, 10.5f, FontWeight.Medium, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        zWrap.Add(zFoot);
        BindStringFormat(zFoot.TextVariable, "当前坐标 ZCurPos = {0:F2} mm · 已记 {1}/2 点", plc["HMI_ZCurPos"], plc["HMI_ZCalCount"]);

        // 3 Bottom Z Summary Tiles (y=384, h=66, w=98, gap=11)
        AddZSummaryTile(leftCard, "TileZTop", 16,  384, 98, 66, "顶层 Z_Top",    plc["HMI_ZTop"],    ColWell,      ColBorder,      ColTextPrimary);
        AddZSummaryTile(leftCard, "TileZMid", 125, 384, 98, 66, "中层 Z_Mid(抬)", plc["HMI_ZMid"],    ColBlueSoft,  ColBlueBorder,  ColBlueDark);
        AddZSummaryTile(leftCard, "TileZBot", 234, 384, 98, 66, "底层 Z_Bot(落)", plc["HMI_ZBottom"], ColGreenSoft, ColGreenBorder, ColGreen);

        // ---------- RIGHT TOP CARD: Z 轴四键示教标定台 ----------
        var teachCard = MakeRect("CardZTeach", 380, 14, 626, 282, ColCard, ColBorder, 1, 10);
        screen.Add(teachCard);
        teachCard.Add(MakeLabel("TitleZTeach", "Z 轴四键示教标定台 (DI-24 ~ DI-27)", 16, 10, 380, 24, 14, FontWeight.Bold, ColTextPrimary));

        // Top-right calibration counter pill
        var calPill = MakeRect("CalCountPill", 456, 9, 154, 24, ColGreenSoft, ColGreenBorder, 1, 12);
        teachCard.Add(calPill);
        BindCondColor(calPill.FillColorVariable,   plc["HMI_ZCalReady"], ColGreenSoft, ColAmberSoft);
        BindCondColor(calPill.BorderColorVariable, plc["HMI_ZCalReady"], ColGreenBorder, ColAmberBorder);

        var calPillLbl = MakeLabel("CalCountLbl", "已记点数: 2/2", 4, 0, 146, 24, 10.5f, FontWeight.SemiBold, ColGreen,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        calPill.Add(calPillLbl);
        BindStringFormat(calPillLbl.TextVariable, "已记点数: {0}/2 · Ready={1}", plc["HMI_ZCalCount"], plc["HMI_ZCalReady"]);
        BindCondColor(calPillLbl.TextColorVariable, plc["HMI_ZCalReady"], ColGreen, ColAmber);

        // Workflow hint banner
        var stepBar = MakeRect("StepHintBar", 16, 40, 594, 28, ColWell, ColBorder, 1, 6);
        teachCard.Add(stepBar);
        stepBar.Add(MakeLabel("StepHintTxt", "① DI-19 置零   →   ② 24/25 点动对刀   →   ③ DI-26 记两点(自动判高低)   →   ④ DI-27 归中待命",
            8, 0, 578, 28, 10.5f, FontWeight.Medium, ColBlueDark, TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        // 4 Large Momentary Teach Buttons (2x2 Grid, w=290, h=88, gap=14)
        AddTeachButton(teachCard, "BtnCardJogZUp",    16,  76, 290, 88, "▲ 向上移至顶层 (DI-25)", "按住持续上移 · 松手即停 (+Z_JOG_STEP)",
            ColBlueSoft,  ColBlueBorder,  ColBlueDark, ColBlue,  plc["HMI_JogZUp"]);
        AddTeachButton(teachCard, "BtnCardCalRecord", 320, 76, 290, 88, "◎ 记录当前位置 (DI-26)", "连标两点自动判别顶/底层 (Z_Top/Z_Bot)",
            ColAmberSoft, ColAmberBorder, ColAmber,    ColAmber, plc["HMI_CalRecord"]);
        AddTeachButton(teachCard, "BtnCardJogZDown",  16,  176, 290, 88, "▼ 向下移至底层 (DI-24)", "按住持续下移 · 松手即停 (-Z_JOG_STEP)",
            ColGreenSoft, ColGreenBorder, ColGreen,    ColGreen, plc["HMI_JogZDown"]);
        AddTeachButton(teachCard, "BtnCardCalGoMid",  320, 176, 290, 88, "⌖ 确认标定并移至中层 (DI-27)", "自动移至 Z_Mid 待命 · 等待 DI-23 开画",
            ColBlue,      ColBlueDark,    ColWhite,    new Color(0xFFD6E6F5u), plc["HMI_CalGoMid"]);

        // ---------- RIGHT MIDDLE CARD: V5.0 三点平面调平 (3-Point Bed Leveling) ----------
        var twinSrv02 = Project.Current.Get("NetLogic/DigitalTwinServer");
        var bedCard = MakeRect("CardBedLevel", 380, 304, 626, 56, ColCard, ColBorder, 1, 10);
        screen.Add(bedCard);

        var btnBedRecCard = MakeRect("BtnBedRecCard", 12, 10, 126, 36, ColBlueSoft, ColBlueBorder, 1, 7);
        bedCard.Add(btnBedRecCard);
        btnBedRecCard.Add(MakeLabel("LblBedRec", "◎ 记调平点 (1~3)", 0, 0, 126, 36, 10.5f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnBedRec = MakeOverlayButton("BtnBedRecord", 126, 36);
        btnBedRecCard.Add(btnBedRec);
        if (twinSrv02 != null) AttachNetLogicMethodCall(btnBedRec, twinSrv02.NodeId, "RecordBedLevelPoint");

        var btnBedEnCard = MakeRect("BtnBedEnCard", 144, 10, 104, 36, ColWell, ColBorder, 1, 7);
        bedCard.Add(btnBedEnCard);
        BindCondColor(btnBedEnCard.FillColorVariable, plc["HMI_BedLvlEnable"], ColGreen, ColWell);
        var lblBedEn = MakeLabel("LblBedEn", "调平: 关", 0, 0, 104, 36, 10.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        btnBedEnCard.Add(lblBedEn);
        BindCondText(lblBedEn.TextVariable, plc["HMI_BedLvlEnable"], "● 调平: 开", "○ 调平: 关");
        BindCondColor(lblBedEn.TextColorVariable, plc["HMI_BedLvlEnable"], ColWhite, ColTextSecond);
        var btnBedEn = MakeOverlayButton("BtnBedEnable", 104, 36);
        btnBedEnCard.Add(btnBedEn);
        if (twinSrv02 != null) AttachNetLogicMethodCall(btnBedEn, twinSrv02.NodeId, "ToggleBedLeveling");

        var btnBedClrCard = MakeRect("BtnBedClrCard", 254, 10, 68, 36, ColWell, ColBorder, 1, 7);
        bedCard.Add(btnBedClrCard);
        btnBedClrCard.Add(MakeLabel("LblBedClr", "清零", 0, 0, 68, 36, 10.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnBedClr = MakeOverlayButton("BtnBedReset", 68, 36);
        btnBedClrCard.Add(btnBedClr);
        if (twinSrv02 != null) AttachNetLogicMethodCall(btnBedClr, twinSrv02.NodeId, "ResetBedLeveling");

        var lblBedStat = MakeLabel("LblBedStatus", "三点平面调平：未记录 (0/3 点)", 330, 6, 286, 22, 10.5f, FontWeight.SemiBold, ColTextPrimary);
        bedCard.Add(lblBedStat);
        lblBedStat.TextVariable.SetDynamicLink(uiState["BedLvl_StatusText"], DynamicLinkMode.Read);

        var lblBedSlope = MakeLabel("LblBedSlope", "斜率 ax=0.0000 · by=0.0000 (±2.5mm 限幅)", 330, 28, 286, 20, 9.5f, FontWeight.Normal, ColTextMuted);
        bedCard.Add(lblBedSlope);
        BindStringFormat(lblBedSlope.TextVariable, "斜率 ax={0:F4} · by={1:F4} (±2.5mm 限幅)", plc["HMI_BedSlopeX"], plc["HMI_BedSlopeY"]);

        // ---------- RIGHT BOTTOM CARD: XY 平面手动相对微调 ----------
        var xyJogCard = MakeRect("CardXYJog", 380, 368, 626, 110, ColCard, ColBorder, 1, 10);
        screen.Add(xyJogCard);
        xyJogCard.Add(MakeLabel("TitleXYJog", "XY 平面手动相对微调 (复用 Main · MC_MoveRelative)", 16, 10, 410, 22, 13f, FontWeight.Bold, ColTextPrimary));

        var jogHint = MakeLabel("XYJogHint", "相对步长 ±5.0 mm · Z_JOG = 1.0 mm", 412, 10, 198, 22, 10.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        xyJogCard.Add(jogHint);
        BindStringFormat(jogHint.TextVariable, "相对步长 ±5.0 mm · Z_JOG = {0:F1} mm", plc["HMI_ZJogStep"]);

        AddXYJogButton(xyJogCard, "BtnJogXNeg", 16,  42, 138, 52, "◀ X- 左移 (A1)", plc["dis1"], -5.0f, plc["A1"]);
        AddXYJogButton(xyJogCard, "BtnJogXPos", 168, 42, 138, 52, "X+ 右移 (A1) ▶", plc["dis1"],  5.0f, plc["A1"]);
        AddXYJogButton(xyJogCard, "BtnJogYNeg", 320, 42, 138, 52, "▲ Y- 上移 (A2)", plc["dis2"], -5.0f, plc["A2"]);
        AddXYJogButton(xyJogCard, "BtnJogYPos", 472, 42, 138, 52, "▼ Y+ 下移 (A2)", plc["dis2"],  5.0f, plc["A2"]);

        return screen;
    }

    private void AddZSummaryTile(
        Rectangle parent, string name, float x, float y, float w, float h,
        string caption, IUAVariable varNode, Color bg, Color border, Color valColor)
    {
        var tile = MakeRect(name, x, y, w, h, bg, border, 1, 8);
        parent.Add(tile);
        tile.Add(MakeLabel(name + "Cap", caption, 4, 8, w - 8, 18, 10, FontWeight.Medium, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var val = MakeLabel(name + "Val", "0.0 mm", 4, 30, w - 8, 26, 15, FontWeight.Bold, valColor,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        tile.Add(val);
        BindStringFormat(val.TextVariable, "{0:F1} mm", varNode);
    }

    private void AddTeachButton(
        Rectangle parent, string name, float x, float y, float w, float h,
        string title, string sub, Color bg, Color border, Color titleCol, Color subCol, IUAVariable targetBool)
    {
        var card = MakeRect(name, x, y, w, h, bg, border, 1.5f, 10);
        parent.Add(card);
        card.Add(MakeLabel(name + "Title", title, 12, 24, w - 24, 28, 15, FontWeight.Bold, titleCol,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        card.Add(MakeLabel(name + "Sub", sub, 12, 58, w - 24, 22, 11, FontWeight.Normal, subCol,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btn = MakeOverlayButton(name + "Btn", w, h);
        card.Add(btn);
        AttachMomentaryBool(btn, targetBool);
    }

    private void AddXYJogButton(
        Rectangle parent, string name, float x, float y, float w, float h,
        string caption, IUAVariable disVar, float disVal, IUAVariable triggerVar)
    {
        var card = MakeRect(name, x, y, w, h, ColWell, ColBorder, 1, 8);
        parent.Add(card);
        card.Add(MakeLabel(name + "Lbl", caption, 4, 0, w - 8, h, 12.5f, FontWeight.SemiBold, ColTextPrimary,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        var btn = MakeOverlayButton(name + "Btn", w, h);
        card.Add(btn);

        var downEh = InformationModel.MakeObject<OptixEventHandler>("MouseDownHandler");
        downEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseDownEvent;
        btn.Add(downEh);
        AddSetVariableCall(downEh, "MethodContainer1", disVar, disVal);
        AddSetVariableCall(downEh, "MethodContainer2", triggerVar, true);

        var upEh = InformationModel.MakeObject<OptixEventHandler>("MouseUpHandler");
        upEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseUpEvent;
        btn.Add(upEh);
        AddSetVariableCall(upEh, "MethodContainer1", triggerVar, false);
    }

    // =========================================================================
    // 5. Screen 03 — 工艺参数与硬件 I/O 诊断 (1024x492)
    // =========================================================================
    private ScreenType BuildScreen03Params(Folder screensFolder, Dictionary<string, IUAVariable> plc)
    {
        var screen = ResetScreenType(screensFolder, "Screen03_Params");

        // ---------- LEFT CARD: 字形排版与延时节拍参数 ----------
        var leftCard = MakeRect("CardParams", 18, 14, 474, 464, ColCard, ColBorder, 1, 10);
        screen.Add(leftCard);
        leftCard.Add(MakeLabel("TitleParams", "\"HNUST\" 字形排版与延时节拍参数 (Draw_HNUST.st)", 16, 12, 442, 24, 13.5f, FontWeight.Bold, ColTextPrimary));

        AddSpinCard(leftCard, "SpinOriginX", 16,  44, 215, 62, "起始 X · OriginX (mm)", plc["HMI_OriginX"], 0, 80, 1.0, "f1");
        AddSpinCard(leftCard, "SpinOriginY", 243, 44, 215, 62, "起始 Y · OriginY (mm)", plc["HMI_OriginY"], 0, 80, 1.0, "f1");

        AddSpinCard(leftCard, "SpinCharW",   16,  114, 140, 62, "单字宽 · CharW",   plc["HMI_CharW"],   4, 30, 1.0, "f1");
        AddSpinCard(leftCard, "SpinCharH",   167, 114, 140, 62, "单字高 · CharH",   plc["HMI_CharH"],   6, 40, 1.0, "f1");
        AddSpinCard(leftCard, "SpinCharGap", 318, 114, 140, 62, "字间距 · CharGap", plc["HMI_CharGap"], 1, 15, 0.5, "f1");

        // Footprint Banner
        var footBar = MakeRect("FootprintBanner", 16, 184, 442, 32, ColBlueSoft, ColBlueBorder, 1, 6);
        leftCard.Add(footBar);
        var footLbl = MakeLabel("FootprintLbl", "预计画幅占用：X 4.0 ~ 66.0 mm · Y 20.0 ~ 40.0 mm", 10, 0, 422, 32, 11.5f, FontWeight.SemiBold, ColBlueDark,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        footBar.Add(footLbl);
        BindStringFormat(footLbl.TextVariable, "预计画幅占用：X {0:F1} ~ {1:F1} mm  ·  Y {2:F1} ~ {3:F1} mm",
            plc["HMI_OriginX"], plc["HMI_FootprintX2"], plc["HMI_OriginY"], plc["HMI_FootprintY2"]);

        // Timing Section
        leftCard.Add(MakeLabel("TitleTiming", "运动节拍与稳态延时 (TON 单点调用 · ms)", 16, 224, 442, 22, 12.5f, FontWeight.Bold, ColTextPrimary));
        AddSpinCard(leftCard, "SpinTXY",  16,  250, 140, 62, "XY 稳态延时 (ms)",  plc["HMI_T_XY_ms"],  50,  5000, 50,  "f0");
        AddSpinCard(leftCard, "SpinTZ",   167, 250, 140, 62, "Z 轴稳态延时 (ms)", plc["HMI_T_Z_ms"],   100, 5000, 100, "f0");
        AddSpinCard(leftCard, "SpinTGap", 318, 250, 140, 62, "步间释放间隔 (ms)", plc["HMI_T_Gap_ms"], 50,  3000, 50,  "f0");

        // Bottom Info + ZJogStep + V5.0 Z Soft Limits Card
        var infoWell = MakeRect("DiagInfoWell", 16, 322, 442, 128, ColWell, ColBorder, 1, 8);
        leftCard.Add(infoWell);
        AddLed(infoWell, "LedDiagActive", 12, 14, 10, ColGreen, plc["HMI_DiagActive"]);

        var diagTitle = MakeLabel("LblDiagStatus", "斜线比例调速 & Z 轴软件行程限位 (V5.0)", 28, 9, 270, 20, 11.5f, FontWeight.Bold, ColGreen);
        infoWell.Add(diagTitle);
        BindCondText(diagTitle.TextVariable, plc["HMI_DiagActive"],
            "斜线动态比例调速 · 激活中",
            "斜线调速就绪 · Z 软限位保护中");
        BindCondColor(diagTitle.TextColorVariable, plc["HMI_DiagActive"], ColGreen, ColBlueDark);

        AddSpinCard(infoWell, "SpinZStep",    10,  34, 136, 52, "Z 点动步长", plc["HMI_ZJogStep"],  0.2,  5.0,  0.2, "f1");
        AddSpinCard(infoWell, "SpinZSoftMin", 153, 34, 136, 52, "Z 软下限(mm)", plc["HMI_ZSoftMin"], -45, -5,   1.0, "f1");
        AddSpinCard(infoWell, "SpinZSoftMax", 296, 34, 136, 52, "Z 软上限(mm)", plc["HMI_ZSoftMax"],  5,   40,  1.0, "f1");

        var zMapBar = MakeRect("ZMapStrip", 10, 92, 422, 28, ColCard, ColBorder, 1, 5);
        infoWell.Add(zMapBar);
        AddLed(zMapBar, "LedZSoftHit", 8, 9, 10, ColRed, plc["HMI_ZSoftLimitHit"]);
        var zMapLbl = MakeLabel("ZMapLbl", "Z_UP=Z_Mid · Z_DOWN=Z_Bottom · 软限位正常",
            24, 0, 392, 28, 10f, FontWeight.Normal, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        zMapBar.Add(zMapLbl);
        BindStringFormat(zMapLbl.TextVariable, "Z_Mid={0:F1} · Z_Bot={1:F1} mm · 软限位触发={2}",
            plc["HMI_ZMid"], plc["HMI_ZBottom"], plc["HMI_ZSoftLimitHit"]);

        // ---------- RIGHT TOP CARD: Micro850 硬件 I/O 2x5 监视矩阵 ----------
        var ioCard = MakeRect("CardHardwareIO", 506, 14, 500, 222, ColCard, ColBorder, 1, 10);
        screen.Add(ioCard);
        ioCard.Add(MakeLabel("TitleIO", "Micro850 硬件 I/O 实时状态监视 (DI-19~27 / DO-18)", 16, 12, 468, 24, 13.5f, FontWeight.Bold, ColTextPrimary));

        var ioWell = MakeRect("IOMatrixWell", 16, 44, 468, 164, ColWell, ColBorder, 1, 8);
        ioCard.Add(ioWell);

        AddIOTile(ioWell, "IO_DI19", 10,  10, 86, 68, "DI-19", "上电 / 置零",  plc["DI_19"], ColGreen, ColGreenSoft, ColGreenBorder);
        AddIOTile(ioWell, "IO_DI20", 101, 10, 86, 68, "DI-20", "故障复位",     plc["DI_20"], ColAmber, ColAmberSoft, ColAmberBorder);
        AddIOTile(ioWell, "IO_DI21", 192, 10, 86, 68, "DI-21", "急停 Stop",    plc["DI_21"], ColRed,   ColRedSoft,   ColRedBorder);
        AddIOTile(ioWell, "IO_DI22", 283, 10, 86, 68, "DI-22", "绘制 \"中\"",  plc["DI_22"], ColBlue,  ColBlueSoft,  ColBlueBorder);
        AddIOTile(ioWell, "IO_DI23", 374, 10, 86, 68, "DI-23", "绘 HNUST",     plc["DI_23"], ColBlue,  ColBlueSoft,  ColBlueBorder);

        AddIOTile(ioWell, "IO_DI24", 10,  86, 86, 68, "DI-24", "Z 下移点动",   plc["DI_24"], ColGreen, ColGreenSoft, ColGreenBorder);
        AddIOTile(ioWell, "IO_DI25", 101, 86, 86, 68, "DI-25", "Z 上移点动",   plc["DI_25"], ColBlue,  ColBlueSoft,  ColBlueBorder);
        AddIOTile(ioWell, "IO_DI26", 192, 86, 86, 68, "DI-26", "记录位置",     plc["DI_26"], ColAmber, ColAmberSoft, ColAmberBorder);
        AddIOTile(ioWell, "IO_DI27", 283, 86, 86, 68, "DI-27", "归中标定",     plc["DI_27"], ColBlue,  ColBlueSoft,  ColBlueBorder);
        AddIOTile(ioWell, "IO_DO18", 374, 86, 86, 68, "DO-18", "就绪输出",     plc["DO_18"], ColGreen, ColGreenSoft, ColGreenBorder);

        // ---------- RIGHT BOTTOM CARD: 三轴伺服与状态机内部诊断 ----------
        var diagCard = MakeRect("CardServoDiag", 506, 248, 500, 230, ColCard, ColBorder, 1, 10);
        screen.Add(diagCard);
        diagCard.Add(MakeLabel("TitleServo", "三轴伺服与状态机内部诊断 (Main + Draw_HNUST)", 16, 12, 468, 24, 13.5f, FontWeight.Bold, ColTextPrimary));

        var tbl = MakeRect("ServoTable", 16, 44, 468, 128, ColCard, ColBorder, 1, 6);
        diagCard.Add(tbl);

        var th = MakeRect("TblHeader", 0, 0, 468, 29, ColTableHdr, ColTransparent, 0, 5);
        tbl.Add(th);
        th.Add(MakeLabel("ThAxis",   "轴号",       12,  0, 96,  29, 11, FontWeight.Bold, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center));
        th.Add(MakeLabel("ThStatus", "使能 Status", 112, 0, 88,  29, 11, FontWeight.Bold, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center));
        th.Add(MakeLabel("ThDone",   "到位 Done",   206, 0, 74,  29, 11, FontWeight.Bold, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center));
        th.Add(MakeLabel("ThPos",    "实测位置",    284, 0, 94,  29, 11, FontWeight.Bold, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center));
        th.Add(MakeLabel("ThErr",    "错误码 ErrID", 382, 0, 82,  29, 11, FontWeight.Bold, ColTextSecond, TextHorizontalAlignment.Left, TextVerticalAlignment.Center));

        AddServoRow(tbl, "RowAxis1", 29, "Axis1 (X)", plc["Status1"], plc["Done1"], plc["HMI_ActPos1"], plc["HMI_ErrID1"]);
        AddServoRow(tbl, "RowAxis2", 62, "Axis2 (Y)", plc["Status2"], plc["Done2"], plc["HMI_ActPos2"], plc["HMI_ErrID2"]);
        AddServoRow(tbl, "RowAxis3", 95, "Axis3 (Z)", plc["Status3"], plc["Done3"], plc["HMI_ActPos3"], plc["HMI_ErrID3"]);

        var regBar = MakeRect("StateRegBar", 16, 182, 468, 34, ColWell, ColBorder, 1, 6);
        diagCard.Add(regBar);
        var regLbl = MakeLabel("StateRegLbl", "State: 31 | Idx: 9 | CanStart: True | CommLost: False | SoftLim: False",
            8, 0, 452, 34, 10.5f, FontWeight.SemiBold, ColTextPrimary, TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        regBar.Add(regLbl);
        BindStringFormat(regLbl.TextVariable, "State:{0} | Idx:{1} | CanStart:{2} | CommLost:{3} | SoftLim:{4}",
            plc["HMI_State"], plc["HMI_Idx"], plc["HMI_CanStart"], plc["HMI_CommLost"], plc["HMI_ZSoftLimitHit"]);

        return screen;
    }

    private void AddSpinCard(
        Rectangle parent, string name, float x, float y, float w, float h,
        string caption, IUAVariable boundVar, double minVal, double maxVal, double inc, string fmt)
    {
        var card = MakeRect(name, x, y, w, h, ColWell, ColBorder, 1, 8);
        parent.Add(card);
        card.Add(MakeLabel(name + "Cap", caption, 10, 6, w - 20, 16, 10.5f, FontWeight.Medium, ColTextMuted));

        var sb = InformationModel.Make<SpinBox>(name + "Box");
        sb.LeftMargin = 8;
        sb.TopMargin = 24;
        sb.Width = w - 16;
        sb.Height = 30;
        sb.MinValue = minVal;
        sb.MaxValue = maxVal;
        sb.Increment = inc;
        sb.Format = fmt;
        sb.Editable = true;
        sb.ShowButtons = true;
        sb.FontSize = 14;
        sb.FontWeight = FontWeight.Bold;
        sb.TextColor = ColBlueDark;
        card.Add(sb);
        sb.ValueVariable.SetDynamicLink(boundVar, DynamicLinkMode.ReadWrite);
    }

    private void AddIOTile(
        Rectangle parent, string name, float x, float y, float w, float h,
        string ioCode, string desc, IUAVariable ioVar,
        Color activeColor, Color activeBg, Color activeBorder)
    {
        var tile = MakeRect(name, x, y, w, h, ColCard, ColBorder, 1, 7);
        parent.Add(tile);
        BindCondColor(tile.FillColorVariable,   ioVar, activeBg, ColCard);
        BindCondColor(tile.BorderColorVariable, ioVar, activeBorder, ColBorder);

        AddLed(tile, name + "Led", 8, 11, 9, activeColor, ioVar);

        var codeLbl = MakeLabel(name + "Code", ioCode, 21, 7, 58, 17, 11, FontWeight.Bold, ColTextPrimary);
        tile.Add(codeLbl);
        BindCondColor(codeLbl.TextColorVariable, ioVar, activeColor, ColTextPrimary);

        tile.Add(MakeLabel(name + "Desc", desc, 8, 27, w - 12, 16, 9.5f, FontWeight.Normal, ColTextSecond));

        var stLbl = MakeLabel(name + "State", "OFF · 0", 8, 46, w - 12, 15, 9.5f, FontWeight.SemiBold, ColTextMuted);
        tile.Add(stLbl);
        BindCondText(stLbl.TextVariable, ioVar, "ON · 1", "OFF · 0");
        BindCondColor(stLbl.TextColorVariable, ioVar, activeColor, ColTextMuted);
    }

    private void AddServoRow(
        Rectangle tbl, string name, float y, string axisName,
        IUAVariable statusVar, IUAVariable doneVar, IUAVariable posVar, IUAVariable errIdVar)
    {
        var row = MakeRect(name, 0, y, 468, 33, ColTransparent, ColTransparent, 0, 0);
        tbl.Add(row);
        row.Add(MakeRect(name + "Div", 0, 0, 468, 1, ColBorder, ColTransparent, 0, 0));

        row.Add(MakeLabel(name + "Axis", axisName, 12, 1, 96, 32, 11.5f, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center));

        AddLed(row, name + "Led", 112, 12, 9, ColGreen, statusVar);

        var stLbl = MakeLabel(name + "St", "ON", 126, 1, 68, 32, 11, FontWeight.SemiBold, ColGreen,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        row.Add(stLbl);
        BindCondText(stLbl.TextVariable, statusVar, "ON", "OFF");
        BindCondColor(stLbl.TextColorVariable, statusVar, ColGreen, ColTextMuted);

        var doneLbl = MakeLabel(name + "Done", "TRUE", 206, 1, 72, 32, 11, FontWeight.SemiBold, ColBlueDark,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        row.Add(doneLbl);
        BindCondText(doneLbl.TextVariable, doneVar, "TRUE", "BUSY");
        BindCondColor(doneLbl.TextColorVariable, doneVar, ColBlueDark, ColAmber);

        var posLbl = MakeLabel(name + "Pos", "0.00 mm", 284, 1, 94, 32, 11.5f, FontWeight.SemiBold, ColTextPrimary,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        row.Add(posLbl);
        BindStringFormat(posLbl.TextVariable, "{0:F2} mm", posVar);

        var errLbl = MakeLabel(name + "Err", "0", 382, 1, 80, 32, 11, FontWeight.Bold, ColGreen,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        row.Add(errLbl);
        BindStringFormat(errLbl.TextVariable, "Err={0}", errIdVar);
    }

    // =========================================================================
    // 5B. Screen04_DigitalTwin — 3D Cross-Stage Digital Twin + Quick Controls
    // =========================================================================
    private ScreenType BuildScreen04DigitalTwin(Folder screensFolder, Dictionary<string, IUAVariable> plc)
    {
        var scr = ResetScreenType(screensFolder, "Screen04_DigitalTwin");

        // --- Left 3D Viewport Card (808 x 464) ---
        var viewportCard = MakeRect("ViewportCard", 18, 14, 808, 464, ColCard, ColBorder, 1, 10);
        scr.Add(viewportCard);

        var webBrowser = InformationModel.Make<WebBrowser>("TwinWebBrowser");
        webBrowser.LeftMargin = 6;
        webBrowser.TopMargin = 6;
        webBrowser.Width = 796;
        webBrowser.Height = 452;
        webBrowser.URL = ResourceUri.FromUri("http://127.0.0.1:8765/");
        webBrowser.IncognitoMode = true;
        viewportCard.Add(webBrowser);

        // --- Right Native Optix Quick-Control Strip (168 x 464) ---
        var rightPanel = MakeRect("RightPanel", 838, 14, 168, 464, ColCard, ColBorder, 1, 10);
        scr.Add(rightPanel);

        rightPanel.Add(MakeLabel("LblPoseHeader", "实时位姿读数", 12, 10, 144, 22, 12.5f, FontWeight.Bold, ColTextPrimary));

        // Mini X Readout
        var cardX = MakeRect("CardPoseX", 12, 36, 144, 44, ColWell, ColBorder, 1, 7);
        rightPanel.Add(cardX);
        cardX.Add(MakeLabel("LblAxisX", "X 轴 · Axis1", 8, 4, 128, 16, 10, FontWeight.Normal, ColTextMuted));
        var valX = MakeLabel("ValAxisX", "0.00 mm", 8, 20, 128, 20, 13.5f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        cardX.Add(valX);
        BindStringFormat(valX.TextVariable, "{0:F2} mm", plc["Pos1"]);

        // Mini Y Readout
        var cardY = MakeRect("CardPoseY", 12, 86, 144, 44, ColWell, ColBorder, 1, 7);
        rightPanel.Add(cardY);
        cardY.Add(MakeLabel("LblAxisY", "Y 轴 · Axis2", 8, 4, 128, 16, 10, FontWeight.Normal, ColTextMuted));
        var valY = MakeLabel("ValAxisY", "0.00 mm", 8, 20, 128, 20, 13.5f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        cardY.Add(valY);
        BindStringFormat(valY.TextVariable, "{0:F2} mm", plc["Pos2"]);

        // Mini Z Readout + Pen-Down Indicator
        var cardZ = MakeRect("CardPoseZ", 12, 136, 144, 58, ColWell, ColBorder, 1, 7);
        rightPanel.Add(cardZ);
        BindCondColor(cardZ.FillColorVariable, plc["HMI_CurPen"], ColGreenSoft, ColWell);
        BindCondColor(cardZ.BorderColorVariable, plc["HMI_CurPen"], ColGreenBorder, ColBorder);
        cardZ.Add(MakeLabel("LblAxisZ", "Z 轴 · Axis3", 8, 4, 128, 16, 10, FontWeight.Normal, ColTextMuted));
        var valZ = MakeLabel("ValAxisZ", "0.00 mm", 8, 19, 128, 20, 13.5f, FontWeight.Bold, ColGreen,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        cardZ.Add(valZ);
        BindStringFormat(valZ.TextVariable, "{0:F2} mm", plc["HMI_ZCurPos"]);
        BindCondColor(valZ.TextColorVariable, plc["HMI_CurPen"], ColGreen, ColBlueDark);

        var penStatusLbl = MakeLabel("LblPenState", "○ 抬笔待命", 8, 39, 128, 16, 10, FontWeight.SemiBold, ColTextMuted,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        cardZ.Add(penStatusLbl);
        BindCondText(penStatusLbl.TextVariable, plc["HMI_CurPen"], "● 落笔中 (Z_Bottom)", "○ 抬笔待命");
        BindCondColor(penStatusLbl.TextColorVariable, plc["HMI_CurPen"], ColGreen, ColTextMuted);

        // Divider + Quick Job Control Section
        rightPanel.Add(MakeRect("RightDivider", 12, 204, 144, 1, ColBorder, ColTransparent, 0, 0));
        rightPanel.Add(MakeLabel("LblCtrlHeader", "快捷作业控制", 12, 212, 144, 20, 12, FontWeight.Bold, ColTextPrimary));

        // 1. Draw "HNUST" (Momentary HMI_StartHNUST)
        var btnHnustCard = MakeRect("CardBtnHnust", 12, 238, 144, 48, ColBlue, ColBlueDark, 1, 8);
        rightPanel.Add(btnHnustCard);
        btnHnustCard.Add(MakeLabel("LblBtnHnust", "绘制 \"HNUST\"", 0, 6, 144, 20, 12.5f, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        btnHnustCard.Add(MakeLabel("SubBtnHnust", "DI-23 · 8 笔 25 节点", 0, 26, 144, 16, 9.5f, FontWeight.Normal, ColBlueSoft,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnHnust = MakeOverlayButton("BtnTwinHnust", 144, 48);
        btnHnustCard.Add(btnHnust);
        AttachMomentaryBool(btnHnust, plc["HMI_StartHNUST"]);

        // 2. Draw "中" (Momentary Start_0)
        var btnZhongCard = MakeRect("CardBtnZhong", 12, 294, 144, 48, ColWell, ColBorder, 1, 8);
        rightPanel.Add(btnZhongCard);
        btnZhongCard.Add(MakeLabel("LblBtnZhong", "绘制 \"中\" 字", 0, 6, 144, 20, 12.5f, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        btnZhongCard.Add(MakeLabel("SubBtnZhong", "DI-22 · 原有 LD 流程", 0, 26, 144, 16, 9.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnZhong = MakeOverlayButton("BtnTwinZhong", 144, 48);
        btnZhongCard.Add(btnZhong);
        AttachMomentaryBool(btnZhong, plc["Start_0"]);

        // 3. Z-Axis Return to Mid (Momentary HMI_CalGoMid)
        var btnZMidCard = MakeRect("CardBtnZMid", 12, 350, 144, 46, ColBlueSoft, ColBlueBorder, 1, 8);
        rightPanel.Add(btnZMidCard);
        btnZMidCard.Add(MakeLabel("LblBtnZMid", "Z 轴回中归位", 0, 5, 144, 20, 12, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        btnZMidCard.Add(MakeLabel("SubBtnZMid", "DI-27 · 移至 Z_Mid", 0, 25, 144, 16, 9.5f, FontWeight.Normal, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnZMid = MakeOverlayButton("BtnTwinZMid", 144, 46);
        btnZMidCard.Add(btnZMid);
        AttachMomentaryBool(btnZMid, plc["HMI_CalGoMid"]);

        // 4. Refresh 3D View (Hot-Reload .glb after Blender edit)
        var btnRefreshCard = MakeRect("CardBtnRefresh", 12, 406, 144, 46, ColCard, ColBlueBorder, 1, 8);
        rightPanel.Add(btnRefreshCard);
        btnRefreshCard.Add(MakeLabel("LblBtnRefresh", "刷新 3D 视图", 0, 5, 144, 20, 12, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        btnRefreshCard.Add(MakeLabel("SubBtnRefresh", "替换 .glb 后热重载", 0, 25, 144, 16, 9.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnRefresh = MakeOverlayButton("BtnTwinRefresh", 144, 46);
        btnRefreshCard.Add(btnRefresh);
        AttachWebBrowserRefresh(btnRefresh, webBrowser, "../../../../../../../ViewportCard/TwinWebBrowser@NodeId");

        return scr;
    }

    private static void AttachWebBrowserRefresh(Button btn, WebBrowser wb, string relativeWebBrowserNodePath)
    {
        var clickEh = InformationModel.MakeObject<OptixEventHandler>("MouseClickHandler");
        clickEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseClickEvent;
        btn.Add(clickEh);

        var methodsToCall = clickEh.GetObject("MethodsToCall");
        var container = InformationModel.MakeObject("MethodContainer1");
        methodsToCall.Add(container);

        var objPtr = InformationModel.MakeVariable<NodePointer>("ObjectPointer", OpcUa.DataTypes.NodeId);
        objPtr.Kind = OpcUa.ObjectTypes.BaseObjectType;
        objPtr.Value = wb.NodeId;
        container.Add(objPtr);

        var dl = InformationModel.MakeVariable<DynamicLink>("DynamicLink", FTOptix.Core.DataTypes.NodePath);
        dl.Value = relativeWebBrowserNodePath;
        dl.Mode = DynamicLinkMode.Read;
        objPtr.Refs.AddReference(FTOptix.CoreBase.ReferenceTypes.HasDynamicLink, dl);

        var methodVar = InformationModel.MakeVariable("Method", OpcUa.DataTypes.String);
        methodVar.Value = "Refresh";
        container.Add(methodVar);
    }

    // =========================================================================
    // 5C. Screen05_AIWriter — Codex-Style Natural Language AI Path Planner + Native Two-Phase Commit
    // =========================================================================
    private ScreenType BuildScreen05AiWriter(
        Folder screensFolder,
        Dictionary<string, IUAVariable> plc,
        Dictionary<string, IUAVariable> uiState,
        NodeId twinScreenId)
    {
        var scr = ResetScreenType(screensFolder, "Screen05_AIWriter");

        // --- Left + Middle Codex WebBrowser Pane (808 x 464, 100% PLC-isolated planning & preview) ---
        var aiBrowser = InformationModel.Make<WebBrowser>("AiWriterWebBrowser");
        aiBrowser.LeftMargin = 18;
        aiBrowser.TopMargin = 14;
        aiBrowser.Width = 808;
        aiBrowser.Height = 464;
        aiBrowser.URL = ResourceUri.FromUri("http://127.0.0.1:8765/ai-writer.html");
        aiBrowser.IncognitoMode = true;
        scr.Add(aiBrowser);

        // --- Right Native Optix Two-Phase Safety Commit Strip (168 x 464, ADR-0007) ---
        var rightPanel = MakeRect("AiRightPanel", 838, 14, 168, 464, ColCard, ColBorder, 1, 10);
        scr.Add(rightPanel);

        rightPanel.Add(MakeLabel("LblAiHeader", "两阶段安全下发", 12, 10, 144, 22, 12.5f, FontWeight.Bold, ColTextPrimary));

        // Card 1: Candidate Trajectory Verification Status
        var cardPlan = MakeRect("CardAiPlan", 12, 36, 144, 72, ColWell, ColBorder, 1, 7);
        rightPanel.Add(cardPlan);
        BindCondColor(cardPlan.FillColorVariable, uiState["AI_PlanReady"], ColGreenSoft, ColWell);
        BindCondColor(cardPlan.BorderColorVariable, uiState["AI_PlanReady"], ColGreenBorder, ColBorder);

        AddLed(cardPlan, "LedAiPlanReady", 8, 10, 9, ColGreen, uiState["AI_PlanReady"]);
        var lblPlanSt = MakeLabel("LblAiPlanStatus", "等待自然语言规划...", 22, 5, 116, 18, 10, FontWeight.SemiBold, ColTextMuted);
        cardPlan.Add(lblPlanSt);
        lblPlanSt.TextVariable.SetDynamicLink(uiState["AI_StatusText"], DynamicLinkMode.Read);
        BindCondColor(lblPlanSt.TextColorVariable, uiState["AI_PlanReady"], ColGreen, ColTextMuted);

        var lblPlanNodes = MakeLabel("LblAiNodes", "节点：0 / 100 · 0 笔", 8, 27, 128, 18, 10.5f, FontWeight.Bold, ColTextPrimary);
        cardPlan.Add(lblPlanNodes);
        lblPlanNodes.TextVariable.SetDynamicLink(uiState["AI_NodeStrokeText"], DynamicLinkMode.Read);

        var lblPlanBounds = MakeLabel("LblAiBounds", "范围：等待规划", 8, 48, 128, 16, 9.5f, FontWeight.Normal, ColTextSecond);
        cardPlan.Add(lblPlanBounds);
        lblPlanBounds.TextVariable.SetDynamicLink(uiState["AI_BoundsText"], DynamicLinkMode.Read);

        // Card 2: PLC Interlock & Dual-Mode Status
        var cardInterlock = MakeRect("CardAiInterlock", 12, 116, 144, 64, ColWell, ColBorder, 1, 7);
        rightPanel.Add(cardInterlock);
        AddLed(cardInterlock, "LedAiCanStart", 8, 10, 9, ColGreen, plc["HMI_CanStart"]);
        var lblCanStart = MakeLabel("LblAiCanStart", "CanStart = TRUE", 22, 5, 116, 18, 10.5f, FontWeight.SemiBold, ColGreen);
        cardInterlock.Add(lblCanStart);
        BindCondText(lblCanStart.TextVariable, plc["HMI_CanStart"], "CanStart = TRUE", "CanStart = FALSE");
        BindCondColor(lblCanStart.TextColorVariable, plc["HMI_CanStart"], ColGreen, ColAmber);

        cardInterlock.Add(MakeLabel("LblAiChannel", "通道：HMI_Dyn[1..100]", 8, 26, 128, 16, 9.5f, FontWeight.Normal, ColTextSecond));
        var lblExecMode = MakeLabel("LblAiExecMode", "模式：真机 / F5 联动", 8, 43, 128, 16, 9.5f, FontWeight.SemiBold, ColBlue);
        cardInterlock.Add(lblExecMode);
        lblExecMode.TextVariable.SetDynamicLink(uiState["AI_ExecModeText"], DynamicLinkMode.Read);

        rightPanel.Add(MakeRect("AiRightDiv", 12, 190, 144, 1, ColBorder, ColTransparent, 0, 0));
        rightPanel.Add(MakeLabel("LblAiCtrlHdr", "原生执行控制", 12, 198, 144, 20, 12, FontWeight.Bold, ColTextPrimary));

        // Resolve singleton NetLogic/DigitalTwinServer for native method calls
        var twinServerNode = Project.Current.Get("NetLogic/DigitalTwinServer");

        // Primary Native CTA: Confirm & Commit to PLC (or F5 dual-mode sim)
        var cardCommit = MakeRect("CardAiCommit", 12, 224, 144, 58, ColGreen, new Color(0xFF1F5E49u), 1, 8);
        rightPanel.Add(cardCommit);
        cardCommit.Add(MakeLabel("LblAiCommit", "✓ 确认下发并绘制", 0, 8, 144, 22, 12.5f, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        cardCommit.Add(MakeLabel("SubAiCommit", "写入动态通道并启动", 0, 32, 144, 16, 9.5f, FontWeight.Normal, ColGreenSoft,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnCommit = MakeOverlayButton("BtnAiCommit", 144, 58);
        cardCommit.Add(btnCommit);
        if (twinServerNode != null)
            AttachNetLogicMethodCall(btnCommit, twinServerNode.NodeId, "CommitPendingPlanToPLC");

        // Secondary Native CTA: Switch to 04 3D Digital Twin to watch live writing
        var cardWatch = MakeRect("CardAiWatch3D", 12, 292, 144, 48, ColBlueSoft, ColBlueBorder, 1, 8);
        rightPanel.Add(cardWatch);
        cardWatch.Add(MakeLabel("LblAiWatch3D", "▶ 切至 3D 孪生观看", 0, 6, 144, 20, 11.5f, FontWeight.Bold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        cardWatch.Add(MakeLabel("SubAiWatch3D", "联动 04 页实时墨迹", 0, 26, 144, 16, 9.5f, FontWeight.Normal, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnWatch = MakeOverlayButton("BtnAiWatch3D", 144, 48);
        cardWatch.Add(btnWatch);
        AttachSwitchScreen(btnWatch, uiState, twinScreenId, 3);

        // Tertiary Native CTA: Discard Candidate Plan (Zero PLC Writes)
        var cardDiscard = MakeRect("CardAiDiscard", 12, 350, 144, 44, ColWell, ColBorder, 1, 8);
        rightPanel.Add(cardDiscard);
        cardDiscard.Add(MakeLabel("LblAiDiscard", "✕ 放弃候选轨迹", 0, 5, 144, 19, 11.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        cardDiscard.Add(MakeLabel("SubAiDiscard", "清空缓存 · 零写 PLC", 0, 23, 144, 15, 9.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var btnDiscard = MakeOverlayButton("BtnAiDiscard", 144, 44);
        cardDiscard.Add(btnDiscard);
        if (twinServerNode != null)
            AttachNetLogicMethodCall(btnDiscard, twinServerNode.NodeId, "DiscardPendingPlan");

        // Bottom Safety Isolation Caption
        rightPanel.Add(MakeRect("AiSafetyDiv", 12, 408, 144, 1, ColTableHdr, ColTransparent, 0, 0));
        rightPanel.Add(MakeLabel("LblAiSafety1", "ADR-0007 安全隔离", 8, 415, 152, 14, 9.5f, FontWeight.Bold, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        rightPanel.Add(MakeLabel("LblAiSafety2", "Web 仅做流式规划与预览", 8, 430, 152, 14, 9, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        rightPanel.Add(MakeLabel("LblAiSafety3", "PLC 写入仅由右侧原生触发", 8, 444, 152, 14, 9, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        return scr;
    }

    private static void AttachNetLogicMethodCall(Button btn, NodeId targetObjectNodeId, string methodName)
    {
        var clickEh = InformationModel.MakeObject<OptixEventHandler>("MouseClickHandler");
        clickEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseClickEvent;
        btn.Add(clickEh);

        var methodsToCall = clickEh.GetObject("MethodsToCall");
        var container = InformationModel.MakeObject("MethodContainer1");
        methodsToCall.Add(container);

        var objPtr = InformationModel.MakeVariable<NodePointer>("ObjectPointer", OpcUa.DataTypes.NodeId);
        objPtr.Kind = OpcUa.ObjectTypes.BaseObjectType;
        objPtr.Value = targetObjectNodeId;
        container.Add(objPtr);

        var methodVar = InformationModel.MakeVariable("Method", OpcUa.DataTypes.String);
        methodVar.Value = methodName;
        container.Add(methodVar);
    }

    // =========================================================================
    // 5D. Screen06_RagChat — Lightweight Multimodal RAG Chatbot (100% Read-Only)
    // =========================================================================
    private ScreenType BuildScreen06RagChat(Folder screensFolder)
    {
        var scr = ResetScreenType(screensFolder, "Screen06_RagChat");

        // Full-width read-only Multimodal RAG WebBrowser (988 x 464, ADR-0008)
        var ragBrowser = InformationModel.Make<WebBrowser>("RagChatWebBrowser");
        ragBrowser.LeftMargin = 18;
        ragBrowser.TopMargin = 14;
        ragBrowser.Width = 988;
        ragBrowser.Height = 464;
        ragBrowser.URL = ResourceUri.FromUri("http://127.0.0.1:8765/rag-chat.html");
        ragBrowser.IncognitoMode = true;
        scr.Add(ragBrowser);

        return scr;
    }

    // =========================================================================
    // 6. UI Primitive Helpers
    // =========================================================================
    private ScreenType ResetScreenType(Folder screensFolder, string name)
    {
        var existing = screensFolder.Get(name);
        if (existing != null) existing.Delete();

        var scr = InformationModel.MakeObjectType<ScreenType>(name);
        scr.Width = 1024;
        scr.Height = 492;
        scr.BackgroundColor = ColBg;
        screensFolder.Add(scr);
        return scr;
    }

    private static Rectangle MakeRect(
        string name, float x, float y, float w, float h,
        Color fill, Color border, float borderThickness, float cornerRadius)
    {
        var r = InformationModel.Make<Rectangle>(name);
        r.LeftMargin = x;
        r.TopMargin = y;
        r.Width = w;
        r.Height = h;
        r.FillColor = fill;
        r.BorderColor = border;
        r.BorderThickness = borderThickness;
        r.CornerRadius = cornerRadius;
        return r;
    }

    private static Label MakeLabel(
        string name, string text, float x, float y, float w, float h,
        float fontSize, FontWeight weight, Color color,
        TextHorizontalAlignment hAlign = TextHorizontalAlignment.Left,
        TextVerticalAlignment vAlign = TextVerticalAlignment.Center)
    {
        var l = InformationModel.Make<Label>(name);
        l.LeftMargin = x;
        l.TopMargin = y;
        l.Width = w;
        l.Height = h;
        l.Text = text;
        l.FontSize = fontSize;
        l.FontWeight = weight;
        l.TextColor = color;
        l.TextHorizontalAlignment = hAlign;
        l.TextVerticalAlignment = vAlign;
        return l;
    }

    private static Led AddLed(IUANode parent, string name, float x, float y, float size, Color activeColor, IUAVariable activeVar)
    {
        var led = InformationModel.Make<Led>(name);
        led.LeftMargin = x;
        led.TopMargin = y;
        led.Width = size;
        led.Height = size;
        led.Color = activeColor;
        parent.Add(led);
        led.ActiveVariable.SetDynamicLink(activeVar, DynamicLinkMode.Read);
        return led;
    }

    private static Button MakeOverlayButton(string name, float w, float h)
    {
        var b = InformationModel.Make<Button>(name);
        b.LeftMargin = 0;
        b.TopMargin = 0;
        b.Width = w;
        b.Height = h;
        b.Text = string.Empty;
        b.Style = "Transparent";
        b.BackgroundColor = ColTransparent;
        return b;
    }

    // =========================================================================
    // 7. Converter & DynamicLink Helpers (Attach First, Bind Second!)
    // =========================================================================
    private static void BindStringFormat(IUAVariable targetVar, string format, params IUAVariable[] sources)
    {
        var sf = InformationModel.MakeObject<StringFormatter>("StringFormatter");
        sf.Format = format;
        targetVar.SetConverter(sf);
        for (int i = 0; i < sources.Length; i++)
        {
            var src = InformationModel.MakeVariable($"Source{i}", OpcUa.DataTypes.BaseDataType);
            sf.Refs.AddReference(FTOptix.CoreBase.ReferenceTypes.HasSource, src);
            src.SetDynamicLink(sources[i], DynamicLinkMode.Read);
        }
    }

    private static void BindLinear(IUAVariable targetVar, IUAVariable sourceVar, double slope, double intercept)
    {
        var lc = InformationModel.MakeObject<LinearConverter>("LinearConverter");
        lc.Slope = slope;
        lc.Intercept = intercept;
        targetVar.SetConverter(lc);
        lc.SourceVariable.SetDynamicLink(sourceVar, DynamicLinkMode.Read);
    }

    private static void BindCondColor(IUAVariable targetColorVar, IUAVariable condBoolVar, Color trueCol, Color falseCol)
    {
        var cc = InformationModel.MakeObject<ConditionalConverter>("ConditionalConverter");
        cc.TrueValueVariable.DataType = FTOptix.Core.DataTypes.Color;
        cc.TrueValue = trueCol.ARGB;
        cc.FalseValueVariable.DataType = FTOptix.Core.DataTypes.Color;
        cc.FalseValue = falseCol.ARGB;
        targetColorVar.SetConverter(cc);
        cc.ConditionVariable.SetDynamicLink(condBoolVar, DynamicLinkMode.Read);
    }

    private static void BindCondText(IUAVariable targetTextVar, IUAVariable condBoolVar, string trueText, string falseText)
    {
        var cc = InformationModel.MakeObject<ConditionalConverter>("ConditionalConverter");
        cc.TrueValueVariable.DataType = OpcUa.DataTypes.LocalizedText;
        cc.TrueValue = new LocalizedText(trueText, "zh-CN");
        cc.FalseValueVariable.DataType = OpcUa.DataTypes.LocalizedText;
        cc.FalseValue = new LocalizedText(falseText, "zh-CN");
        targetTextVar.SetConverter(cc);
        cc.ConditionVariable.SetDynamicLink(condBoolVar, DynamicLinkMode.Read);
    }

    private static void BindCondExprBool(IUAVariable targetBoolVar, string expr, params IUAVariable[] sources)
    {
        var ee = InformationModel.MakeObject<ExpressionEvaluator>("ExpressionEvaluator");
        ee.Expression = expr;
        targetBoolVar.SetConverter(ee);
        AttachExpressionSources(ee, sources);
    }

    private static void BindTabColor(IUAVariable targetColorVar, IUAVariable activeTabVar, int tabIdx, Color activeCol, Color inactiveCol)
    {
        var cc = InformationModel.MakeObject<ConditionalConverter>("ConditionalConverter");
        cc.TrueValueVariable.DataType = FTOptix.Core.DataTypes.Color;
        cc.TrueValue = activeCol.ARGB;
        cc.FalseValueVariable.DataType = FTOptix.Core.DataTypes.Color;
        cc.FalseValue = inactiveCol.ARGB;
        targetColorVar.SetConverter(cc);

        var ee = InformationModel.MakeObject<ExpressionEvaluator>("TabEqExpr");
        ee.Expression = $"{{0}} == {tabIdx}";
        cc.ConditionVariable.SetConverter(ee);
        AttachExpressionSources(ee, activeTabVar);
    }

    private static void BindValueMapString(IUAVariable targetTextVar, IUAVariable keyVar, Dictionary<int, string> mapping)
    {
        var vmc = InformationModel.MakeObject<ValueMapConverter>("ValueMapConverter");
        targetTextVar.SetConverter(vmc);
        vmc.SourceVariable.SetDynamicLink(keyVar, DynamicLinkMode.Read);

        var pairsContainer = vmc.GetObject("Pairs");
        if (pairsContainer == null)
        {
            int coreBaseNs = FTOptix.CoreBase.ObjectTypes.ValueMapConverter.NamespaceIndex;
            pairsContainer = InformationModel.MakeObject(new QualifiedName(coreBaseNs, "Pairs"));
            vmc.Add(pairsContainer);
        }
        else
        {
            pairsContainer.Children.Clear();
        }

        int i = 0;
        foreach (var kv in mapping)
        {
            var pair = InformationModel.MakeObject($"Pair{i++}", FTOptix.CoreBase.ObjectTypes.ValueMapPair);
            var k = pair.GetVariable("Key");
            k.DataType = OpcUa.DataTypes.Int32;
            k.Value = kv.Key;

            var v = pair.GetVariable("Value");
            v.DataType = OpcUa.DataTypes.LocalizedText;
            v.Value = new LocalizedText(kv.Value, "zh-CN");

            pairsContainer.Add(pair);
        }
    }

    private static void AttachExpressionSources(ExpressionEvaluator ee, params IUAVariable[] sources)
    {
        int coreBaseNs = FTOptix.CoreBase.ObjectTypes.ExpressionEvaluator.NamespaceIndex;
        for (int i = 0; i < sources.Length; i++)
        {
            var src = InformationModel.MakeVariable(new QualifiedName(coreBaseNs, $"Source{i}"), OpcUa.DataTypes.BaseDataType);
            ee.Refs.AddReference(FTOptix.CoreBase.ReferenceTypes.HasSource, src);
            src.SetDynamicLink(sources[i], DynamicLinkMode.Read);
        }
    }

    // =========================================================================
    // 8. EventHandler Helpers (Momentary & Screen Switch via VariableCommands.Set)
    // =========================================================================
    private static void AttachMomentaryBool(Button btn, IUAVariable targetBoolVar)
    {
        var downEh = InformationModel.MakeObject<OptixEventHandler>("MouseDownHandler");
        downEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseDownEvent;
        btn.Add(downEh);
        AddSetVariableCall(downEh, "MethodContainer1", targetBoolVar, true);

        var upEh = InformationModel.MakeObject<OptixEventHandler>("MouseUpHandler");
        upEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseUpEvent;
        btn.Add(upEh);
        AddSetVariableCall(upEh, "MethodContainer1", targetBoolVar, false);
    }

    private static void AttachSwitchScreen(Button btn, Dictionary<string, IUAVariable> uiState, NodeId targetScreenId, int tabIdx)
    {
        var clickEh = InformationModel.MakeObject<OptixEventHandler>("MouseClickHandler");
        clickEh.ListenEventType = FTOptix.UI.ObjectTypes.MouseClickEvent;
        btn.Add(clickEh);
        AddSetVariableCall(clickEh, "MethodContainer1", uiState["CurrentScreen"], targetScreenId);
        AddSetVariableCall(clickEh, "MethodContainer2", uiState["ActiveTab"], tabIdx);
    }

    private static void AddSetVariableCall(OptixEventHandler eh, string containerName, IUAVariable targetVar, object constValue)
    {
        var methodsToCall = eh.GetObject("MethodsToCall");
        var container = InformationModel.MakeObject(containerName);
        methodsToCall.Add(container);

        var objPtr = InformationModel.MakeVariable<NodePointer>("ObjectPointer", OpcUa.DataTypes.NodeId);
        objPtr.Kind = OpcUa.ObjectTypes.BaseObjectType;
        objPtr.Value = FTOptix.CoreBase.Objects.VariableCommands;
        container.Add(objPtr);

        var methodVar = InformationModel.MakeVariable("Method", OpcUa.DataTypes.String);
        methodVar.Value = "Set";
        container.Add(methodVar);

        var argsObj = InformationModel.MakeObject("InputArguments");
        container.Add(argsObj);

        var varToMod = InformationModel.MakeVariable("VariableToModify", FTOptix.Core.DataTypes.VariablePointer);
        varToMod.Value = targetVar.NodeId;
        argsObj.Add(varToMod);

        var valArg = InformationModel.MakeVariable("Value", targetVar.DataType);
        valArg.Value = new UAValue(constValue);
        argsObj.Add(valArg);

        var arrIdx = InformationModel.MakeVariable("ArrayIndex", OpcUa.DataTypes.UInt32);
        arrIdx.ValueRank = ValueRank.ScalarOrOneDimension;
        argsObj.Add(arrIdx);
    }
}
