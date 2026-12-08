(* ============================================================================
   POU 名称: Draw_HNUST (罗克韦尔 Micro850 CCW 结构化文本 ST 程序 - V5.0 工程加固版)
   架构约束:
     - 严格遵守 ADR-0001: 既有 Main / Action 梯形图零改动，通过全局 Axis1~3 与轴控接口共存。
     - 遵循 ADR-0009:
       1. 实测反馈与诊断: 调用 MC_ReadActualPosition / MC_ReadAxisError 输出 HMI_ActPos1~3 / HMI_ErrID1~3。
       2. 双态通信看门狗: 监测 HMI_Heartbeat (1500ms 超时清零点动/启动位并置位 HMI_CommLost)。
       3. Z 轴安全与调平: Z 点动强制软件行程限位 [HMI_ZSoftMin, HMI_ZSoftMax]；兼容两点示教与三点平面调平 (±2.5mm 限幅)。
       4. CNC 运行控制: 支持暂停/断点续写 (State 60 HOLD)、单步模式 (HMI_SingleStep)、空跑验证 (HMI_DryRun)、速度倍率 (25~200%)。
       5. 混合双模式动态轨迹通道: <=100 点单包原子自跑；>100 点分片续传队列 (Seq/Crc/Ack/IsLastBatch 原子握手)。
       6. 严格遵守 CCW (ISaGRAF) 规范: 同一 TON 实例全程序仅在末尾单点调用一次。
   ============================================================================ *)

(* ==================== 0. 三轴实测位置与轴报警码实时读取 (不修改 Main) ==================== *)
ReadPos1(AxisIn := Axis1, Enable := TRUE);
ReadPos2(AxisIn := Axis2, Enable := TRUE);
ReadPos3(AxisIn := Axis3, Enable := TRUE);
ReadErr1(AxisIn := Axis1, Enable := TRUE);
ReadErr2(AxisIn := Axis2, Enable := TRUE);
ReadErr3(AxisIn := Axis3, Enable := TRUE);

IF ReadPos1.Valid THEN HMI_ActPos1 := ReadPos1.Position; ELSE HMI_ActPos1 := Pos1; END_IF;
IF ReadPos2.Valid THEN HMI_ActPos2 := ReadPos2.Position; ELSE HMI_ActPos2 := Pos2; END_IF;
IF ReadPos3.Valid THEN HMI_ActPos3 := ReadPos3.Position; ELSE HMI_ActPos3 := ZCurPos; END_IF;

IF ReadErr1.Valid THEN HMI_ErrID1 := ANY_TO_DINT(ReadErr1.AxisErrorID); ELSE HMI_ErrID1 := 0; END_IF;
IF ReadErr2.Valid THEN HMI_ErrID2 := ANY_TO_DINT(ReadErr2.AxisErrorID); ELSE HMI_ErrID2 := 0; END_IF;
IF ReadErr3.Valid THEN HMI_ErrID3 := ANY_TO_DINT(ReadErr3.AxisErrorID); ELSE HMI_ErrID3 := 0; END_IF;

(* ==================== 1. 首次扫描赋默认参数（允许 Optix 在线修改） ==================== *)
IF NOT ParamInited THEN
    IF HMI_OriginX       <= 0.0 THEN HMI_OriginX       := 4.0;   END_IF;
    IF HMI_OriginY       <= 0.0 THEN HMI_OriginY       := 20.0;  END_IF;
    IF HMI_CharW         <= 0.0 THEN HMI_CharW         := 10.0;  END_IF;
    IF HMI_CharH         <= 0.0 THEN HMI_CharH         := 20.0;  END_IF;
    IF HMI_CharGap       <= 0.0 THEN HMI_CharGap       := 3.0;   END_IF;
    IF HMI_ZJogStep      <= 0.0 THEN HMI_ZJogStep      := 1.0;   END_IF;
    IF HMI_T_XY_ms       <= 0   THEN HMI_T_XY_ms       := 400;   END_IF;
    IF HMI_T_Z_ms        <= 0   THEN HMI_T_Z_ms        := 1500;  END_IF;
    IF HMI_T_Gap_ms      <= 0   THEN HMI_T_Gap_ms      := 400;   END_IF;
    IF HMI_ZSoftMin      >= 0.0 THEN HMI_ZSoftMin      := -35.0; END_IF;
    IF HMI_ZSoftMax      <= 0.0 THEN HMI_ZSoftMax      := 25.0;  END_IF;
    IF HMI_SpeedOverride <= 0   THEN HMI_SpeedOverride := 100;   END_IF;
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

