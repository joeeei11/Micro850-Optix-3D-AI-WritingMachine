(* ============================================================================
   POU 名称: Draw_HNUST (罗克韦尔 Micro850 CCW 结构化文本 ST 程序 - Optix 联调版)
   功能说明:
     1. 软硬双控 (物理端子与 FactoryTalk Optix CIP 全局变量 OR 并联):
        - DI-24 / HMI_JogZDown   : Z 轴向底层(纸面, 负方向)按住走/松手停
        - DI-25 / HMI_JogZUp     : Z 轴向顶层(上方, 正方向)按住走/松手停
        - DI-26 / HMI_CalRecord  : 两点示教记录，自动按大小区分 Z_Bottom / Z_Top
        - DI-27 / HMI_CalGoMid   : 计算中层 Z_Mid 并自动移至中层待命
        - DI-23 / HMI_StartHNUST : 触发 "HNUST" 8 笔 25 节点自动绘制并归位
        - DI-21 / Stop / HMI_Stop: 最高优先级中止保护与原速恢复
     2. 支持 Optix 在线调参 (仅首次扫描赋默认值，带安全上下限钳位)。
     3. 实时镜像全部状态、进度与标定坐标至全局 HMI_* 变量供 Optix 监视。
     4. 遵循 CCW (ISaGRAF) 规范: 同一 TON 实例全程序仅在末尾单点调用一次。
   ============================================================================ *)

(* ==================== 1. 首次扫描赋默认参数（允许 Optix 在线修改） ==================== *)
IF NOT ParamInited THEN
    IF HMI_OriginX  <= 0.0 THEN HMI_OriginX  := 4.0;  END_IF;
    IF HMI_OriginY  <= 0.0 THEN HMI_OriginY  := 20.0; END_IF;
    IF HMI_CharW    <= 0.0 THEN HMI_CharW    := 10.0; END_IF;
    IF HMI_CharH    <= 0.0 THEN HMI_CharH    := 20.0; END_IF;
    IF HMI_CharGap  <= 0.0 THEN HMI_CharGap  := 3.0;  END_IF;
    IF HMI_ZJogStep <= 0.0 THEN HMI_ZJogStep := 1.0;  END_IF;
    IF HMI_T_XY_ms  <= 0   THEN HMI_T_XY_ms  := 400;  END_IF;
    IF HMI_T_Z_ms   <= 0   THEN HMI_T_Z_ms   := 1500; END_IF;
    IF HMI_T_Gap_ms <= 0   THEN HMI_T_Gap_ms := 400;  END_IF;
    ParamInited := TRUE;
END_IF;

(* 从 Optix 全局参数读取并执行安全限幅保护 *)
OriginX := HMI_OriginX;
IF OriginX < 0.0  THEN OriginX := 0.0;  END_IF;
IF OriginX > 50.0 THEN OriginX := 50.0; END_IF;

OriginY := HMI_OriginY;
IF OriginY < 0.0  THEN OriginY := 0.0;  END_IF;
IF OriginY > 60.0 THEN OriginY := 60.0; END_IF;

CharW := HMI_CharW;
IF CharW < 4.0  THEN CharW := 4.0;  END_IF;
IF CharW > 20.0 THEN CharW := 20.0; END_IF;

CharH := HMI_CharH;
IF CharH < 8.0  THEN CharH := 8.0;  END_IF;
IF CharH > 40.0 THEN CharH := 40.0; END_IF;

CharGap := HMI_CharGap;
IF CharGap < 1.0  THEN CharGap := 1.0;  END_IF;
IF CharGap > 10.0 THEN CharGap := 10.0; END_IF;

Z_JOG_STEP := HMI_ZJogStep;
IF Z_JOG_STEP < 0.2 THEN Z_JOG_STEP := 0.2; END_IF;
IF Z_JOG_STEP > 5.0 THEN Z_JOG_STEP := 5.0; END_IF;

