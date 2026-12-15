using System;
using System.Collections.Generic;
using Common.UI.QTEUtility;
using GameData.Core.Collections;
using MystiaNightAI.AI;
using MystiaNightAI.Models;
using MystiaNightAI.Services;
using NightScene;
using NightScene.CookingUtility;
using NightScene.GuestManagementUtility;
using NightScene.Input;
using NightScene.Tiles;
using NightScene.UI;
using NightScene.UI.CookingUtility;
using NightScene.UI.GuestManagementUtility;
using NightScene.UI.HUDUtility;
using UnityEngine;

namespace MystiaNightAI.Automation;

// 밤 영업 자동 조작 상태 머신의 현재 단계 열거형
public enum AutoPlayPhase
{
    Disabled = 0,
    PausedSafety = 1,
    QtePlaying = 2,
    Planning = 3,
    MovingToTarget = 4,
    OpeningInteraction = 5,
    ExecutingPanel = 6
}

// 미스티아 이동, 상호작용 진입, UI 패널 조작, QTE 자동 연주 및 안전 대기를 총괄하는 자동 영업 컨트롤러
public sealed class NightAutoPlayController
{
    private const float defaultActionCooldownSec = 0.15f;
    private const float postCookStartCooldownSec = 0.30f;
    private const float postServeCooldownSec = 0.40f;
    private const float postThrowServeCooldownSec = 0.70f;
    private const float panelStepDelaySec = 0.10f;
    private const float panelOpenTimeoutSec = 5.00f;
    private const float blacklistDurationSec = 2.00f;

    private readonly PlayerMovementController movementController = new();
    private readonly QteAutoPlayer qteAutoPlayer = new();
    private readonly CookingPanelSession cookingSession = new();
    private readonly Dictionary<string, float> blacklistedActionTimers = new(StringComparer.Ordinal);

    private AutoPlayPhase currentPhase = AutoPlayPhase.Disabled;
    private PlannedAction? currentAction;
    private List<Vector3Int> currentTargetCells = new();
    private Vector3Int arrivedTargetCell;
    private NightStateSnapshot? lastValidatedSnapshot;

    private float cooldownTimer;
    private float panelWaitTimer;
    private float panelStepTimer;
    private float errorLogCooldown;
    private bool wasQteActive;
    private bool useThrowDeliverForCurrent;
    private bool throwTargetSelected;
    private bool needsPostCooldownRefresh;

    public bool isEnabled { get; private set; }
    public string statusText { get; private set; } = "OFF";

    // 자동 영업 활성/비활성 상태를 전환하고, 비활성 시 이동과 상태를 즉시 안전 초기화한다.
    public void setEnabled(bool enabled)
    {
        isEnabled = enabled;
        if (!enabled)
        {
            stopAndResetState();
            currentPhase = AutoPlayPhase.Disabled;
            statusText = "OFF";
            return;
        }

        blacklistedActionTimers.Clear();
        currentAction = null;
        lastValidatedSnapshot = null;
        cooldownTimer = 0f;
        needsPostCooldownRefresh = false;
        currentPhase = AutoPlayPhase.Planning;
        statusText = "목표 탐색 중";
    }

    // 매 프레임 호출되어 QTE·안전 조건·패널·상호작용·이동·계획 단계를 우선순위에 따라 실행한다.
    public void tick(NightStateSnapshot snapshot, float deltaTime, Action requestImmediateRefresh)
    {
        if (!isEnabled)
        {
            return;
        }

        if (errorLogCooldown > 0f)
        {
            errorLogCooldown -= deltaTime;
        }

        try
        {
            tickInternal(snapshot, deltaTime, requestImmediateRefresh);
        }
        catch (Exception ex)
        {
            currentPhase = AutoPlayPhase.Planning;
            currentAction = null;
            statusText = $"예외 복구: {ex.GetType().Name}";
            if (errorLogCooldown <= 0f)
            {
                errorLogCooldown = 3.0f;
                Plugin.log?.LogError($"[자동영업] tick 예외 상세:\n{ex}");
            }
        }
    }

