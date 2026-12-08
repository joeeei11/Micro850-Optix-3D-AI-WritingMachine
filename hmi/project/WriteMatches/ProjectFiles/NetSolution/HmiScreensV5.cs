#region Using directives
using System;
using System.Collections.Generic;
using System.Linq;
using UAManagedCore;
using OpcUa = UAManagedCore.OpcUa;
using FTOptix.Core;
using FTOptix.CoreBase;
using FTOptix.HMIProject;
using FTOptix.UI;
using FTOptix.Alarm;
using FTOptix.SQLiteStore;
using FTOptix.Store;
using FTOptix.Recipe;
using FTOptix.DataLogger;
using FTOptix.OPCUAServer;
#endregion

/// <summary>
/// V5.0 7-Tab MainWindow & Screen07_OpsCenter Builder (ADR-0010).
/// Keeps GenerateHMI.cs modular and maintainable.
/// </summary>
public partial class GenerateHMI
{
    private ScreenType BuildScreen07OpsCenter(Folder screensFolder)
    {
        var scr = ResetScreenType(screensFolder, "Screen07_OpsCenter");

        var opsBrowser = InformationModel.Make<WebBrowser>("OpsCenterWebBrowser");
        opsBrowser.LeftMargin = 18;
        opsBrowser.TopMargin = 14;
        opsBrowser.Width = 988;
        opsBrowser.Height = 464;
        opsBrowser.URL = ResourceUri.FromUri("http://127.0.0.1:8765/ops-center.html");
        opsBrowser.IncognitoMode = true;
        scr.Add(opsBrowser);

        return scr;
    }