IF HMI_T_XY_ms  < 50   THEN HMI_T_XY_ms  := 50;   END_IF;
IF HMI_T_XY_ms  > 3000 THEN HMI_T_XY_ms  := 3000; END_IF;
IF HMI_T_Z_ms   < 100  THEN HMI_T_Z_ms   := 100;  END_IF;
IF HMI_T_Z_ms   > 5000 THEN HMI_T_Z_ms   := 5000; END_IF;
IF HMI_T_Gap_ms < 50   THEN HMI_T_Gap_ms := 50;   END_IF;
IF HMI_T_Gap_ms > 2000 THEN HMI_T_Gap_ms := 2000; END_IF;

T_XY_SETTLE := ANY_TO_TIME(HMI_T_XY_ms);
T_Z_SETTLE  := ANY_TO_TIME(HMI_T_Z_ms);
T_STEP_GAP  := ANY_TO_TIME(HMI_T_Gap_ms);
T_JOG_GAP   := T#30ms;
IF TOTAL_NODES < 1 THEN TOTAL_NODES := 25; END_IF;

(* 抬/落笔位绑定: 完成 DI-27/HMI_CalGoMid 标定后自动使用 Z_Mid/Z_Bottom *)
IF ZCalReady THEN
    Z_UP   := Z_Mid;
    Z_DOWN := Z_Bottom;
ELSE
    Z_UP   := 0.0;
    Z_DOWN := -20.0;
END_IF;

(* 定时器默认输入复位（仅由需要计时的状态显式置 TRUE） *)
WaitIn := FALSE;
WaitPT := T_XY_SETTLE;
GapIn  := FALSE;
GapPT  := T_STEP_GAP;

(* ==================== 2. 软硬双控上升沿检测与 Home 置零同步 ==================== *)
StartRise  := (_IO_EM_DI_23 OR HMI_StartHNUST) AND (NOT PrevDI23);
PrevDI23   := (_IO_EM_DI_23 OR HMI_StartHNUST);

CalRecRise := (_IO_EM_DI_26 OR HMI_CalRecord) AND (NOT PrevDI26);
PrevDI26   := (_IO_EM_DI_26 OR HMI_CalRecord);

CalGoRise  := (_IO_EM_DI_27 OR HMI_CalGoMid) AND (NOT PrevDI27);
PrevDI27   := (_IO_EM_DI_27 OR HMI_CalGoMid);

DynRise      := HMI_StartDyn AND (NOT PrevDynStart);
PrevDynStart := HMI_StartDyn;

(* 监控全局 Home (DI-19 长按 1s 触发): 重新置零时同步清零追踪坐标与标定态 *)
IF Home AND (NOT PrevHome) THEN
    ZCurPos   := 0.0;
    ZCalCount := 0;
    ZCalReady := FALSE;
END_IF;
PrevHome := Home;

(* ==================== 3. 最高优先级安全中止保护 ==================== *)
(* 仅在 Draw_HNUST 运行期(写字/归中/点动)生效，空闲态绝不干扰原有 Action 流程 *)
IF (State <> 0) AND (Stop OR _IO_EM_DI_21 OR HMI_Stop OR (NOT (Status1 AND Status2 AND Status3))) THEN
    Move1 := FALSE;
    Move2 := FALSE;
    Move3 := FALSE;
    IF SpeedSaved AND SpeedModified THEN
        speed1 := SavedSpeed1;
        speed2 := SavedSpeed2;
    END_IF;
    SpeedModified := FALSE;
    SpeedSaved    := FALSE;
    WaitIn        := FALSE;
    GapIn         := FALSE;
    State         := 0;
END_IF;

(* ==================== 4. 轴空闲与安全许可检测 ==================== *)
CanStart := Status1 AND Status2 AND Status3
            AND (NOT Stop)
            AND (NOT _IO_EM_DI_21)
            AND (NOT HMI_Stop)
            AND (NOT _IO_EM_DI_22)
            AND (NOT Start.0)
            AND (NOT Next.0)
            AND (NOT Move1)
            AND (NOT Move2)
            AND (NOT Move3);