    // 실제 자동 영업 상태 머신의 한 프레임 전이를 수행한다.
    private void tickInternal(NightStateSnapshot snapshot, float deltaTime, Action requestImmediateRefresh)
    {
        updateBlacklistTimers(deltaTime);

        if (!snapshot.isInNightScene ||
            !SceneManager.hasInstance ||
            !GuestsManager.hasInstance ||
            !CookSystemManager.hasInstance ||
            !TileManager.hasInstance)
        {
            movementController.resetCache();
            qteAutoPlayer.reset();
            currentAction = null;
            wasQteActive = false;
            currentPhase = AutoPlayPhase.PausedSafety;
            statusText = "밤 영업 씬 대기";
            return;
        }

        SceneManager? sceneMgr = SceneManager.Instance;
        WorkScenePlayerInputGenerator? player = sceneMgr != null ? sceneMgr.PlayerCharacter : null;
        if (player == null || player.Character == null)
        {
            movementController.resetCache();
            qteAutoPlayer.reset();
            currentAction = null;
            wasQteActive = false;
            currentPhase = AutoPlayPhase.PausedSafety;
            statusText = "밤 영업 씬 대기";
            return;
        }

        // 1. 최우선 QTE 체크: QTE가 열려 있으면 즉시 이동을 멈추고 노트 자동 연주만 수행한다.
        QTEPannelBase? qtePanel = ActivePanelHelper.findOpenPanel<QTEPannelBase>();
        if (qtePanel != null)
        {
            if (!wasQteActive)
            {
                movementController.stopMovement(player);
                qteAutoPlayer.reset();
                wasQteActive = true;
            }

            currentPhase = AutoPlayPhase.QtePlaying;
            statusText = "QTE 자동 연주 중";
            qteAutoPlayer.tick(qtePanel);
            return;
        }

        if (wasQteActive)
        {
            qteAutoPlayer.reset();
            wasQteActive = false;
            currentAction = null;
            cooldownTimer = defaultActionCooldownSec;
            needsPostCooldownRefresh = true;
            currentPhase = AutoPlayPhase.Planning;
            statusText = "QTE 완료 — 재계산";
            return;
        }

        // 2. 안전 대기 체크: 기절, 이동 금지, 알 수 없는 모달/대화창이 있으면 정지한다.
        // 스펠 컷인 연출(isSpellCutinPlaying)은 실제 이동을 막지 않으므로 멈추지 않고 계속 진행한다.
        if (player.IsStuned ||
            player.ProhibitMovement ||
            ActivePanelHelper.hasBlockingUnknownPanelOpen())
        {
            movementController.stopMovement(player);
            if (currentPhase == AutoPlayPhase.MovingToTarget)
            {
                currentPhase = AutoPlayPhase.Planning;
                currentAction = null;
            }
            else
            {
                currentPhase = AutoPlayPhase.PausedSafety;
            }

            statusText = player.IsStuned ? "안전 대기(기절)"
                : player.ProhibitMovement ? "안전 대기(이동잠금)"
                : "안전 대기(외부 UI)";
            return;
        }

        // 3. 패널 실행 단계
        if (currentPhase == AutoPlayPhase.ExecutingPanel)
        {
            tickExecutingPanel(player, deltaTime, requestImmediateRefresh);
            return;
        }

        // 4. 상호작용 열기 단계
        if (currentPhase == AutoPlayPhase.OpeningInteraction)
        {
            tickOpeningInteraction(player, requestImmediateRefresh);
            return;
        }

        // 5. 목표 이동 단계
        if (currentPhase == AutoPlayPhase.MovingToTarget)
        {
            tickMovingToTarget(snapshot, player, deltaTime, requestImmediateRefresh);
            return;
        }

        // 6. 계획 선택 단계
        tickPlanning(snapshot, deltaTime, requestImmediateRefresh);
    }