    private void BuildMainWindowV5(
        Dictionary<string, IUAVariable> plc,
        Dictionary<string, IUAVariable> uiState,
        ScreenType scrMain,
        ScreenType scrZCal,
        ScreenType scrParams,
        ScreenType scrTwin,
        ScreenType scrAiWriter,
        ScreenType scrRagChat,
        ScreenType scrOpsCenter)
    {
        var mainWin = Project.Current.Get<WindowType>("UI/MainWindow");
        if (mainWin == null)
            throw new InvalidOperationException("UI/MainWindow not found.");

        mainWin.Width = 1024;
        mainWin.Height = 600;
        mainWin.Caption = "三轴自动写字机 · Micro850 HMI V5.0";

        foreach (var child in mainWin.Children.ToList())
        {
            if (child is Item)
                child.Delete();
        }

        var rootBg = MakeRect("RootBg", 0, 0, 1024, 600, ColBg, ColTransparent, 0, 0);
        mainWin.Add(rootBg);

        var twinServerNode = Project.Current.Get("NetLogic/DigitalTwinServer");

        // ---------------- TOP HEADER BAR (0..56) ----------------
        var header = MakeRect("TopHeader", 0, 0, 1024, 56, ColCard, ColTransparent, 0, 0);
        mainWin.Add(header);
        header.Add(MakeRect("HeaderDivider", 0, 55, 1024, 1, ColBorder, ColTransparent, 0, 0));

        var m8Badge = MakeRect("BrandBadge", 16, 13, 30, 30, ColBlue, ColTransparent, 0, 6);
        header.Add(m8Badge);
        m8Badge.Add(MakeLabel("BrandText", "M8", 0, 0, 30, 30, 12, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));

        var headerTitle = MakeLabel("HeaderTitle", "三轴自动写字机 · Micro850 HMI", 54, 12, 294, 32, 15, FontWeight.Bold, ColTextPrimary,
            TextHorizontalAlignment.Left, TextVerticalAlignment.Center);
        header.Add(headerTitle);
        BindValueMapString(headerTitle.TextVariable, uiState["ActiveTab"], new Dictionary<int, string>
        {
            [0] = "三轴自动写字机 · Micro850 HMI",
            [1] = "Z 轴示教标定与三点平面调平",
            [2] = "工艺参数设定与硬件 I/O 诊断",
            [3] = "3D 数字孪生 · 十字滑台实时仿真",
            [4] = "AI 智能书写 · 自然语言路径规划",
            [5] = "RAG 工业知识库 · 先检索后回答",
            [6] = "运维中心 · 报警 / 配方 / 历史 / 权限"
        });

        // Global Active Alarm Badge (clicks jump directly to 07 Ops Center)
        var pillAlarm = MakeRect("PillGlobalAlarm", 356, 14, 136, 28, ColGreenSoft, ColGreenBorder, 1, 14);
        header.Add(pillAlarm);
        BindCondExprBool(pillAlarm.BlinkVariable, "{0} > 0", uiState["Ops_ActiveAlarmCount"]);
        var lblAlarm = MakeLabel("LblGlobalAlarm", "● 0 条活动报警", 6, 0, 124, 28, 10.5f, FontWeight.SemiBold, ColGreen,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        pillAlarm.Add(lblAlarm);
        lblAlarm.TextVariable.SetDynamicLink(uiState["Ops_AlarmBadgeText"], DynamicLinkMode.Read);
        var btnAlarm = MakeOverlayButton("BtnGlobalAlarm", 136, 28);
        pillAlarm.Add(btnAlarm);
        AttachSwitchScreen(btnAlarm, uiState, scrOpsCenter.NodeId, 6);

        // Global Role Badge (cycles Operator / Engineer / Admin)
        var pillRole = MakeRect("PillUserRole", 500, 14, 142, 28, ColBlueSoft, ColBlueBorder, 1, 14);
        header.Add(pillRole);
        var lblRole = MakeLabel("LblUserRole", "Operator", 6, 0, 130, 28, 10.5f, FontWeight.SemiBold, ColBlueDark,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        pillRole.Add(lblRole);
        BindStringFormat(lblRole.TextVariable, "角色: {0}", uiState["Ops_CurrentRole"]);
        var btnRole = MakeOverlayButton("BtnUserRole", 142, 28);
        pillRole.Add(btnRole);
        if (twinServerNode != null)
            AttachNetLogicMethodCall(btnRole, twinServerNode.NodeId, "CycleUserRole");

        // Language Toggle Pill (zh-CN / en-US)
        var pillLang = MakeRect("PillLocale", 650, 14, 68, 28, ColWell, ColBorder, 1, 14);
        header.Add(pillLang);
        var lblLang = MakeLabel("LblLocale", "中 / EN", 0, 0, 68, 28, 10.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        pillLang.Add(lblLang);
        var btnLang = MakeOverlayButton("BtnLocale", 68, 28);
        pillLang.Add(btnLang);
        if (twinServerNode != null)
            AttachNetLogicMethodCall(btnLang, twinServerNode.NodeId, "ToggleLocale");

        // CNC Hold Quick Pill (State 60 Pause/Resume)
        var pillHold = MakeRect("PillQuickHold", 726, 14, 96, 28, ColAmberSoft, ColAmberBorder, 1, 14);
        header.Add(pillHold);
        BindCondColor(pillHold.FillColorVariable, plc["HMI_Hold"], ColAmber, ColWell);
        var lblHold = MakeLabel("LblQuickHold", "⏸ 暂停", 0, 0, 96, 28, 10.5f, FontWeight.Bold, ColTextSecond,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center);
        pillHold.Add(lblHold);
        BindCondText(lblHold.TextVariable, plc["HMI_Hold"], "▶ 续写 HOLD", "⏸ 暂停 HOLD");
        BindCondColor(lblHold.TextColorVariable, plc["HMI_Hold"], ColWhite, ColTextSecond);
        var btnHold = MakeOverlayButton("BtnQuickHold", 96, 28);
        pillHold.Add(btnHold);
        if (twinServerNode != null)
            AttachNetLogicMethodCall(btnHold, twinServerNode.NodeId, "ToggleHold");

        // Right Cycle Stop Button (IEC 60204-1 compliant label: 软中止 STOP)
        var estopCard = MakeRect("EStopCard", 832, 10, 174, 36, ColRed, ColRedDark, 1, 7);
        header.Add(estopCard);
        BindCondExprBool(estopCard.BlinkVariable, "{0} || {1}", plc["Stop"], plc["DI_21"]);
        estopCard.Add(MakeLabel("EStopLabel", "软中止 STOP (DI-21)", 0, 0, 174, 36, 12f, FontWeight.Bold, ColWhite,
            TextHorizontalAlignment.Center, TextVerticalAlignment.Center));
        var estopBtn = MakeOverlayButton("BtnEStop", 174, 36);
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

        // ---------------- BOTTOM 7-TAB NAVIGATION BAR (548..600, h=52) ----------------
        var footer = MakeRect("BottomBar", 0, 548, 1024, 52, ColCard, ColTransparent, 0, 0);
        mainWin.Add(footer);
        footer.Add(MakeRect("FooterDivider", 0, 0, 1024, 1, ColBorder, ColTransparent, 0, 0));

        AddNavTab(footer, "Tab01Main",   14,  10, 102, 32, "01 主监控",   0, scrMain.NodeId,      uiState);
        AddNavTab(footer, "Tab02ZCal",   121, 10, 104, 32, "02 Z 示教",   1, scrZCal.NodeId,      uiState);
        AddNavTab(footer, "Tab03Params", 230, 10, 106, 32, "03 参数 I/O", 2, scrParams.NodeId,    uiState);
        AddNavTab(footer, "Tab04Twin",   341, 10, 106, 32, "04 3D 孪生",  3, scrTwin.NodeId,      uiState);
        AddNavTab(footer, "Tab05Ai",     452, 10, 106, 32, "05 AI 书写",  4, scrAiWriter.NodeId,  uiState);
        AddNavTab(footer, "Tab06Rag",    563, 10, 110, 32, "06 RAG 助手", 5, scrRagChat.NodeId,   uiState);
        AddNavTab(footer, "Tab07Ops",    678, 10, 114, 32, "07 运维中心", 6, scrOpsCenter.NodeId, uiState);

        var interlockLbl = MakeLabel("InterlockStatus", "V5.0 · 互锁正常 · 心跳在线", 798, 14, 212, 24, 9.5f, FontWeight.Normal, ColTextMuted,
            TextHorizontalAlignment.Right, TextVerticalAlignment.Center);
        footer.Add(interlockLbl);
        BindCondText(interlockLbl.TextVariable, plc["HMI_CanStart"],
            "V5.0 · CanStart=TRUE · 互锁正常",
            "运行或互锁保护 · CanStart=FALSE");
        BindCondColor(interlockLbl.TextColorVariable, plc["HMI_CanStart"], ColTextMuted, ColAmber);
    }
}