IF HMI_ZSoftMin < -45.0 THEN HMI_ZSoftMin := -45.0; END_IF;
IF HMI_ZSoftMin > -5.0  THEN HMI_ZSoftMin := -5.0;  END_IF;
IF HMI_ZSoftMax < 5.0   THEN HMI_ZSoftMax := 5.0;   END_IF;
IF HMI_ZSoftMax > 40.0  THEN HMI_ZSoftMax := 40.0;  END_IF;

IF HMI_SpeedOverride < 25  THEN HMI_SpeedOverride := 25;  END_IF;
IF HMI_SpeedOverride > 200 THEN HMI_SpeedOverride := 200; END_IF;

IF HMI_BedSlopeX < -0.03125 THEN HMI_BedSlopeX := -0.03125; END_IF;
IF HMI_BedSlopeX >  0.03125 THEN HMI_BedSlopeX :=  0.03125; END_IF;
IF HMI_BedSlopeY < -0.04166 THEN HMI_BedSlopeY := -0.04166; END_IF;
IF HMI_BedSlopeY >  0.04166 THEN HMI_BedSlopeY :=  0.04166; END_IF;

T_XY_SETTLE  := ANY_TO_TIME(HMI_T_XY_ms);
T_Z_SETTLE   := ANY_TO_TIME(HMI_T_Z_ms);
T_STEP_GAP   := ANY_TO_TIME(HMI_T_Gap_ms);
T_JOG_GAP    := T#30ms;
T_HB_TIMEOUT := T#1500ms;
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

(* ==================== 2. 通信心跳看门狗 + 软硬双控上升沿检测 ==================== *)
HbChanged := (HMI_Heartbeat <> PrevHb);
PrevHb    := HMI_Heartbeat;
HbIn      := HMI_HbEnable AND (NOT HbChanged);
HbPT      := T_HB_TIMEOUT;

IF HbChanged THEN
    HMI_CommLost := FALSE;
ELSIF TON_Hb.Q THEN
    HMI_CommLost   := TRUE;
    (* 断线瞬间强制清零所有 HMI 点动/触发位，彻底杜绝卡键撞机 *)
    HMI_JogZDown   := FALSE;
    HMI_JogZUp     := FALSE;
    HMI_StartHNUST := FALSE;
    HMI_StartDyn   := FALSE;
    IF (State >= 50) AND (State <= 52) THEN
        Move3 := FALSE;
        State := 0;
    ELSIF BatchActive AND (State >= 20) AND (State <= 32) THEN
        HMI_Hold := TRUE;
    END_IF;
END_IF;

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
    ZCurPos           := 0.0;
    ZCalCount         := 0;
    ZCalReady         := FALSE;
    HMI_ZSoftLimitHit := FALSE;
END_IF;
PrevHome := Home;

(* ==================== 3. 最高优先级安全中止保护 ==================== *)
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
    BatchActive   := FALSE;
    BatchIsLast   := TRUE;
    HMI_Hold      := FALSE;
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
            AND (NOT Move3)
            AND (HMI_ErrID1 = 0)
            AND (HMI_ErrID2 = 0)
            AND (HMI_ErrID3 = 0);