(* ==================== 5. 主状态机 ==================== *)
CASE State OF

    (* ------------------------------------------------------------------ *)
    (* 0: IDLE - 空闲等待 点动 / 记录 / 归中 / 启动绘制                    *)
    (* ------------------------------------------------------------------ *)
    0:
        IF CanStart AND (((_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)))
                      OR ((_IO_EM_DI_25 OR HMI_JogZUp)   AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)))) THEN
            (* 5A. Z 轴手动点动 (按住走、松手停；同时按下上下键安全不动作) *)
            State := 50;

        ELSIF CanStart AND CalRecRise THEN
            (* 5B. DI-26 / HMI_CalRecord 记录当前 Z 轴位置，自动区分顶/底层 *)
            IF (ZCalCount = 0) OR (ZCalCount >= 2) THEN
                Z_Cal1    := ZCurPos;
                ZCalCount := 1;
                ZCalReady := FALSE;
            ELSE
                Z_Cal2    := ZCurPos;
                ZCalCount := 2;
                IF Z_Cal1 <= Z_Cal2 THEN
                    Z_Bottom := Z_Cal1;
                    Z_Top    := Z_Cal2;
                ELSE
                    Z_Bottom := Z_Cal2;
                    Z_Top    := Z_Cal1;
                END_IF;
                Z_Mid     := (Z_Top + Z_Bottom) * 0.5;
                ZCalReady := FALSE;
            END_IF;

        ELSIF CanStart AND CalGoRise AND (ZCalCount >= 2) THEN
            (* 5C. DI-27 / HMI_CalGoMid 确认标定并自动将 Z 轴移至中层 Z_Mid *)
            Z_Mid     := (Z_Top + Z_Bottom) * 0.5;
            ZCalReady := FALSE;
            State     := 40;

        ELSIF CanStart AND StartRise THEN
            (* 5D. DI-23 / HMI_StartHNUST 启动 "HNUST" 完整绘制 *)
            (* 5.1 快照保存原有 XY 速度 *)
            SavedSpeed1   := speed1;
            SavedSpeed2   := speed2;
            SpeedSaved    := TRUE;
            SpeedModified := FALSE;

            (* 5.2 按参数动态生成 25 点 "HNUST" 轨迹表 *)
            Pitch := CharW + CharGap;
            YTop  := OriginY;
            YMid  := OriginY + CharH * 0.5;
            YBot  := OriginY + CharH;

            (* --- 字母 H (3 笔: 左竖 / 中横 / 右竖) --- *)
            X0 := OriginX;
            X1 := X0 + CharW;
            PtX[1] := X0;  PtY[1] := YTop; PtPen[1] := FALSE; PtDiag[1] := FALSE;
            PtX[2] := X0;  PtY[2] := YBot; PtPen[2] := TRUE;  PtDiag[2] := FALSE;
            PtX[3] := X0;  PtY[3] := YMid; PtPen[3] := FALSE; PtDiag[3] := FALSE;
            PtX[4] := X1;  PtY[4] := YMid; PtPen[4] := TRUE;  PtDiag[4] := FALSE;
            PtX[5] := X1;  PtY[5] := YTop; PtPen[5] := FALSE; PtDiag[5] := FALSE;
            PtX[6] := X1;  PtY[6] := YBot; PtPen[6] := TRUE;  PtDiag[6] := FALSE;

            (* --- 字母 N (1 笔连写: 左下 -> 左上 -> 右下斜线 -> 右上) --- *)
            X0 := OriginX + Pitch;
            X1 := X0 + CharW;
            PtX[7]  := X0; PtY[7]  := YBot; PtPen[7]  := FALSE; PtDiag[7]  := FALSE;
            PtX[8]  := X0; PtY[8]  := YTop; PtPen[8]  := TRUE;  PtDiag[8]  := FALSE;
            PtX[9]  := X1; PtY[9]  := YBot; PtPen[9]  := TRUE;  PtDiag[9]  := TRUE;
            PtX[10] := X1; PtY[10] := YTop; PtPen[10] := TRUE;  PtDiag[10] := FALSE;

            (* --- 字母 U (1 笔连写: 左上 -> 左下 -> 右下 -> 右上) --- *)
            X0 := OriginX + 2.0 * Pitch;
            X1 := X0 + CharW;
            PtX[11] := X0; PtY[11] := YTop; PtPen[11] := FALSE; PtDiag[11] := FALSE;
            PtX[12] := X0; PtY[12] := YBot; PtPen[12] := TRUE;  PtDiag[12] := FALSE;
            PtX[13] := X1; PtY[13] := YBot; PtPen[13] := TRUE;  PtDiag[13] := FALSE;
            PtX[14] := X1; PtY[14] := YTop; PtPen[14] := TRUE;  PtDiag[14] := FALSE;

            (* --- 字母 S (1 笔连写: 右上->左上->左中->右中->右下->左下) --- *)
            X0 := OriginX + 3.0 * Pitch;
            X1 := X0 + CharW;
            PtX[15] := X1; PtY[15] := YTop; PtPen[15] := FALSE; PtDiag[15] := FALSE;
            PtX[16] := X0; PtY[16] := YTop; PtPen[16] := TRUE;  PtDiag[16] := FALSE;
            PtX[17] := X0; PtY[17] := YMid; PtPen[17] := TRUE;  PtDiag[17] := FALSE;
            PtX[18] := X1; PtY[18] := YMid; PtPen[18] := TRUE;  PtDiag[18] := FALSE;
            PtX[19] := X1; PtY[19] := YBot; PtPen[19] := TRUE;  PtDiag[19] := FALSE;
            PtX[20] := X0; PtY[20] := YBot; PtPen[20] := TRUE;  PtDiag[20] := FALSE;

            (* --- 字母 T (2 笔: 顶横 / 中竖) --- *)
            X0   := OriginX + 4.0 * Pitch;
            X1   := X0 + CharW;
            XMid := X0 + CharW * 0.5;
            PtX[21] := X0;   PtY[21] := YTop; PtPen[21] := FALSE; PtDiag[21] := FALSE;
            PtX[22] := X1;   PtY[22] := YTop; PtPen[22] := TRUE;  PtDiag[22] := FALSE;
            PtX[23] := XMid; PtY[23] := YTop; PtPen[23] := FALSE; PtDiag[23] := FALSE;
            PtX[24] := XMid; PtY[24] := YBot; PtPen[24] := TRUE;  PtDiag[24] := FALSE;

            (* --- 归位节点: 抬笔返回原点 (0.0, 0.0) --- *)
            PtX[25] := 0.0;  PtY[25] := 0.0;  PtPen[25] := FALSE; PtDiag[25] := FALSE;

            (* 5.3 初始化节点索引并先执行一次安全抬笔确认 *)
            TOTAL_NODES := 25;
            Idx     := 1;
            CurPen  := FALSE;
            Pos3    := Z_UP;
            ZCurPos := Z_UP;
            Move3   := TRUE;
            State   := 11;

        ELSIF CanStart AND DynRise AND (HMI_DynCount >= 2) THEN
            (* 5E. HMI_StartDyn 启动 AI 规划的动态轨迹表绘制 (最多 100 节点，含 PLC 侧边界钳位) *)
            SavedSpeed1   := speed1;
            SavedSpeed2   := speed2;
            SpeedSaved    := TRUE;
            SpeedModified := FALSE;

            TOTAL_NODES := HMI_DynCount;
            IF TOTAL_NODES > 100 THEN TOTAL_NODES := 100; END_IF;

            FOR CopyIdx := 1 TO TOTAL_NODES DO
                TmpX := HMI_DynX[CopyIdx];
                IF TmpX < 0.0  THEN TmpX := 0.0;  END_IF;
                IF TmpX > 80.0 THEN TmpX := 80.0; END_IF;
                TmpY := HMI_DynY[CopyIdx];
                IF TmpY < 0.0  THEN TmpY := 0.0;  END_IF;
                IF TmpY > 60.0 THEN TmpY := 60.0; END_IF;

                PtX[CopyIdx]    := TmpX;
                PtY[CopyIdx]    := TmpY;
                PtPen[CopyIdx]  := HMI_DynPen[CopyIdx];
                PtDiag[CopyIdx] := HMI_DynDiag[CopyIdx];
            END_FOR;

            Idx     := 1;
            CurPen  := FALSE;
            Pos3    := Z_UP;
            ZCurPos := Z_UP;
            Move3   := TRUE;
            State   := 11;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 11~12: 启动安全抬笔 (防止启动前笔头处于落笔位刮纸)                  *)
    (* ------------------------------------------------------------------ *)
    11:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := FALSE;
            WaitIn := FALSE;
            State  := 12;
        END_IF;

    12:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            State := 20;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 20: CHECK_PEN - 检查流程是否结束及当前节点是否需要切换抬/落笔        *)
    (* ------------------------------------------------------------------ *)
    20:
        IF Idx > TOTAL_NODES THEN
            Move1 := FALSE;
            Move2 := FALSE;
            Move3 := FALSE;
            IF SpeedSaved AND SpeedModified THEN
                speed1 := SavedSpeed1;
                speed2 := SavedSpeed2;
            END_IF;
            SpeedModified := FALSE;
            SpeedSaved    := FALSE;
            State         := 0;
        ELSIF (PtPen[Idx] AND (NOT CurPen)) OR ((NOT PtPen[Idx]) AND CurPen) THEN
            IF PtPen[Idx] THEN
                Pos3 := Z_DOWN;
            ELSE
                Pos3 := Z_UP;
            END_IF;
            ZCurPos := Pos3;
            Move3   := TRUE;
            State   := 21;
        ELSE
            State := 30;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 21~22: Z 轴到位等待 + 步间释放延时                                  *)
    (* ------------------------------------------------------------------ *)
    21:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := PtPen[Idx];
            WaitIn := FALSE;
            State  := 22;
        END_IF;

    22:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            State := 30;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 30: XY_SETUP - 若为斜线段则动态比例调速，然后触发 XY 绝对定位        *)
    (* ------------------------------------------------------------------ *)
    30:
        IF PtDiag[Idx] AND (Idx > 1) THEN
            IF PtX[Idx] >= PtX[Idx - 1] THEN
                dx := PtX[Idx] - PtX[Idx - 1];
            ELSE
                dx := PtX[Idx - 1] - PtX[Idx];
            END_IF;

            IF PtY[Idx] >= PtY[Idx - 1] THEN
                dy := PtY[Idx] - PtY[Idx - 1];
            ELSE
                dy := PtY[Idx - 1] - PtY[Idx];
            END_IF;

            SegLenSq := dx * dx + dy * dy;
            IF SegLenSq > 0.0001 THEN
                SegLen := SQRT(SegLenSq);
                IF SavedSpeed1 < SavedSpeed2 THEN
                    BaseSpd := SavedSpeed1;
                ELSE
                    BaseSpd := SavedSpeed2;
                END_IF;
                IF BaseSpd <= 0.0 THEN
                    BaseSpd := 10.0;
                END_IF;

                IF dx > 0.001 THEN
                    speed1 := BaseSpd * (dx / SegLen);
                ELSE
                    speed1 := SavedSpeed1;
                END_IF;
                IF dy > 0.001 THEN
                    speed2 := BaseSpd * (dy / SegLen);
                ELSE
                    speed2 := SavedSpeed2;
                END_IF;
                SpeedModified := TRUE;
            END_IF;
        END_IF;

        Pos1  := PtX[Idx];
        Pos2  := PtY[Idx];
        Move1 := TRUE;
        Move2 := TRUE;
        State := 31;

    (* ------------------------------------------------------------------ *)
    (* 31~32: XY 双轴到位等待 + 恢复原速 + 步间释放延时                     *)
    (* ------------------------------------------------------------------ *)
    31:
        Move1  := TRUE;
        Move2  := TRUE;
        WaitIn := Done1 AND Done2;
        WaitPT := T_XY_SETTLE;
        IF TON_Wait.Q THEN
            Move1 := FALSE;
            Move2 := FALSE;
            IF SpeedModified THEN
                speed1        := SavedSpeed1;
                speed2        := SavedSpeed2;
                SpeedModified := FALSE;
            END_IF;
            WaitIn := FALSE;
            State  := 32;
        END_IF;

    32:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            Idx   := Idx + 1;
            State := 20;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 40~42: DI-27 / HMI_CalGoMid 标定确认 - 自动移至中层 Z_Mid           *)
    (* ------------------------------------------------------------------ *)
    40:
        Pos3    := Z_Mid;
        ZCurPos := Z_Mid;
        Move3   := TRUE;
        State   := 41;

    41:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := FALSE;
            WaitIn := FALSE;
            State  := 42;
        END_IF;

    42:
        GapIn := TRUE;
        GapPT := T_STEP_GAP;
        IF TON_Gap.Q THEN
            GapIn     := FALSE;
            ZCalReady := TRUE;
            State     := 0;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 50~52: DI-24/25 与 HMI_JogZDown/Up 微步连续点动 (松手即停)          *)
    (* ------------------------------------------------------------------ *)
    50:
        IF (_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)) THEN
            ZCurPos := ZCurPos - Z_JOG_STEP;
            Pos3    := ZCurPos;
            Move3   := TRUE;
            State   := 51;
        ELSIF (_IO_EM_DI_25 OR HMI_JogZUp) AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)) THEN
            ZCurPos := ZCurPos + Z_JOG_STEP;
            Pos3    := ZCurPos;
            Move3   := TRUE;
            State   := 51;
        ELSE
            Move3   := FALSE;
            State   := 0;
        END_IF;

    51:
        Move3 := TRUE;
        IF Done3 THEN
            Move3 := FALSE;
            State := 52;
        END_IF;

    52:
        GapIn := TRUE;
        GapPT := T_JOG_GAP;
        IF TON_Gap.Q THEN
            GapIn := FALSE;
            IF ((_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)))
            OR ((_IO_EM_DI_25 OR HMI_JogZUp)   AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown))) THEN
                State := 50;
            ELSE
                State := 0;
            END_IF;
        END_IF;

    ELSE
        Move1 := FALSE;
        Move2 := FALSE;
        Move3 := FALSE;
        State := 0;