    // 현재 열린 UI 패널 전환이 끝날 때까지 대기한 뒤 해당 행동의 패널 입력을 실행한다.
    private void tickExecutingPanel(WorkScenePlayerInputGenerator player, float deltaTime, Action requestImmediateRefresh)
    {
        if (currentAction == null)
        {
            currentPhase = AutoPlayPhase.Planning;
            return;
        }

        panelWaitTimer += deltaTime;
        if (panelWaitTimer >= panelOpenTimeoutSec)
        {
            Plugin.log?.LogWarning($"[자동영업] 패널 응답 시간 초과({currentAction.title}) — 복구 전환");
            closeAnyKnownSubPanel();
            blacklistAction(currentAction);
            currentAction = null;
            cooldownTimer = defaultActionCooldownSec;
            requestImmediateRefresh();
            currentPhase = AutoPlayPhase.Planning;
            statusText = "패널 시간 초과 복구";
            return;
        }

        if (ActivePanelHelper.isPanelTransitionBusy())
        {
            statusText = "패널 전환 대기 중";
            return;
        }

        if (panelStepTimer < panelStepDelaySec)
        {
            panelStepTimer += deltaTime;
            return;
        }

        bool executed = false;
        bool panelFound = false;
        string logMsg = string.Empty;

        switch (currentAction.actionKind)
        {
            case ActionKind.CookOrder:
            case ActionKind.FeverCookSimple:
            {
                WorkSceneCookingSelectionPannel? cookPanel = ActivePanelHelper.findOpenPanel<WorkSceneCookingSelectionPannel>();
                if (cookPanel != null)
                {
                    panelFound = true;
                    PanelTickResult stepResult = PanelInteractionExecutor.executeCookingPanelStep(
                        cookPanel,
                        currentAction,
                        cookingSession,
                        deltaTime,
                        out logMsg);
                    if (stepResult == PanelTickResult.InProgress)
                    {
                        statusText = $"조리 패널 조작({cookingSession.step})";
                        return;
                    }
                    executed = stepResult == PanelTickResult.Completed;
                }
                break;
            }

            case ActionKind.FetchBeverage:
            {
                WorkSceneStoragePannel? storagePanel = ActivePanelHelper.findOpenPanel<WorkSceneStoragePannel>();
                if (storagePanel != null)
                {
                    panelFound = true;
                    executed = PanelInteractionExecutor.executeStoragePanel(storagePanel, currentAction, out logMsg);
                }
                break;
            }

            case ActionKind.ReturnBeverage:
            {
                WorkSceneStoragePannel? storagePanel = ActivePanelHelper.findOpenPanel<WorkSceneStoragePannel>();
                if (storagePanel != null)
                {
                    panelFound = true;
                    executed = PanelInteractionExecutor.executeReturnBeveragePanel(storagePanel, currentAction, out logMsg);
                }
                break;
            }

            case ActionKind.FeverDiscardFood:
            {
                WorkSceneBinPannel? binPanel = ActivePanelHelper.findOpenPanel<WorkSceneBinPannel>();
                if (binPanel != null)
                {
                    panelFound = true;
                    executed = PanelInteractionExecutor.executeBinPanel(binPanel, currentAction, out logMsg);
                }
                break;
            }

            case ActionKind.ServeOrder:
            {
                WorkSceneServePannel? servePanel = ActivePanelHelper.findOpenPanel<WorkSceneServePannel>();
                if (servePanel != null)
                {
                    panelFound = true;
                    executed = PanelInteractionExecutor.executeServePanel(servePanel, currentAction, out logMsg);
                }
                else if (useThrowDeliverForCurrent && !throwTargetSelected)
                {
                    WorkSceneThrowDeliverPanel? throwPanel = ActivePanelHelper.findOpenPanel<WorkSceneThrowDeliverPanel>();
                    if (throwPanel != null)
                    {
                        bool selected = PanelInteractionExecutor.executeThrowDeliverSelect(throwPanel, currentAction.targetDeskCode, out string throwMsg);
                        if (!string.IsNullOrEmpty(throwMsg))
                        {
                            Plugin.log?.LogInfo($"[자동영업] {throwMsg}");
                        }

                        if (selected)
                        {
                            throwTargetSelected = true;
                            panelStepTimer = 0f;
                            statusText = $"던지기 서빙 패널 대기: #{currentAction.targetDeskCode}";
                            return;
                        }

                        panelFound = true;
                        executed = false;
                        logMsg = throwMsg;
                    }
                }
                break;
            }
        }

        if (!panelFound)
        {
            statusText = "패널 열림 대기 중";
            return;
        }

        if (!string.IsNullOrEmpty(logMsg))
        {
            Plugin.log?.LogInfo($"[자동영업] {logMsg}");
        }

        if (!executed)
        {
            blacklistAction(currentAction);
        }

        ActionKind completedKind = currentAction.actionKind;
        int completedCookerIndex = currentAction.targetCookerIndex;
        int completedDeskCode = currentAction.targetDeskCode;
        bool wasThrowServe = useThrowDeliverForCurrent;

        if (executed && completedKind == ActionKind.CookOrder && completedCookerIndex >= 0 && completedDeskCode >= 0)
        {
            NightDecisionEngine.reserveCookerForDesk(completedCookerIndex, completedDeskCode);
            SpecialGuestServeLogger.recordSpecialCookStart(
                completedCookerIndex,
                completedDeskCode,
                currentAction.recipeName,
                currentAction.extraIngredientNames);
        }
        else if (executed && completedKind == ActionKind.ServeOrder && completedDeskCode >= 0)
        {
            NightDecisionEngine.clearTrayReservationForDesk(completedDeskCode);
            if (!wasThrowServe && lastValidatedSnapshot != null && !lastValidatedSnapshot.songBuff.isThrowDeliver)
            {
                NightDecisionEngine.enterDirectServeRun();
            }
        }

        currentAction = null;
        if (executed && completedKind == ActionKind.ServeOrder)
        {
            cooldownTimer = wasThrowServe ? postThrowServeCooldownSec : postServeCooldownSec;
        }
        else if (completedKind == ActionKind.CookOrder || completedKind == ActionKind.FeverCookSimple)
        {
            cooldownTimer = postCookStartCooldownSec;
        }
        else
        {
            cooldownTimer = defaultActionCooldownSec;
        }

        needsPostCooldownRefresh = true;
        currentPhase = AutoPlayPhase.Planning;
        statusText = executed ? "작업 완료 — 다음 판단" : "실패 복구 중";
    }