(* ==================== 5. 主状态机 ==================== *)
CASE State OF

    (* ------------------------------------------------------------------ *)
    (* 0: IDLE - 空闲等待 点动 / 记录 / 归中 / 启动绘制                    *)
    (* ------------------------------------------------------------------ *)
    0:
        IF CanStart AND (((_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)))
                      OR ((_IO_EM_DI_25 OR HMI_JogZUp)   AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)))) THEN
            State := 50;

        ELSIF CanStart AND CalRecRise THEN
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
            Z_Mid     := (Z_Top + Z_Bottom) * 0.5;
            ZCalReady := FALSE;
            State     := 40;

        ELSIF CanStart AND StartRise THEN
            SavedSpeed1   := speed1;
            SavedSpeed2   := speed2;
            SpeedSaved    := TRUE;
            SpeedModified := FALSE;
            BatchActive   := FALSE;
            BatchIsLast   := TRUE;
            HMI_Hold      := FALSE;

            Pitch := CharW + CharGap;
            YTop  := OriginY;
            YMid  := OriginY + CharH * 0.5;
            YBot  := OriginY + CharH;

            (* --- 字母 H --- *)
            X0 := OriginX; X1 := X0 + CharW;
            PtX[1] := X0;  PtY[1] := YTop; PtPen[1] := FALSE; PtDiag[1] := FALSE;
            PtX[2] := X0;  PtY[2] := YBot; PtPen[2] := TRUE;  PtDiag[2] := FALSE;
            PtX[3] := X0;  PtY[3] := YMid; PtPen[3] := FALSE; PtDiag[3] := FALSE;
            PtX[4] := X1;  PtY[4] := YMid; PtPen[4] := TRUE;  PtDiag[4] := FALSE;
            PtX[5] := X1;  PtY[5] := YTop; PtPen[5] := FALSE; PtDiag[5] := FALSE;
            PtX[6] := X1;  PtY[6] := YBot; PtPen[6] := TRUE;  PtDiag[6] := FALSE;

            (* --- 字母 N --- *)
            X0 := OriginX + Pitch; X1 := X0 + CharW;
            PtX[7]  := X0; PtY[7]  := YBot; PtPen[7]  := FALSE; PtDiag[7]  := FALSE;
            PtX[8]  := X0; PtY[8]  := YTop; PtPen[8]  := TRUE;  PtDiag[8]  := FALSE;
            PtX[9]  := X1; PtY[9]  := YBot; PtPen[9]  := TRUE;  PtDiag[9]  := TRUE;
            PtX[10] := X1; PtY[10] := YTop; PtPen[10] := TRUE;  PtDiag[10] := FALSE;

            (* --- 字母 U --- *)
            X0 := OriginX + 2.0 * Pitch; X1 := X0 + CharW;
            PtX[11] := X0; PtY[11] := YTop; PtPen[11] := FALSE; PtDiag[11] := FALSE;
            PtX[12] := X0; PtY[12] := YBot; PtPen[12] := TRUE;  PtDiag[12] := FALSE;
            PtX[13] := X1; PtY[13] := YBot; PtPen[13] := TRUE;  PtDiag[13] := FALSE;
            PtX[14] := X1; PtY[14] := YTop; PtPen[14] := TRUE;  PtDiag[14] := FALSE;

            (* --- 字母 S --- *)
            X0 := OriginX + 3.0 * Pitch; X1 := X0 + CharW;
            PtX[15] := X1; PtY[15] := YTop; PtPen[15] := FALSE; PtDiag[15] := FALSE;
            PtX[16] := X0; PtY[16] := YTop; PtPen[16] := TRUE;  PtDiag[16] := FALSE;
            PtX[17] := X0; PtY[17] := YMid; PtPen[17] := TRUE;  PtDiag[17] := FALSE;
            PtX[18] := X1; PtY[18] := YMid; PtPen[18] := TRUE;  PtDiag[18] := FALSE;
            PtX[19] := X1; PtY[19] := YBot; PtPen[19] := TRUE;  PtDiag[19] := FALSE;
            PtX[20] := X0; PtY[20] := YBot; PtPen[20] := TRUE;  PtDiag[20] := FALSE;

            (* --- 字母 T --- *)
            X0 := OriginX + 4.0 * Pitch; X1 := X0 + CharW; XMid := X0 + CharW * 0.5;
            PtX[21] := X0;   PtY[21] := YTop; PtPen[21] := FALSE; PtDiag[21] := FALSE;
            PtX[22] := X1;   PtY[22] := YTop; PtPen[22] := TRUE;  PtDiag[22] := FALSE;
            PtX[23] := XMid; PtY[23] := YTop; PtPen[23] := FALSE; PtDiag[23] := FALSE;
            PtX[24] := XMid; PtY[24] := YBot; PtPen[24] := TRUE;  PtDiag[24] := FALSE;

            (* --- 归位节点 --- *)
            PtX[25] := 0.0;  PtY[25] := 0.0;  PtPen[25] := FALSE; PtDiag[25] := FALSE;

            TOTAL_NODES := 25;
            Idx     := 1;
            CurPen  := FALSE;
            Pos3    := Z_UP;
            ZCurPos := Z_UP;
            Move3   := TRUE;
            State   := 11;

        ELSIF CanStart AND DynRise AND (HMI_DynCount >= 2) THEN
            (* 5E. 混合双模式动态轨迹启动: 原子校验 + 边界钳位 + 分片状态初始化 *)
            TOTAL_NODES := HMI_DynCount;
            IF TOTAL_NODES > 100 THEN TOTAL_NODES := 100; END_IF;

            CalcCrc := 0;
            FOR CopyIdx := 1 TO TOTAL_NODES DO
                TmpX := HMI_DynX[CopyIdx];
                IF TmpX < 0.0  THEN TmpX := 0.0;  END_IF;
                IF TmpX > 80.0 THEN TmpX := 80.0; END_IF;
                TmpY := HMI_DynY[CopyIdx];
                IF TmpY < 0.0  THEN TmpY := 0.0;  END_IF;
                IF TmpY > 60.0 THEN TmpY := 60.0; END_IF;

                (* 校验和按 0.1mm 栅格量化: +0.25 使 截断/四舍五入 两种 REAL->DINT 语义结果一致，与 C# 端严格对齐 *)
                CalcCrc := CalcCrc + ANY_TO_DINT(TmpX * 10.0 + 0.25) + ANY_TO_DINT(TmpY * 10.0 + 0.25);
                IF HMI_DynPen[CopyIdx]  THEN CalcCrc := CalcCrc + 3; END_IF;
                IF HMI_DynDiag[CopyIdx] THEN CalcCrc := CalcCrc + 7; END_IF;

                PtX[CopyIdx]    := TmpX;
                PtY[CopyIdx]    := TmpY;
                PtPen[CopyIdx]  := HMI_DynPen[CopyIdx];
                PtDiag[CopyIdx] := HMI_DynDiag[CopyIdx];
            END_FOR;

            IF (HMI_DynSeq > 0) AND (CalcCrc <> HMI_DynCrc) THEN
                HMI_DynErr := TRUE;
            ELSE
                HMI_DynErr      := FALSE;
                HMI_DynAckSeq   := HMI_DynSeq;
                LastAcceptedSeq := HMI_DynSeq;
                BatchIsLast     := HMI_DynIsLast;
                BatchActive     := NOT HMI_DynIsLast;
                HMI_Hold        := FALSE;

                SavedSpeed1   := speed1;
                SavedSpeed2   := speed2;
                SpeedSaved    := TRUE;
                SpeedModified := FALSE;

                Idx     := 1;
                CurPen  := FALSE;
                Pos3    := Z_UP;
                ZCurPos := Z_UP;
                Move3   := TRUE;
                State   := 11;
            END_IF;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 11~12: 启动安全抬笔                                                 *)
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
    (* 20: CHECK_PEN - 检查暂停 / 批次结束 / 空跑 / 三点平面调平与笔态切换   *)
    (* ------------------------------------------------------------------ *)
    20:
        IF HMI_Hold THEN
            State := 61;
        ELSIF Idx > TOTAL_NODES THEN
            IF BatchActive THEN
                (* 当前分片结束，安全抬笔等待上位机续传下一分片 *)
                IF CurPen THEN
                    Pos3    := Z_UP;
                    ZCurPos := Z_UP;
                    Move3   := TRUE;
                    State   := 71;
                ELSE
                    State := 70;
                END_IF;
            ELSE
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
            END_IF;
        ELSE
            TargetPen := PtPen[Idx] AND (NOT HMI_DryRun);
            IF TargetPen THEN
                BedComp := 0.0;
                IF HMI_BedLvlEnable THEN
                    BedComp := HMI_BedSlopeX * PtX[Idx] + HMI_BedSlopeY * PtY[Idx];
                    IF BedComp < -2.5 THEN BedComp := -2.5; END_IF;
                    IF BedComp >  2.5 THEN BedComp :=  2.5; END_IF;
                END_IF;
                TargetZ := Z_DOWN + BedComp;
                IF TargetZ < HMI_ZSoftMin THEN TargetZ := HMI_ZSoftMin; END_IF;
                IF TargetZ > HMI_ZSoftMax THEN TargetZ := HMI_ZSoftMax; END_IF;
            ELSE
                TargetZ := Z_UP;
            END_IF;

            IF (TargetPen <> CurPen) OR (TargetPen AND HMI_BedLvlEnable AND ((TargetZ - ZCurPos > 0.15) OR (ZCurPos - TargetZ > 0.15))) THEN
                Pos3    := TargetZ;
                ZCurPos := TargetZ;
                Move3   := TRUE;
                State   := 21;
            ELSE
                State := 30;
            END_IF;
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
            CurPen := TargetPen;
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
    (* 30: XY_SETUP - 叠加进给速度倍率 (25..200%) 与斜线比例调速            *)
    (* ------------------------------------------------------------------ *)
    30:
        OvFactor := ANY_TO_REAL(HMI_SpeedOverride) / 100.0;
        IF PtDiag[Idx] AND (Idx > 1) THEN
            IF PtX[Idx] >= PtX[Idx - 1] THEN dx := PtX[Idx] - PtX[Idx - 1]; ELSE dx := PtX[Idx - 1] - PtX[Idx]; END_IF;
            IF PtY[Idx] >= PtY[Idx - 1] THEN dy := PtY[Idx] - PtY[Idx - 1]; ELSE dy := PtY[Idx - 1] - PtY[Idx]; END_IF;
            SegLenSq := dx * dx + dy * dy;
            IF SegLenSq > 0.0001 THEN
                SegLen := SQRT(SegLenSq);
                IF SavedSpeed1 < SavedSpeed2 THEN BaseSpd := SavedSpeed1; ELSE BaseSpd := SavedSpeed2; END_IF;
                IF BaseSpd <= 0.0 THEN BaseSpd := 10.0; END_IF;
                BaseSpd := BaseSpd * OvFactor;
                IF dx > 0.001 THEN speed1 := BaseSpd * (dx / SegLen); ELSE speed1 := SavedSpeed1 * OvFactor; END_IF;
                IF dy > 0.001 THEN speed2 := BaseSpd * (dy / SegLen); ELSE speed2 := SavedSpeed2 * OvFactor; END_IF;
                SpeedModified := TRUE;
            END_IF;
        ELSIF HMI_SpeedOverride <> 100 THEN
            speed1 := SavedSpeed1 * OvFactor;
            speed2 := SavedSpeed2 * OvFactor;
            SpeedModified := TRUE;
        END_IF;

        Pos1  := PtX[Idx];
        Pos2  := PtY[Idx];
        Move1 := TRUE;
        Move2 := TRUE;
        State := 31;

    (* ------------------------------------------------------------------ *)
    (* 31~32: XY 双轴到位等待 + 恢复原速 + 单步判定                         *)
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
            IF HMI_SingleStep AND (Idx <= TOTAL_NODES) THEN
                HMI_Hold := TRUE;
                State    := 61;
            ELSE
                State := 20;
            END_IF;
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
    (* 50~52: DI-24/25 与 HMI_JogZDown/Up 微步点动 (带软件行程硬钳位)       *)
    (* ------------------------------------------------------------------ *)
    50:
        IF (_IO_EM_DI_24 OR HMI_JogZDown) AND (NOT (_IO_EM_DI_25 OR HMI_JogZUp)) THEN
            IF (ZCurPos - Z_JOG_STEP) < HMI_ZSoftMin THEN
                ZCurPos           := HMI_ZSoftMin;
                HMI_ZSoftLimitHit := TRUE;
                Move3             := FALSE;
                State             := 0;
            ELSE
                HMI_ZSoftLimitHit := FALSE;
                ZCurPos := ZCurPos - Z_JOG_STEP;
                Pos3    := ZCurPos;
                Move3   := TRUE;
                State   := 51;
            END_IF;
        ELSIF (_IO_EM_DI_25 OR HMI_JogZUp) AND (NOT (_IO_EM_DI_24 OR HMI_JogZDown)) THEN
            IF (ZCurPos + Z_JOG_STEP) > HMI_ZSoftMax THEN
                ZCurPos           := HMI_ZSoftMax;
                HMI_ZSoftLimitHit := TRUE;
                Move3             := FALSE;
                State             := 0;
            ELSE
                HMI_ZSoftLimitHit := FALSE;
                ZCurPos := ZCurPos + Z_JOG_STEP;
                Pos3    := ZCurPos;
                Move3   := TRUE;
                State   := 51;
            END_IF;
        ELSE
            Move3 := FALSE;
            State := 0;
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

    (* ------------------------------------------------------------------ *)
    (* 60~61: HOLD / RESUME - 作业暂停与断点续写 (安全抬笔冻结 Idx)         *)
    (* ------------------------------------------------------------------ *)
    61:
        IF CurPen THEN
            Pos3    := Z_UP;
            ZCurPos := Z_UP;
            Move3   := TRUE;
            WaitIn  := Done3;
            WaitPT  := T_Z_SETTLE;
            IF TON_Wait.Q THEN
                Move3  := FALSE;
                CurPen := FALSE;
                WaitIn := FALSE;
                State  := 60;
            END_IF;
        ELSE
            Move1 := FALSE;
            Move2 := FALSE;
            Move3 := FALSE;
            State := 60;
        END_IF;

    60:
        Move1 := FALSE;
        Move2 := FALSE;
        Move3 := FALSE;
        IF (NOT HMI_Hold) AND (NOT HMI_CommLost) AND Status1 AND Status2 AND Status3 AND (HMI_ErrID1 = 0) AND (HMI_ErrID2 = 0) AND (HMI_ErrID3 = 0) THEN
            State := 20;
        END_IF;

    (* ------------------------------------------------------------------ *)
    (* 70~71: WAIT_NEXT_BATCH - 分片续传队列批间安全抬笔握手                *)
    (* ------------------------------------------------------------------ *)
    71:
        Move3  := TRUE;
        WaitIn := Done3;
        WaitPT := T_Z_SETTLE;
        IF TON_Wait.Q THEN
            Move3  := FALSE;
            CurPen := FALSE;
            WaitIn := FALSE;
            State  := 70;
        END_IF;

    70:
        Move1 := FALSE;
        Move2 := FALSE;
        Move3 := FALSE;
        IF (NOT HMI_CommLost) AND (NOT HMI_Hold) AND (HMI_DynSeq > LastAcceptedSeq) AND (HMI_DynCount >= 1) THEN
            TOTAL_NODES := HMI_DynCount;
            IF TOTAL_NODES > 100 THEN TOTAL_NODES := 100; END_IF;

            CalcCrc := 0;
            FOR CopyIdx := 1 TO TOTAL_NODES DO
                TmpX := HMI_DynX[CopyIdx];
                IF TmpX < 0.0  THEN TmpX := 0.0;  END_IF;
                IF TmpX > 80.0 THEN TmpX := 80.0; END_IF;
                TmpY := HMI_DynY[CopyIdx];
                IF TmpY < 0.0  THEN TmpY := 0.0;  END_IF;
                IF TmpY > 60.0 THEN TmpY := 60.0; END_IF;

                (* 校验和按 0.1mm 栅格量化: +0.25 使 截断/四舍五入 两种 REAL->DINT 语义结果一致，与 C# 端严格对齐 *)
                CalcCrc := CalcCrc + ANY_TO_DINT(TmpX * 10.0 + 0.25) + ANY_TO_DINT(TmpY * 10.0 + 0.25);
                IF HMI_DynPen[CopyIdx]  THEN CalcCrc := CalcCrc + 3; END_IF;
                IF HMI_DynDiag[CopyIdx] THEN CalcCrc := CalcCrc + 7; END_IF;

                PtX[CopyIdx]    := TmpX;
                PtY[CopyIdx]    := TmpY;
                PtPen[CopyIdx]  := HMI_DynPen[CopyIdx];
                PtDiag[CopyIdx] := HMI_DynDiag[CopyIdx];
            END_FOR;

            IF CalcCrc <> HMI_DynCrc THEN
                HMI_DynErr := TRUE;
            ELSE
                HMI_DynErr      := FALSE;
                HMI_DynAckSeq   := HMI_DynSeq;
                LastAcceptedSeq := HMI_DynSeq;
                BatchIsLast     := HMI_DynIsLast;
                BatchActive     := NOT HMI_DynIsLast;
                Idx             := 1;
                State           := 20;
            END_IF;
        END_IF;

    ELSE
        Move1 := FALSE;
        Move2 := FALSE;
        Move3 := FALSE;
        State := 0;

END_CASE;

(* ==================== 6. 定时器统一单点调用 (CCW ISaGRAF 硬规则) ==================== *)
TON_Wait(IN := WaitIn, PT := WaitPT);
TON_Gap(IN := GapIn, PT := GapPT);
TON_Hb(IN := HbIn, PT := HbPT);

(* ==================== 7. 实时镜像状态与计算结果至 Optix 全局变量 ==================== *)
HMI_State := State;
HMI_Idx   := Idx;
IF State = 0 THEN
    HMI_Progress := 0;
ELSIF ((State >= 11) AND (State <= 32)) OR (State = 60) OR (State = 61) OR (State = 70) OR (State = 71) THEN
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