END_CASE;

(* ==================== 6. 定时器统一单点调用 ==================== *)
TON_Wait(IN := WaitIn, PT := WaitPT);
TON_Gap(IN := GapIn, PT := GapPT);

(* ==================== 7. 实时镜像状态与计算结果至 Optix 全局变量 ==================== *)
HMI_State       := State;
HMI_Idx         := Idx;
IF State = 0 THEN
    HMI_Progress := 0;
ELSIF (State >= 11) AND (State <= 32) THEN
    HMI_Progress := ((Idx - 1) * 100) / TOTAL_NODES;
    IF HMI_Progress < 0   THEN HMI_Progress := 0;   END_IF;
    IF HMI_Progress > 100 THEN HMI_Progress := 100; END_IF;
END_IF;

HMI_CanStart    := CanStart;
HMI_CurPen      := CurPen;
HMI_DiagActive  := SpeedModified;
HMI_ZCalCount   := ZCalCount;
HMI_ZCalReady   := ZCalReady;
HMI_ZCurPos     := ZCurPos;
HMI_ZBottom     := Z_Bottom;
HMI_ZTop        := Z_Top;
HMI_ZMid        := Z_Mid;
HMI_FootprintX2 := OriginX + 5.0 * CharW + 4.0 * CharGap;
HMI_FootprintY2 := OriginY + CharH;