    // 도착한 대상 앞의 조리 기구·음료 보관함·쓰레기통·손님 테이블에 게임 상호작용을 요청한다.
    private void tickOpeningInteraction(WorkScenePlayerInputGenerator player, Action requestImmediateRefresh)
    {
        if (currentAction == null)
        {
            currentPhase = AutoPlayPhase.Planning;
            return;
        }

        try
        {
            switch (currentAction.actionKind)
            {
                case ActionKind.CookOrder:
                case ActionKind.FeverCookSimple:
                {
                    CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                    if (cookMgr == null || !cookMgr.CouldCookerOpen(arrivedTargetCell))
                    {
                        abortAndBlacklistCurrent("조리 기구 열기 불가", requestImmediateRefresh);
                        return;
                    }
                    cookMgr.CallCooker(arrivedTargetCell);
                    enterExecutingPanel($"조리 선택 열기: {currentAction.recipeName}");
                    return;
                }

                case ActionKind.ExtractCookedFood:
                {
                    CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                    CookController? cooker = cookMgr != null ? cookMgr.GetCooker(arrivedTargetCell) : null;
                    if (cookMgr == null || cooker == null || cooker.Phase != CookController.CookPhase.Finished)
                    {
                        abortAndBlacklistCurrent("수거 가능 상태 아님", requestImmediateRefresh);
                        return;
                    }
                    cookMgr.CallCooker(arrivedTargetCell);
                    NightDecisionEngine.transferCookerReservationToTray(currentAction.targetCookerIndex, currentAction.recipeName);
                    Plugin.log?.LogInfo($"[자동영업] 완성 음식 수거: {currentAction.recipeName}");
                    currentAction = null;
                    cooldownTimer = defaultActionCooldownSec;
                    needsPostCooldownRefresh = true;
                    currentPhase = AutoPlayPhase.Planning;
                    statusText = "수거 완료";
                    return;
                }

                case ActionKind.FetchBeverage:
                {
                    CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                    if (cookMgr == null)
                    {
                        abortAndBlacklistCurrent("CookSystemManager 없음", requestImmediateRefresh);
                        return;
                    }
                    cookMgr.CallStorage(Sellable.SellableType.Beverage);
                    enterExecutingPanel($"음료 보관함 열기: {currentAction.beverageName}");
                    return;
                }

                case ActionKind.ReturnBeverage:
                {
                    CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                    if (cookMgr == null)
                    {
                        abortAndBlacklistCurrent("CookSystemManager 없음", requestImmediateRefresh);
                        return;
                    }
                    cookMgr.CallStorage(Sellable.SellableType.Beverage);
                    enterExecutingPanel($"음료 냉장고 반납 열기: {currentAction.beverageName}");
                    return;
                }

                case ActionKind.FeverDiscardFood:
                {
                    SceneManager? sceneMgr = SceneManager.hasInstance ? SceneManager.Instance : null;
                    CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                    if (sceneMgr == null || !sceneMgr.canOpenTrash || cookMgr == null)
                    {
                        abortAndBlacklistCurrent("쓰레기통 사용 불가", requestImmediateRefresh);
                        return;
                    }
                    cookMgr.CallTrash();
                    enterExecutingPanel($"쓰레기통 열기: {currentAction.recipeName}");
                    return;
                }

                case ActionKind.ServeOrder:
                {
                    GuestsManager? guestsMgr = GuestsManager.hasInstance ? GuestsManager.Instance : null;
                    if (guestsMgr == null || !guestsMgr.CheckGuestIsInDesk(currentAction.targetDeskCode))
                    {
                        abortAndBlacklistCurrent($"좌석 #{currentAction.targetDeskCode} 손님 이탈", requestImmediateRefresh);
                        return;
                    }

                    if (useThrowDeliverForCurrent)
                    {
                        WorkSceneSustainedPannel? sustained = UIManager.hasInstance ? UIManager.Instance?.SustainedPannel : null;
                        if (sustained == null)
                        {
                            abortAndBlacklistCurrent("던지기 UI 패널 없음", requestImmediateRefresh);
                            return;
                        }
                        sustained.OpenThrowDeliverPanel();
                        enterExecutingPanel($"던지기 서빙 열기: #{currentAction.targetDeskCode}");
                        return;
                    }

                    guestsMgr.ExcuteEventAtCorodinate(currentAction.targetDeskCode);
                    enterExecutingPanel($"서빙 패널 열기: #{currentAction.targetDeskCode}");
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[자동영업] 상호작용 호출 오류: {ex.Message}");
            abortAndBlacklistCurrent("상호작용 예외", requestImmediateRefresh);
        }
    }

    // 목표 인접 셀까지 이동을 진행하고, 스냅샷 갱신 시 목표가 무효화되었는지 검사한다.
    private void tickMovingToTarget(
        NightStateSnapshot snapshot,
        WorkScenePlayerInputGenerator player,
        float deltaTime,
        Action requestImmediateRefresh)
    {
        if (currentAction == null)
        {
            movementController.stopMovement(player);
            currentPhase = AutoPlayPhase.Planning;
            return;
        }

        if (!ReferenceEquals(snapshot, lastValidatedSnapshot))
        {
            lastValidatedSnapshot = snapshot;
            if (!isCurrentActionStillValid(snapshot, currentAction))
            {
                movementController.stopMovement(player);
                movementController.resetPathState();
                currentAction = null;
                currentPhase = AutoPlayPhase.Planning;
                statusText = "목표 변경 — 재탐색";
                return;
            }
        }

        string sig = buildActionKey(currentAction);
        bool arrived = movementController.tickMoveToTarget(
            player,
            sig,
            currentTargetCells,
            deltaTime,
            out Vector3Int arrivedCell,
            out bool stuckAborted);

        if (stuckAborted)
        {
            Plugin.log?.LogWarning($"[자동영업] 이동 끼임/경로 실패로 임시 제외: {currentAction.title}");
            blacklistAction(currentAction);
            currentAction = null;
            cooldownTimer = defaultActionCooldownSec;
            requestImmediateRefresh();
            currentPhase = AutoPlayPhase.Planning;
            statusText = "끼임 복구 — 다른 목표 탐색";
            return;
        }

        if (arrived)
        {
            arrivedTargetCell = arrivedCell;
            currentPhase = AutoPlayPhase.OpeningInteraction;
            statusText = "상호작용 진입 중";
            return;
        }

        statusText = $"이동 중: {currentAction.title}";
    }

    // 쿨다운과 패널 전환 종료를 기다린 뒤 최신 스냅샷으로 상위 우선순위 행동을 선정해 이동 단계로 넘긴다.
    private void tickPlanning(NightStateSnapshot snapshot, float deltaTime, Action requestImmediateRefresh)
    {
        if (cooldownTimer > 0f)
        {
            cooldownTimer -= deltaTime;
            statusText = "행동 후 대기";
            return;
        }

        if (ActivePanelHelper.isPanelTransitionBusy())
        {
            statusText = "패널 정리 대기";
            return;
        }

        if (needsPostCooldownRefresh)
        {
            needsPostCooldownRefresh = false;
            requestImmediateRefresh();
            statusText = "상태 최신화 중";
            return;
        }

        // 이전 작업의 서브 패널이 남아 있으면 이동 잠금을 막기 위해 먼저 닫고 1회 대기한다.
        if (hasAnyResidualTaskPanelOpen())
        {
            closeAnyKnownSubPanel();
            cooldownTimer = defaultActionCooldownSec;
            statusText = "잔여 패널 정리 중";
            return;
        }

        foreach (PlannedAction candidate in snapshot.plannedActions)
        {
            if (candidate.actionKind == ActionKind.Idle)
            {
                continue;
            }

            // ActivateFever는 대기열로 분리되므로 실행 큐에 남아있더라도 타 작업을 막지 않고 건너뛴다.
            if (candidate.actionKind == ActionKind.ActivateFever)
            {
                continue;
            }

            if (blacklistedActionTimers.ContainsKey(buildActionKey(candidate)))
            {
                continue;
            }

            if (candidate.actionKind == ActionKind.ServeOrder && canUseThrowDeliver(snapshot, candidate.targetDeskCode))
            {
                currentAction = candidate;
                currentTargetCells.Clear();
                lastValidatedSnapshot = snapshot;
                useThrowDeliverForCurrent = true;
                throwTargetSelected = false;
                movementController.stopMovement(SceneManager.Instance?.PlayerCharacter);
                movementController.resetPathState();

                if (ActivePanelHelper.findOpenPanel<WorkSceneThrowDeliverPanel>() != null)
                {
                    enterExecutingPanel($"던지기 대상 선택: #{candidate.targetDeskCode}");
                }
                else
                {
                    currentPhase = AutoPlayPhase.OpeningInteraction;
                    statusText = $"원거리 던지기 준비: #{candidate.targetDeskCode}";
                }
                return;
            }

            List<Vector3Int> targetCells = movementController.resolveTargetCells(candidate);
            if (targetCells.Count == 0)
            {
                continue;
            }

            closeThrowDeliverPanelIfOpen();
            currentAction = candidate;
            currentTargetCells = targetCells;
            lastValidatedSnapshot = snapshot;
            useThrowDeliverForCurrent = false;
            throwTargetSelected = false;
            if (candidate.actionKind == ActionKind.ServeOrder && !snapshot.songBuff.isThrowDeliver)
            {
                NightDecisionEngine.enterDirectServeRun();
            }
            movementController.resetPathState();
            currentPhase = AutoPlayPhase.MovingToTarget;
            statusText = $"목표 선택: {candidate.title}";
            return;
        }

        closeThrowDeliverPanelIfOpen();
        statusText = snapshot.waitingActions.Count > 0
            ? $"대기열 {snapshot.waitingActions.Count}건 대기 중 ({snapshot.waitingActions[0].title})"
            : "유휴 대기";
    }

    // 이동 중 스냅샷이 갱신되었을 때 현재 추적 중인 행동이 여전히 유효한지 확인한다.
    private static bool isCurrentActionStillValid(NightStateSnapshot snapshot, PlannedAction action)
    {
        switch (action.actionKind)
        {
            case ActionKind.ServeOrder:
                foreach (GuestSnapshot g in snapshot.guests)
                {
                    if (g.deskCode == action.targetDeskCode)
                    {
                        return g.currentOrder != null && !g.currentOrder.isFullfilled;
                    }
                }
                return false;

            case ActionKind.CookOrder:
            case ActionKind.FeverCookSimple:
                foreach (CookerSnapshot c in snapshot.cookers)
                {
                    if (c.gridIndex == action.targetCookerIndex)
                    {
                        return !c.isEmptyDesk && string.Equals(c.phaseName, "Idle", StringComparison.OrdinalIgnoreCase);
                    }
                }
                return false;

            case ActionKind.ExtractCookedFood:
                if (snapshot.tray.isTrayFull)
                {
                    return false;
                }
                foreach (CookerSnapshot c in snapshot.cookers)
                {
                    if (c.gridIndex == action.targetCookerIndex)
                    {
                        return !c.isEmptyDesk && string.Equals(c.phaseName, "Finished", StringComparison.OrdinalIgnoreCase);
                    }
                }
                return false;

            case ActionKind.FetchBeverage:
                return !snapshot.tray.isTrayFull;

            case ActionKind.ReturnBeverage:
            {
                bool stillInTray = false;
                foreach (FoodItemSnapshot item in snapshot.tray.items)
                {
                    if (string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase) &&
                        ((action.beverageId >= 0 && item.id == action.beverageId) ||
                         (!string.IsNullOrEmpty(action.beverageName) &&
                          string.Equals(item.name, action.beverageName, StringComparison.OrdinalIgnoreCase))))
                    {
                        stillInTray = true;
                        break;
                    }
                }
                if (!stillInTray)
                {
                    return false;
                }

                foreach (PlannedAction planned in snapshot.plannedActions)
                {
                    if (planned.actionKind == ActionKind.ServeOrder &&
                        ((action.beverageId >= 0 && planned.beverageId == action.beverageId) ||
                         (!string.IsNullOrEmpty(action.beverageName) &&
                          string.Equals(planned.beverageName, action.beverageName, StringComparison.OrdinalIgnoreCase))))
                    {
                        return false;
                    }
                }
                return true;
            }

            case ActionKind.FeverDiscardFood:
                return !snapshot.tray.isTrayEmpty;

            default:
                return false;
        }
    }

    // ExecutingPanel 단계로 진입하며 패널 대기 타이머와 조리 세션을 초기화한다.
    private void enterExecutingPanel(string nextStatus)
    {
        panelWaitTimer = 0f;
        panelStepTimer = 0f;
        cookingSession.reset();
        currentPhase = AutoPlayPhase.ExecutingPanel;
        statusText = nextStatus;
    }

    // 상호작용 진입 실패 시 현재 행동을 잠시 블랙리스트에 넣고 계획 단계로 복귀한다.
    private void abortAndBlacklistCurrent(string reason, Action requestImmediateRefresh)
    {
        if (currentAction != null)
        {
            Plugin.log?.LogWarning($"[자동영업] {reason} ({currentAction.title})");
            blacklistAction(currentAction);
            currentAction = null;
        }

        cooldownTimer = defaultActionCooldownSec;
        requestImmediateRefresh();
        currentPhase = AutoPlayPhase.Planning;
        statusText = reason;
    }

    // 실행에 실패하거나 타임아웃된 서브 패널이 남아 있으면 안전하게 닫는다.
    private static void closeAnyKnownSubPanel()
    {
        PanelInteractionExecutor.closePanelSafely(ActivePanelHelper.findOpenPanel<WorkSceneCookingSelectionPannel>());
        PanelInteractionExecutor.closePanelSafely(ActivePanelHelper.findOpenPanel<WorkSceneStoragePannel>());
        PanelInteractionExecutor.closePanelSafely(ActivePanelHelper.findOpenPanel<WorkSceneBinPannel>());
        PanelInteractionExecutor.closePanelSafely(ActivePanelHelper.findOpenPanel<WorkSceneServePannel>());
        PanelInteractionExecutor.closeBasePanelSafely(ActivePanelHelper.findOpenPanel<WorkSceneThrowDeliverPanel>());
    }

    // 작업용 서브 패널(조리/보관함/쓰레기통/서빙) 중 하나라도 아직 열려 있는지 확인한다.
    private static bool hasAnyResidualTaskPanelOpen()
    {
        return ActivePanelHelper.findOpenPanel<WorkSceneCookingSelectionPannel>() != null ||
               ActivePanelHelper.findOpenPanel<WorkSceneStoragePannel>() != null ||
               ActivePanelHelper.findOpenPanel<WorkSceneBinPannel>() != null ||
               ActivePanelHelper.findOpenPanel<WorkSceneServePannel>() != null;
    }

    // 비-던지기 행동 또는 유휴 상태로 갈 때 열려 있던 던지기 패널을 닫는다.
    private static void closeThrowDeliverPanelIfOpen()
    {
        WorkSceneThrowDeliverPanel? throwPanel = ActivePanelHelper.findOpenPanel<WorkSceneThrowDeliverPanel>();
        if (throwPanel != null)
        {
            PanelInteractionExecutor.closeBasePanelSafely(throwPanel);
        }
    }

    // 현재 던지기 버프가 켜져 있고 목표 좌석이 투척 제외 대상이 아닌지 판별한다.
    private static bool canUseThrowDeliver(NightStateSnapshot snapshot, int deskCode)
    {
        if (!snapshot.songBuff.isThrowDeliver)
        {
            return false;
        }

        if (!UIManager.hasInstance || UIManager.Instance?.SustainedPannel == null)
        {
            return false;
        }

        if (TileManager.hasInstance && TileManager.Instance?.ThrowDeliverExclusion != null)
        {
            if (TileManager.Instance.ThrowDeliverExclusion.Contains(deskCode))
            {
                return false;
            }
        }

        return true;
    }

    // 비활성화 또는 종료 시 플레이어 이동과 내부 상태를 정리한다.
    private void stopAndResetState()
    {
        SceneManager? sceneMgr = SceneManager.hasInstance ? SceneManager.Instance : null;
        WorkScenePlayerInputGenerator? player = sceneMgr != null ? sceneMgr.PlayerCharacter : null;
        movementController.stopMovement(player);
        movementController.resetPathState();
        qteAutoPlayer.reset();
        blacklistedActionTimers.Clear();
        currentAction = null;
        lastValidatedSnapshot = null;
        wasQteActive = false;
        useThrowDeliverForCurrent = false;
        throwTargetSelected = false;
        needsPostCooldownRefresh = false;
        cooldownTimer = 0f;
    }

    // 특정 행동 키를 일정 시간 동안 재선택 대상에서 제외한다.
    private void blacklistAction(PlannedAction action)
    {
        blacklistedActionTimers[buildActionKey(action)] = blacklistDurationSec;
    }

    // 임시 제외 목록의 남은 시간을 감소시키고 만료된 항목을 제거한다.
    private void updateBlacklistTimers(float deltaTime)
    {
        if (blacklistedActionTimers.Count == 0)
        {
            return;
        }

        List<string> keys = new(blacklistedActionTimers.Keys);
        foreach (string key in keys)
        {
            float remain = blacklistedActionTimers[key] - deltaTime;
            if (remain <= 0f)
            {
                blacklistedActionTimers.Remove(key);
            }
            else
            {
                blacklistedActionTimers[key] = remain;
            }
        }
    }

    // 행동 식별 및 임시 제외용 고유 키 문자열을 생성한다.
    private static string buildActionKey(PlannedAction action)
    {
        return $"{action.actionKind}:{action.targetDeskCode}:{action.targetCookerIndex}:{action.recipeId}:{action.beverageId}";
    }
}
