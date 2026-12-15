using System;
using System.Collections.Generic;
using MystiaNightAI.Models;
using NightScene.CookingUtility;
using NightScene.Input;
using NightScene.Tiles;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace MystiaNightAI.Automation;

// 밤 영업 타일맵 캐시, 목표 좌표 해석, 가중치 A* 기반 축 정렬 이동 및 끼임 회피를 제어한다.
public sealed class PlayerMovementController
{
    private const float cornerReachDist = 0.14f;
    private const float tightCornerReachDist = 0.06f;
    private const float cornerCrossTrackTol = 0.24f;
    private const float cornerPassCrossTrackTol = 0.44f;
    private const float standCellCenterDist = 0.42f;
    private const float finalAxisArriveDist = 0.12f;
    private const float crossTrackDeadzone = 0.04f;
    private const float crossTrackGain = 2.20f;
    private const float maxCrossTrackRatio = 0.42f;
    private const float sprintReleaseDistCorner = 0.90f;
    private const float sprintReleaseDistGoal = 1.15f;
    private const float slowDownStartDist = 0.55f;
    private const float minInputScale = 0.25f;
    private const float stuckReplanSeconds = 0.30f;
    private const float recenterDurationSeconds = 0.18f;
    private const float recenterTriggerOffset = 0.08f;
    private const float stuckAbortSeconds = 2.50f;
    private const float minAnchorProgressDist = 0.32f;
    private const float minWaypointProgressDist = 0.18f;
    private const float minGoalProgressDist = 0.25f;
    private const float wallHitConfirmSeconds = 0.06f;
    private const float wallCollisionLogCooldownSec = 0.50f;
    private const float wallCollisionMinSpeedRatio = 0.28f;
    private const float wallCollisionMinAbsSpeed = 0.45f;
    private const float temporaryPenaltyValue = 12.0f;
    private const float temporaryPenaltyLifetimeSec = 4.0f;
    private const int offPathManhattanLimit = 2;

    private bool isCacheBuilt;
    private readonly HashSet<GridPoint> walkableCells = new();
    private readonly HashSet<GridPoint> staticBlockedCells = new();
    private readonly List<Vector3Int> cachedTrashCells = new();
    private readonly List<Vector3Int> cachedBeverageStorageCells = new();

    private readonly Dictionary<GridPoint, float> temporaryPenalties = new();
    private readonly Dictionary<GridPoint, float> temporaryPenaltyTimers = new();
    private readonly List<GridPoint> penaltyKeyBuffer = new();

    private string activeTargetSignature = string.Empty;
    private List<GridPoint> currentWaypoints = new();
    private int currentWaypointIndex;
    private GridPoint segmentStartCell;
    private GridPoint plannedStandCell;
    private GridPoint plannedInteractCell;
    private bool hasActivePath;

    private Vector2 progressAnchorPos;
    private float bestWaypointDist = float.MaxValue;
    private int trackedWaypointIndex = -1;
    private float bestGoalDist = float.MaxValue;
    private GridPoint? trackedGoalCell;
    private bool hasReplannedSinceGoalProgress;
    private Vector2 lastWorldPos;
    private bool hasLastWorldPos;
    private Vector2 lastCommandedInput;
    private bool hasLastCommandedInput;
    private float estimatedSpeed;
    private float baselineMoveSpeed = 3.2f;
    private float totalStuckElapsed;
    private float replanStuckElapsed;
    private float wallHitElapsed;
    private float wallCollisionLogCooldown;
    private bool isCollidingWall;
    private GridPoint? lastCollisionCell;
    private float recenterRemaining;
    private Vector2 recenterTargetWorld;
    private GridPoint? lastMoveDirection;

    // 씬 이탈 또는 자동 영업 재시작 시 맵 캐시와 현재 경로 상태를 초기화한다.
    public void resetCache()
    {
        isCacheBuilt = false;
        walkableCells.Clear();
        staticBlockedCells.Clear();
        cachedTrashCells.Clear();
        cachedBeverageStorageCells.Clear();
        temporaryPenalties.Clear();
        temporaryPenaltyTimers.Clear();
        resetPathState();
    }

    // 현재 진행 중인 이동 경로와 끼임 감지 타이머를 초기화한다.
    public void resetPathState()
    {
        activeTargetSignature = string.Empty;
        currentWaypoints.Clear();
        currentWaypointIndex = 0;
        hasActivePath = false;
        hasLastWorldPos = false;
        hasLastCommandedInput = false;
        lastCommandedInput = Vector2.zero;
        bestWaypointDist = float.MaxValue;
        trackedWaypointIndex = -1;
        bestGoalDist = float.MaxValue;
        trackedGoalCell = null;
        hasReplannedSinceGoalProgress = false;
        estimatedSpeed = 0f;
        totalStuckElapsed = 0f;
        replanStuckElapsed = 0f;
        wallHitElapsed = 0f;
        wallCollisionLogCooldown = 0f;
        isCollidingWall = false;
        lastCollisionCell = null;
        recenterRemaining = 0f;
        recenterTargetWorld = Vector2.zero;
        lastMoveDirection = null;
    }

    // 플레이어 캐릭터의 이동 및 전력 질주 입력을 즉시 정지시킨다.
    public void stopMovement(WorkScenePlayerInputGenerator? player)
    {
        if (player == null || player.Character == null)
        {
            return;
        }

        try
        {
            player.Sprint = false;
            player.UpdateInputDirection(Vector2.zero);
            hasLastCommandedInput = false;
            lastCommandedInput = Vector2.zero;
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"이동 정지 처리 오류: {ex.Message}");
        }
    }

    // AI 행동 계획에 대응하는 상호작용 대상 타일 좌표 목록을 반환한다.
    public List<Vector3Int> resolveTargetCells(PlannedAction action)
    {
        ensureMapCache();
        List<Vector3Int> targets = new();

        switch (action.actionKind)
        {
            case ActionKind.CookOrder:
            case ActionKind.FeverCookSimple:
            case ActionKind.ExtractCookedFood:
            {
                CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
                if (cookMgr != null && cookMgr.AllCookers != null)
                {
                    foreach (var pair in cookMgr.AllCookers)
                    {
                        CookController? cooker = pair.Value;
                        if (cooker != null && cooker.GridIndex == action.targetCookerIndex)
                        {
                            targets.Add(cooker.GridPosition);
                            break;
                        }
                    }
                }
                break;
            }

            case ActionKind.FetchBeverage:
            case ActionKind.ReturnBeverage:
                targets.AddRange(cachedBeverageStorageCells);
                break;

            case ActionKind.FeverDiscardFood:
                targets.AddRange(cachedTrashCells);
                break;

            case ActionKind.ServeOrder:
            {
                TileManager? tileMgr = TileManager.hasInstance ? TileManager.Instance : null;
                if (tileMgr != null && tileMgr.GuestTables != null && tileMgr.GuestTables.ContainsKey(action.targetDeskCode))
                {
                    TileManager.GuestTableData tableData = tileMgr.GuestTables[action.targetDeskCode];
                    if (tableData != null)
                    {
                        targets.Add(tableData.tablePosition);
                    }
                }
                break;
            }
        }

        return targets;
    }

    // 목표 타일 목록 중 가장 가까운 인접 칸으로 이동하고, 도착 시 대상 방향으로 회전·포커스한 뒤 true를 반환한다.
    public bool tickMoveToTarget(
        WorkScenePlayerInputGenerator player,
        string targetSignature,
        List<Vector3Int> targetCells,
        float deltaTime,
        out Vector3Int arrivedTargetCell,
        out bool stuckAborted)
    {
        arrivedTargetCell = Vector3Int.zero;
        stuckAborted = false;

        TileManager? tileMgr = TileManager.hasInstance ? TileManager.Instance : null;
        if (tileMgr == null || tileMgr.LayoutGrid == null || player.Character == null || targetCells.Count == 0)
        {
            stopMovement(player);
            stuckAborted = true;
            return false;
        }

        ensureMapCache();
        updateTemporaryPenalties(deltaTime);

        Vector3Int playerCell = player.GridPosition;
        GridPoint playerGrid = new(playerCell.x, playerCell.y);
        Vector3 playerWorld3 = getPlayerWorldPosition(player);
        Vector2 playerWorld2 = new(playerWorld3.x, playerWorld3.y);

        bool targetChanged = activeTargetSignature != targetSignature;
        if (targetChanged)
        {
            resetPathState();
            activeTargetSignature = targetSignature;
            progressAnchorPos = playerWorld2;
            lastWorldPos = playerWorld2;
            hasLastWorldPos = true;
        }
        else
        {
            detectAndLogWallCollision(playerGrid, playerWorld2, deltaTime);
        }

        updateEstimatedSpeed(playerWorld2, deltaTime);

        // 이미 목표 셀 인접 위치의 중심 근처에 도달했다면 정지 후 상호작용 준비 완료
        if (tryCheckArrival(tileMgr, playerCell, playerWorld3, targetCells, out Vector3Int matchedTarget))
        {
            return completeArrival(player, tileMgr, playerWorld3, matchedTarget, out arrivedTargetCell);
        }

        // 경로가 없거나 현재 세그먼트에서 크게 이탈했으면 가중치 A* 재계산
        if (!hasActivePath || isOffCurrentSegment(playerGrid))
        {
            if (!recomputePath(playerCell, targetCells))
            {
                Plugin.log?.LogWarning($"[자동영업] A* 경로 실패: 위치=({playerCell.x},{playerCell.y}) → 목표={formatTargetCells(targetCells)}");
                stopMovement(player);
                stuckAborted = true;
                return false;
            }
            progressAnchorPos = playerWorld2;
            trackedWaypointIndex = -1;
            bestWaypointDist = float.MaxValue;
        }

        // 앵커 이탈 거리 및 웨이포인트 접근 진행도 기반 끼임 감지 (제자리 빙빙 돌기 방지)
        if (!updateProgressAndHandleStuck(tileMgr, player, playerCell, playerGrid, playerWorld2, targetCells, deltaTime))
        {
            stuckAborted = true;
            return false;
        }

        // 모서리 걸림 해제용 짧은 안전 지점 정렬 단계
        if (recenterRemaining > 0f)
        {
            recenterRemaining -= deltaTime;
            Vector2 toCenter = recenterTargetWorld - playerWorld2;
            if (toCenter.magnitude <= 0.05f || recenterRemaining <= 0f)
            {
                recenterRemaining = 0f;
                // recenter로 후퇴한 거리가 직후 프레임에 전진 진행도로 오인되지 않도록 앵커를 동기화한다.
                progressAnchorPos = playerWorld2;
            }
            else
            {
                applyMoveCommand(player, false, toCenter.normalized * 0.65f);
                return false;
            }
        }

        // 단순화된 직교 세그먼트(코너 및 최종 대기 셀)를 따라 축 정렬 이동
        while (currentWaypointIndex < currentWaypoints.Count)
        {
            GridPoint wp = currentWaypoints[currentWaypointIndex];
            bool isFinal = currentWaypointIndex == currentWaypoints.Count - 1;
            GridPoint? nextWp = !isFinal ? currentWaypoints[currentWaypointIndex + 1] : null;
            Vector3 wpWorld3 = tileMgr.GetCellCenterWorld(new Vector3Int(wp.x, wp.y, 0));
            Vector2 wpWorld2 = new(wpWorld3.x, wpWorld3.y);

            if (evaluateSegmentStep(
                segmentStartCell,
                wp,
                nextWp,
                wpWorld2,
                playerGrid,
                playerWorld2,
                isFinal,
                deltaTime,
                out bool reached,
                out bool shouldSprint,
                out Vector2 moveInput,
                out GridPoint? stepDir))
            {
                if (reached)
                {
                    if (isFinal)
                    {
                        Vector3Int interactCell = new(plannedInteractCell.x, plannedInteractCell.y, 0);
                        return completeArrival(player, tileMgr, playerWorld3, interactCell, out arrivedTargetCell);
                    }

                    segmentStartCell = wp;
                    currentWaypointIndex++;
                    continue;
                }

                lastMoveDirection = stepDir;
                applyMoveCommand(player, shouldSprint, moveInput);
                return false;
            }

            segmentStartCell = wp;
            currentWaypointIndex++;
        }

        // 모든 웨이포인트를 소진한 경우: plannedStandCell 중심 정렬 후 도착 처리
        Vector3 standWorld = tileMgr.GetCellCenterWorld(new Vector3Int(plannedStandCell.x, plannedStandCell.y, 0));
        Vector2 standDiff = new(standWorld.x - playerWorld2.x, standWorld.y - playerWorld2.y);
        float standDist = standDiff.magnitude;
        if (standDist <= standCellCenterDist ||
            (playerGrid == plannedStandCell && standDist <= estimatedSpeed * deltaTime * 1.10f))
        {
            Vector3Int interactCell = new(plannedInteractCell.x, plannedInteractCell.y, 0);
            return completeArrival(player, tileMgr, playerWorld3, interactCell, out arrivedTargetCell);
        }

        float finalScale = standDist < slowDownStartDist
            ? Math.Clamp(standDist / slowDownStartDist, minInputScale, 1f)
            : 1f;
        applyMoveCommand(player, standDist > sprintReleaseDistGoal, standDiff.normalized * finalScale);
        return false;
    }

    // TileManager로부터 이동 가능 영역, 충돌체, 쓰레기통, 음료 보관함 좌표를 밤 씬당 1회 캐싱한다.
    private void ensureMapCache()
    {
        if (isCacheBuilt)
        {
            return;
        }

        TileManager? tileMgr = TileManager.hasInstance ? TileManager.Instance : null;
        if (tileMgr == null || tileMgr.AllAvailableAreas == null || tileMgr.AllAvailableAreas.Count == 0)
        {
            return;
        }

        walkableCells.Clear();
        staticBlockedCells.Clear();
        cachedTrashCells.Clear();
        cachedBeverageStorageCells.Clear();

        foreach (Vector2Int cell in tileMgr.AllAvailableAreas)
        {
            walkableCells.Add(new GridPoint(cell.x, cell.y));
        }

        if (tileMgr.allColliders != null)
        {
            foreach (Vector2Int col in tileMgr.allColliders)
            {
                staticBlockedCells.Add(new GridPoint(col.x, col.y));
            }
        }

        collectArrayCells(tileMgr.CookerDesks, staticBlockedCells, null);
        collectArrayCells(tileMgr.FoodStorage, staticBlockedCells, null);
        collectArrayCells(tileMgr.FoodStorageBoss, staticBlockedCells, null);

        if (tileMgr.BeverageStorage != null && tileMgr.BeverageStorage.Length > 0)
        {
            collectArrayCells(tileMgr.BeverageStorage, staticBlockedCells, cachedBeverageStorageCells);
        }
        else
        {
            collectArrayCells(tileMgr.BeverageStorageBoss, staticBlockedCells, cachedBeverageStorageCells);
        }

        if (tileMgr.GuestTables != null)
        {
            foreach (var pair in tileMgr.GuestTables)
            {
                if (pair.Value != null)
                {
                    Vector3Int pos = pair.Value.tablePosition;
                    staticBlockedCells.Add(new GridPoint(pos.x, pos.y));
                }
            }
        }

        collectTrashCells(tileMgr);
        foreach (Vector3Int trash in cachedTrashCells)
        {
            staticBlockedCells.Add(new GridPoint(trash.x, trash.y));
        }

        isCacheBuilt = walkableCells.Count > 0;
        if (isCacheBuilt)
        {
            Plugin.log?.LogInfo($"[자동영업] 맵 캐시 완료: 이동가능={walkableCells.Count}, 차단={staticBlockedCells.Count}, 음료보관함={cachedBeverageStorageCells.Count}, 쓰레기통={cachedTrashCells.Count}");
        }
    }

    // Tilemap 상호작용 레이어에서 쓰레기통 타일 좌표를 수집하고, 비어 있으면 중심 좌표 폴백을 사용한다.
    private void collectTrashCells(TileManager tileMgr)
    {
        try
        {
            Tilemap? interactMap = tileMgr.interactable;
            if (interactMap != null)
            {
                BoundsInt bounds = interactMap.cellBounds;
                for (int x = bounds.xMin; x < bounds.xMax; x++)
                {
                    for (int y = bounds.yMin; y < bounds.yMax; y++)
                    {
                        Vector3Int pos = new(x, y, bounds.zMin);
                        if (!interactMap.HasTile(pos))
                        {
                            continue;
                        }

                        TileBase? rawTile = interactMap.GetTile(pos);
                        InteractableTile? itile = rawTile != null ? rawTile.TryCast<InteractableTile>() : null;
                        if (itile != null && (itile.type == InteractableTile.TileType.Trash || itile.type == InteractableTile.TileType.Trash_BOSS))
                        {
                            cachedTrashCells.Add(pos);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[자동영업] 쓰레기통 타일맵 스캔 오류: {ex.Message}");
        }

        try
        {
            if (cachedTrashCells.Count == 0 && tileMgr.LayoutGrid != null)
            {
                Vector3 center = tileMgr.GetInteractablesCenter(InteractableTile.TileType.Trash);
                if (center != Vector3.zero)
                {
                    cachedTrashCells.Add(tileMgr.LayoutGrid.WorldToCell(center));
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[자동영업] 쓰레기통 중심 좌표 폴백 오류: {ex.Message}");
        }
    }

    // Vector3Int 배열 좌표를 차단 집합과 선택적 대상 목록에 반영한다.
    private static void collectArrayCells(
        Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3Int>? cells,
        HashSet<GridPoint> blocked,
        List<Vector3Int>? outList)
    {
        if (cells == null)
        {
            return;
        }

        for (int i = 0; i < cells.Length; i++)
        {
            Vector3Int pos = cells[i];
            blocked.Add(new GridPoint(pos.x, pos.y));
            outList?.Add(pos);
        }
    }

    // 현재 플레이어 셀에서 목표 셀들의 인접 대기 셀까지의 가중치 A* 최적 경로를 계산한다.
    private bool recomputePath(Vector3Int playerCell, List<Vector3Int> targetCells)
    {
        List<GridPoint> gridTargets = new(targetCells.Count);
        foreach (Vector3Int t in targetCells)
        {
            gridTargets.Add(new GridPoint(t.x, t.y));
        }

        GridPoint startPoint = new(playerCell.x, playerCell.y);
        AdjacentPathResult result = GridPathfinder.findNearestAdjacentPath(
            startPoint,
            gridTargets,
            walkableCells,
            staticBlockedCells,
            temporaryPenalties.Count > 0 ? temporaryPenalties : null,
            lastMoveDirection);

        if (!result.found)
        {
            hasActivePath = false;
            return false;
        }

        plannedStandCell = result.standCell;
        plannedInteractCell = result.interactTargetCell;
        currentWaypoints = result.waypoints;
        currentWaypointIndex = 0;
        segmentStartCell = startPoint;
        hasActivePath = true;
        return true;
    }

    // 도착 시 이동 정지, 대상 방향 회전/포커스 갱신, 경로 상태 초기화를 일괄 수행한다.
    private bool completeArrival(
        WorkScenePlayerInputGenerator player,
        TileManager tileMgr,
        Vector3 playerWorld3,
        Vector3Int targetCell,
        out Vector3Int arrivedTargetCell)
    {
        stopMovement(player);
        faceAndFocusTarget(player, tileMgr, playerWorld3, targetCell);
        arrivedTargetCell = targetCell;
        resetPathState();
        return true;
    }

    // 직교 세그먼트(수평/수직)를 기준으로 코너 컷·x/y축 오버슈트 없는 이동 벡터와 Sprint 여부를 계산한다.
    private bool evaluateSegmentStep(
        GridPoint segStart,
        GridPoint segEnd,
        GridPoint? nextWp,
        Vector2 segEndWorld,
        GridPoint playerGrid,
        Vector2 playerWorld,
        bool isFinalWaypoint,
        float deltaTime,
        out bool reached,
        out bool shouldSprint,
        out Vector2 moveInput,
        out GridPoint? stepDir)
    {
        reached = false;
        shouldSprint = false;
        moveInput = Vector2.zero;
        stepDir = null;

        bool isHorizontal = segStart.y == segEnd.y && segStart.x != segEnd.x;
        bool isVertical = segStart.x == segEnd.x && segStart.y != segEnd.y;
        float predictStep = estimatedSpeed * deltaTime * 1.05f;
        bool blockEarlyCornerTurn = shouldBlockEarlyCornerTurn(playerGrid, segEnd, nextWp);

        if (isHorizontal)
        {
            int travelSign = Math.Sign(segEnd.x - segStart.x);
            stepDir = new GridPoint(travelSign, 0);
            float alongDist = (segEndWorld.x - playerWorld.x) * travelSign;
            float crossError = segEndWorld.y - playerWorld.y;

            if (checkSegmentReached(alongDist, crossError, playerGrid == segEnd, isFinalWaypoint, blockEarlyCornerTurn, predictStep))
            {
                reached = true;
                return true;
            }

            // 현재 셀 바로 앞이 정적벽이면 벽으로 밀지 않고 세그먼트 축(또는 열린 옆 칸)으로 먼저 빠져나온다.
            if (tryBuildWallBypassMove(playerGrid, segEnd, stepDir.Value, isHorizontal: true, out Vector2 bypassInput))
            {
                shouldSprint = false;
                moveInput = bypassInput;
                return true;
            }

            // 코너 웨이포인트에서는 오버슈트 시 역주행 진동을 막되, 코너 셀 미진입 차단 중이면 진입할 때까지 계속 밀어준다.
            bool mustEnterEndCell = blockEarlyCornerTurn && playerGrid != segEnd;
            float alongComponent = computeAlongComponent(alongDist, travelSign, isFinalWaypoint, mustEnterEndCell);
            float crossComponent = computeWallSafeCrossCorrection(playerGrid, crossError, isHorizontal: true);
            Vector2 rawDir = new(alongComponent, crossComponent);
            if (!isFinalWaypoint && rawDir.sqrMagnitude < 0.0001f)
            {
                reached = true;
                return true;
            }
            finalizeMoveCommand(rawDir, Math.Max(0f, alongDist), isFinalWaypoint, out shouldSprint, out moveInput);
            return true;
        }

        if (isVertical)
        {
            int travelSign = Math.Sign(segEnd.y - segStart.y);
            stepDir = new GridPoint(0, travelSign);
            float alongDist = (segEndWorld.y - playerWorld.y) * travelSign;
            float crossError = segEndWorld.x - playerWorld.x;

            if (checkSegmentReached(alongDist, crossError, playerGrid == segEnd, isFinalWaypoint, blockEarlyCornerTurn, predictStep))
            {
                reached = true;
                return true;
            }

            // 현재 셀 바로 앞이 정적벽이면 벽으로 밀지 않고 세그먼트 축(또는 열린 옆 칸)으로 먼저 빠져나온다.
            if (tryBuildWallBypassMove(playerGrid, segEnd, stepDir.Value, isHorizontal: false, out Vector2 bypassInput))
            {
                shouldSprint = false;
                moveInput = bypassInput;
                return true;
            }

            bool mustEnterEndCell = blockEarlyCornerTurn && playerGrid != segEnd;
            float alongComponent = computeAlongComponent(alongDist, travelSign, isFinalWaypoint, mustEnterEndCell);
            float crossComponent = computeWallSafeCrossCorrection(playerGrid, crossError, isHorizontal: false);
            Vector2 rawDir = new(crossComponent, alongComponent);
            if (!isFinalWaypoint && rawDir.sqrMagnitude < 0.0001f)
            {
                reached = true;
                return true;
            }
            finalizeMoveCommand(rawDir, Math.Max(0f, alongDist), isFinalWaypoint, out shouldSprint, out moveInput);
            return true;
        }

        // 비직교 폴백(단일 셀 정렬 등)
        Vector2 diff = segEndWorld - playerWorld;
        float dist = diff.magnitude;
        float arriveTol = isFinalWaypoint ? standCellCenterDist : cornerReachDist;
        if (dist <= arriveTol || (isFinalWaypoint && playerGrid == segEnd && dist <= predictStep))
        {
            reached = true;
            return true;
        }

        finalizeMoveCommand(diff, dist, isFinalWaypoint, out shouldSprint, out moveInput);
        return true;
    }

    // 다음 세그먼트 방향으로 미리 꺾었을 때 현재 셀 바로 앞이 정적벽인지 검사해 조기 코너 전환을 막는다.
    private bool shouldBlockEarlyCornerTurn(GridPoint playerGrid, GridPoint segEnd, GridPoint? nextWp)
    {
        if (!nextWp.HasValue)
        {
            return false;
        }

        int nextDx = Math.Sign(nextWp.Value.x - segEnd.x);
        int nextDy = Math.Sign(nextWp.Value.y - segEnd.y);
        GridPoint nextStepDir = nextDx != 0 ? new GridPoint(nextDx, 0) : new GridPoint(0, nextDy);
        if (nextStepDir.x == 0 && nextStepDir.y == 0)
        {
            return false;
        }

        GridPoint cellAheadInNextDir = new(playerGrid.x + nextStepDir.x, playerGrid.y + nextStepDir.y);
        return isCellBlocked(cellAheadInNextDir);
    }

    // 현재 셀에서 주축 진행 방향 바로 앞이 정적벽일 때 세그먼트 축이나 열린 측면으로 우회 이동 벡터를 생성한다.
    private bool tryBuildWallBypassMove(
        GridPoint playerGrid,
        GridPoint segEnd,
        GridPoint stepDir,
        bool isHorizontal,
        out Vector2 bypassInput)
    {
        bypassInput = Vector2.zero;
        GridPoint aheadCell = new(playerGrid.x + stepDir.x, playerGrid.y + stepDir.y);
        if (!isCellBlocked(aheadCell))
        {
            return false;
        }

        if (isHorizontal)
        {
            int preferredDy = Math.Sign(segEnd.y - playerGrid.y);
            if (preferredDy != 0 && !isCellBlocked(new GridPoint(playerGrid.x, playerGrid.y + preferredDy)))
            {
                bypassInput = new Vector2(0f, preferredDy * 0.85f);
                return true;
            }

            // 세그먼트 축과 같아도 앞이 막혔다면 위/아래 중 대각선 앞쪽이 열린 방향으로 비켜선다.
            bool upOpen = !isCellBlocked(new GridPoint(playerGrid.x, playerGrid.y + 1)) &&
                          !isCellBlocked(new GridPoint(aheadCell.x, aheadCell.y + 1));
            bool downOpen = !isCellBlocked(new GridPoint(playerGrid.x, playerGrid.y - 1)) &&
                            !isCellBlocked(new GridPoint(aheadCell.x, aheadCell.y - 1));
            if (upOpen && !downOpen)
            {
                bypassInput = new Vector2(0f, 0.85f);
                return true;
            }
            if (downOpen && !upOpen)
            {
                bypassInput = new Vector2(0f, -0.85f);
                return true;
            }
        }
        else
        {
            int preferredDx = Math.Sign(segEnd.x - playerGrid.x);
            if (preferredDx != 0 && !isCellBlocked(new GridPoint(playerGrid.x + preferredDx, playerGrid.y)))
            {
                bypassInput = new Vector2(preferredDx * 0.85f, 0f);
                return true;
            }

            // 세그먼트 축과 같아도 앞이 막혔다면 좌/우 중 대각선 앞쪽이 열린 방향으로 비켜선다.
            bool rightOpen = !isCellBlocked(new GridPoint(playerGrid.x + 1, playerGrid.y)) &&
                             !isCellBlocked(new GridPoint(aheadCell.x + 1, aheadCell.y));
            bool leftOpen = !isCellBlocked(new GridPoint(playerGrid.x - 1, playerGrid.y)) &&
                            !isCellBlocked(new GridPoint(aheadCell.x - 1, aheadCell.y));
            if (rightOpen && !leftOpen)
            {
                bypassInput = new Vector2(0.85f, 0f);
                return true;
            }
            if (leftOpen && !rightOpen)
            {
                bypassInput = new Vector2(-0.85f, 0f);
                return true;
            }
        }

        return false;
    }

    // 주축 남은 거리와 횡방향 오차를 기준으로 코너 통과 또는 최종 도착 여부를 판정한다.
    private static bool checkSegmentReached(
        float alongDist,
        float crossError,
        bool isOnEndCell,
        bool isFinalWaypoint,
        bool blockEarlyCornerTurn,
        float predictStep)
    {
        float absCross = Math.Abs(crossError);
        if (isFinalWaypoint)
        {
            // 최종 셀에서는 목표 중심을 넘기 직전이거나 인접 셀 중심 허용 범위 내에 들어오면 즉시 정지한다.
            if (isOnEndCell && (alongDist <= Math.Max(finalAxisArriveDist, predictStep) && absCross <= standCellCenterDist))
            {
                return true;
            }

            return Math.Abs(alongDist) <= finalAxisArriveDist && absCross <= standCellCenterDist;
        }

        // 다음 세그먼트 방향 바로 앞이 정적벽이면 코너 셀에 진입할 때까지 조기 꺾기를 금지한다. (단, 좌표 오프셋 데드락 방지를 위해 -0.18 이하 오버슈트 시 허용)
        if (blockEarlyCornerTurn && !isOnEndCell && alongDist > -0.18f)
        {
            return false;
        }

        float reachTol = blockEarlyCornerTurn ? tightCornerReachDist : cornerReachDist;

        // 코너 웨이포인트: 주축에 도달하거나 살짝 지나쳤고 같은 타일 폭 이내라면 되돌아가지 않고 다음 세그먼트로 전환한다.
        if (alongDist <= reachTol && absCross <= cornerCrossTrackTol)
        {
            return true;
        }

        return alongDist <= 0.02f && absCross <= cornerPassCrossTrackTol;
    }

    // 주축 진행 성분을 계산한다. 코너 웨이포인트에서는 오버슈트 시 역주행 진동을 방지한다.
    private static float computeAlongComponent(float alongDist, int travelSign, bool isFinalWaypoint, bool mustEnterEndCell)
    {
        if (alongDist > 0.03f || (mustEnterEndCell && alongDist > -0.18f))
        {
            return travelSign;
        }

        if (!isFinalWaypoint)
        {
            return 0f;
        }

        return alongDist < -0.03f ? -travelSign : 0f;
    }

    // 세그먼트 중심선 기준 횡방향 오차를 보정하되, 한쪽 벽으로 밀어붙이는 비빔 상황은 감쇠한다.
    private float computeWallSafeCrossCorrection(GridPoint playerGrid, float crossError, bool isHorizontal)
    {
        if (Math.Abs(crossError) <= crossTrackDeadzone)
        {
            return 0f;
        }

        float correction = Math.Clamp(crossError * crossTrackGain, -maxCrossTrackRatio, maxCrossTrackRatio);
        int crossSign = Math.Sign(crossError);
        GridPoint wallSideCell = isHorizontal
            ? new GridPoint(playerGrid.x, playerGrid.y + crossSign)
            : new GridPoint(playerGrid.x + crossSign, playerGrid.y);
        GridPoint oppositeSideCell = isHorizontal
            ? new GridPoint(playerGrid.x, playerGrid.y - crossSign)
            : new GridPoint(playerGrid.x - crossSign, playerGrid.y);

        // 보정 방향 바로 옆이 벽이고 반대쪽은 열려 있으면 벽 쪽으로 과도하게 밀지 않는다.
        if (isCellBlocked(wallSideCell) && !isCellBlocked(oppositeSideCell) && Math.Abs(crossError) < 0.35f)
        {
            return correction * 0.20f;
        }

        return correction;
    }

    // 남은 거리에 따라 Sprint 해제 여부와 감속 스케일이 적용된 최종 이동 입력 벡터를 계산한다.
    private static void finalizeMoveCommand(
        Vector2 rawDir,
        float remainingDist,
        bool isFinalWaypoint,
        out bool shouldSprint,
        out Vector2 moveInput)
    {
        float sprintReleaseDist = isFinalWaypoint ? sprintReleaseDistGoal : sprintReleaseDistCorner;
        shouldSprint = remainingDist > sprintReleaseDist;

        if (rawDir.sqrMagnitude < 0.0001f)
        {
            moveInput = Vector2.zero;
            return;
        }

        float scale = remainingDist < slowDownStartDist
            ? Math.Clamp(remainingDist / slowDownStartDist, minInputScale, 1f)
            : 1f;
        moveInput = rawDir.normalized * scale;
    }

    // 현재 플레이어 셀이 진행 중인 직교 세그먼트에서 크게 벗어났는지 확인한다.
    private bool isOffCurrentSegment(GridPoint playerGrid)
    {
        if (currentWaypointIndex >= currentWaypoints.Count)
        {
            return false;
        }

        GridPoint segEnd = currentWaypoints[currentWaypointIndex];
        int minX = Math.Min(segmentStartCell.x, segEnd.x);
        int maxX = Math.Max(segmentStartCell.x, segEnd.x);
        int minY = Math.Min(segmentStartCell.y, segEnd.y);
        int maxY = Math.Max(segmentStartCell.y, segEnd.y);

        int dx = playerGrid.x < minX ? minX - playerGrid.x : (playerGrid.x > maxX ? playerGrid.x - maxX : 0);
        int dy = playerGrid.y < minY ? minY - playerGrid.y : (playerGrid.y > maxY ? playerGrid.y - maxY : 0);
        return (dx + dy) >= offPathManhattanLimit;
    }

    // 정체 시 충돌 셀 또는 진행 방향 바로 앞 셀에 임시 고비용 페널티를 부여해 A*가 우회 경로를 찾게 한다.
    private void penalizeBlockedCellAhead(GridPoint playerGrid)
    {
        GridPoint? targetPenaltyCell = null;

        // 실제 벽 충돌로 감지된 셀이 이동 가능한 후보 셀(동적 장애물 등)이면 우선 페널티를 부여한다.
        if (lastCollisionCell.HasValue && lastCollisionCell.Value != playerGrid && !isCellBlocked(lastCollisionCell.Value))
        {
            targetPenaltyCell = lastCollisionCell.Value;
        }

        if (!targetPenaltyCell.HasValue)
        {
            GridPoint dir;
            if (lastMoveDirection.HasValue)
            {
                dir = lastMoveDirection.Value;
            }
            else if (currentWaypointIndex < currentWaypoints.Count)
            {
                GridPoint wp = currentWaypoints[currentWaypointIndex];
                int dx = Math.Sign(wp.x - playerGrid.x);
                int dy = Math.Sign(wp.y - playerGrid.y);
                dir = Math.Abs(wp.x - playerGrid.x) >= Math.Abs(wp.y - playerGrid.y)
                    ? new GridPoint(dx, 0)
                    : new GridPoint(0, dy);
            }
            else
            {
                return;
            }

            if (dir.x == 0 && dir.y == 0)
            {
                return;
            }

            targetPenaltyCell = new GridPoint(playerGrid.x + dir.x, playerGrid.y + dir.y);
        }

        GridPoint ahead = targetPenaltyCell.Value;
        float current = temporaryPenalties.TryGetValue(ahead, out float existing) ? existing : 0f;
        temporaryPenalties[ahead] = current + temporaryPenaltyValue;
        temporaryPenaltyTimers[ahead] = temporaryPenaltyLifetimeSec;
    }

    // 이동 명령을 캐릭터에 전달하고 다음 프레임 벽 충돌 감지를 위해 입력 벡터를 기록한다.
    private void applyMoveCommand(WorkScenePlayerInputGenerator player, bool shouldSprint, Vector2 moveInput)
    {
        player.Sprint = shouldSprint;
        player.UpdateInputDirection(moveInput);
        lastCommandedInput = moveInput;
        hasLastCommandedInput = moveInput.sqrMagnitude >= 0.0001f;
    }

    // 직전 프레임 이동 명령 대비 실제 전진량을 비교해 벽 충돌을 감지하고 로그를 기록한다.
    private void detectAndLogWallCollision(GridPoint playerGrid, Vector2 currentWorld, float deltaTime)
    {
        if (wallCollisionLogCooldown > 0f)
        {
            wallCollisionLogCooldown -= deltaTime;
        }

        if (!hasLastWorldPos || !hasLastCommandedInput || deltaTime <= 0.0001f)
        {
            wallHitElapsed = 0f;
            isCollidingWall = false;
            return;
        }

        float cmdMag = lastCommandedInput.magnitude;
        if (cmdMag < 0.20f)
        {
            wallHitElapsed = 0f;
            isCollidingWall = false;
            return;
        }

        Vector2 cmdDir = lastCommandedInput / cmdMag;
        Vector2 actualDelta = currentWorld - lastWorldPos;
        float forwardSpeed = Vector2.Dot(actualDelta, cmdDir) / deltaTime;
        float expectedMinSpeed = Math.Max(
            wallCollisionMinAbsSpeed,
            baselineMoveSpeed * cmdMag * wallCollisionMinSpeedRatio);

        if (forwardSpeed < expectedMinSpeed)
        {
            wallHitElapsed += deltaTime;
            if (wallHitElapsed < wallHitConfirmSeconds)
            {
                return;
            }

            resolveCollisionWallCell(playerGrid, cmdDir, out GridPoint wallCell, out bool isStaticWall);
            lastCollisionCell = wallCell;

            if (!isCollidingWall || wallCollisionLogCooldown <= 0f)
            {
                string wallKind = isStaticWall ? "정적벽" : "동적/미등록";
                string wpText = currentWaypointIndex < currentWaypoints.Count
                    ? $"({currentWaypoints[currentWaypointIndex].x},{currentWaypoints[currentWaypointIndex].y})"
                    : $"({plannedStandCell.x},{plannedStandCell.y})";

                Plugin.log?.LogWarning(
                    $"[자동영업] 벽 충돌: 위치=({playerGrid.x},{playerGrid.y}) 월드=({currentWorld.x:F2},{currentWorld.y:F2}) " +
                    $"방향={formatDirectionName(cmdDir)} 입력=({lastCommandedInput.x:F2},{lastCommandedInput.y:F2}) " +
                    $"전진속도={forwardSpeed:F2}/{expectedMinSpeed:F2} 충돌셀=({wallCell.x},{wallCell.y})[{wallKind}] " +
                    $"목표WP={wpText} 정체={totalStuckElapsed:F2}s");

                wallCollisionLogCooldown = wallCollisionLogCooldownSec;
            }

            isCollidingWall = true;
            return;
        }

        wallHitElapsed = 0f;
        isCollidingWall = false;

        // 정상 주행 시 캐릭터의 실제 기준 이동 속도를 완만하게 학습한다.
        if (cmdMag >= 0.85f && forwardSpeed > 1.50f)
        {
            baselineMoveSpeed = baselineMoveSpeed * 0.90f + forwardSpeed * 0.10f;
        }
    }

    // 앵커 이탈 거리 및 웨이포인트 접근 거리를 기반으로 실질적인 이동 진행도를 판정하고 끼임 복구를 수행한다.
    private bool updateProgressAndHandleStuck(
        TileManager tileMgr,
        WorkScenePlayerInputGenerator player,
        Vector3Int playerCell,
        GridPoint playerGrid,
        Vector2 playerWorld2,
        List<Vector3Int> targetCells,
        float deltaTime)
    {
        GridPoint activeWp = currentWaypointIndex < currentWaypoints.Count
            ? currentWaypoints[currentWaypointIndex]
            : plannedStandCell;
        Vector3 activeWpWorld3 = tileMgr.GetCellCenterWorld(new Vector3Int(activeWp.x, activeWp.y, 0));
        float currentWpDist = Vector2.Distance(playerWorld2, new Vector2(activeWpWorld3.x, activeWpWorld3.y));

        Vector3 goalWorld3 = tileMgr.GetCellCenterWorld(new Vector3Int(plannedStandCell.x, plannedStandCell.y, 0));
        float currentGoalDist = Vector2.Distance(playerWorld2, new Vector2(goalWorld3.x, goalWorld3.y));

        if (!trackedGoalCell.HasValue || trackedGoalCell.Value != plannedStandCell)
        {
            trackedGoalCell = plannedStandCell;
            bestGoalDist = currentGoalDist;
            hasReplannedSinceGoalProgress = false;
        }

        if (currentWaypointIndex != trackedWaypointIndex)
        {
            trackedWaypointIndex = currentWaypointIndex;
            bestWaypointDist = currentWpDist;
        }

        bool hasAnchorProgress = Vector2.Distance(playerWorld2, progressAnchorPos) >= minAnchorProgressDist;
        bool hasWaypointProgress = currentWpDist <= bestWaypointDist - minWaypointProgressDist;
        bool hasGoalProgress = currentGoalDist <= bestGoalDist - minGoalProgressDist;

        // 전역 목표 거리가 줄었거나, replan 없는 정상 우회 주행에서 웨이포인트에 전진 중일 때만 totalStuckElapsed를 초기화한다.
        if (recenterRemaining <= 0f && hasGoalProgress)
        {
            bestGoalDist = Math.Min(bestGoalDist, currentGoalDist);
            hasReplannedSinceGoalProgress = false;
            progressAnchorPos = playerWorld2;
            bestWaypointDist = Math.Min(bestWaypointDist, currentWpDist);
            totalStuckElapsed = 0f;
            replanStuckElapsed = 0f;
            return true;
        }

        if (recenterRemaining <= 0f && (hasAnchorProgress || hasWaypointProgress))
        {
            progressAnchorPos = playerWorld2;
            bestWaypointDist = Math.Min(bestWaypointDist, currentWpDist);
            replanStuckElapsed = 0f;
            if (!hasReplannedSinceGoalProgress && !isCollidingWall && hasWaypointProgress)
            {
                totalStuckElapsed = 0f;
                return true;
            }
        }

        totalStuckElapsed += deltaTime;
        replanStuckElapsed += deltaTime;

        if (totalStuckElapsed >= stuckAbortSeconds)
        {
            Plugin.log?.LogWarning($"[자동영업] 이동 정체({totalStuckElapsed:F1}s): 위치=({playerCell.x},{playerCell.y}) → 목표={formatTargetCells(targetCells)}");
            stopMovement(player);
            resetPathState();
            return false;
        }

        if (replanStuckElapsed >= stuckReplanSeconds && recenterRemaining <= 0f)
        {
            replanStuckElapsed = 0f;
            hasReplannedSinceGoalProgress = true;
            penalizeBlockedCellAhead(playerGrid);
            recomputePath(playerCell, targetCells);
            trackedWaypointIndex = -1;
            bestWaypointDist = float.MaxValue;

            // 벽이나 모서리에 걸쳐 있을 때 열린 방향을 고려한 안전 지점으로 짧게 정렬해 몸을 뗀다.
            Vector2 safeTarget = computeSafeRecenterTarget(tileMgr, playerCell, playerGrid);
            if (Vector2.Distance(playerWorld2, safeTarget) >= recenterTriggerOffset)
            {
                recenterTargetWorld = safeTarget;
                recenterRemaining = recenterDurationSeconds;
            }
        }

        return true;
    }

    // 현재 셀 중심을 기준으로 주변 벽 반대쪽(열린 공간)으로 살짝 치우친 안전 탈출 지점을 계산한다.
    private Vector2 computeSafeRecenterTarget(TileManager tileMgr, Vector3Int playerCell, GridPoint playerGrid)
    {
        Vector3 cellCenter3 = tileMgr.GetCellCenterWorld(playerCell);
        Vector2 cellCenter2 = new(cellCenter3.x, cellCenter3.y);

        Vector2 pushAway = Vector2.zero;
        if (isCellBlocked(new GridPoint(playerGrid.x + 1, playerGrid.y))) pushAway.x -= 1f;
        if (isCellBlocked(new GridPoint(playerGrid.x - 1, playerGrid.y))) pushAway.x += 1f;
        if (isCellBlocked(new GridPoint(playerGrid.x, playerGrid.y + 1))) pushAway.y -= 1f;
        if (isCellBlocked(new GridPoint(playerGrid.x, playerGrid.y - 1))) pushAway.y += 1f;

        if (pushAway.sqrMagnitude > 0.01f)
        {
            return cellCenter2 + pushAway.normalized * 0.14f;
        }

        return cellCenter2;
    }

    // 이동 입력 방향과 가장 일치하는 인접 벽 셀(정적 차단 우선, 없으면 전방 동적 셀)을 판별한다.
    private void resolveCollisionWallCell(GridPoint playerGrid, Vector2 cmdDir, out GridPoint wallCell, out bool isStaticWall)
    {
        float bestDot = 0.25f;
        GridPoint bestBlocked = playerGrid;
        bool foundStatic = false;

        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                if (dx == 0 && dy == 0)
                {
                    continue;
                }

                GridPoint neighbor = new(playerGrid.x + dx, playerGrid.y + dy);
                if (!isCellBlocked(neighbor))
                {
                    continue;
                }

                Vector2 offsetDir = new Vector2(dx, dy).normalized;
                float dot = Vector2.Dot(cmdDir, offsetDir);
                if (dot > bestDot)
                {
                    bestDot = dot;
                    bestBlocked = neighbor;
                    foundStatic = true;
                }
            }
        }

        if (foundStatic)
        {
            wallCell = bestBlocked;
            isStaticWall = true;
            return;
        }

        int stepX = Math.Abs(cmdDir.x) >= 0.35f ? Math.Sign(cmdDir.x) : 0;
        int stepY = Math.Abs(cmdDir.y) >= 0.35f ? Math.Sign(cmdDir.y) : 0;
        wallCell = new GridPoint(playerGrid.x + stepX, playerGrid.y + stepY);
        isStaticWall = false;
    }

    // 해당 격자 셀이 이동 불가 영역이거나 정적 장애물인지 확인한다.
    private bool isCellBlocked(GridPoint cell)
    {
        return !walkableCells.Contains(cell) || staticBlockedCells.Contains(cell);
    }

    // 이동 방향 단위 벡터를 진단 로그용 한글 8방향 문자열로 변환한다.
    private static string formatDirectionName(Vector2 dir)
    {
        string vertical = dir.y > 0.35f ? "상" : (dir.y < -0.35f ? "하" : string.Empty);
        string horizontal = dir.x > 0.35f ? "우" : (dir.x < -0.35f ? "좌" : string.Empty);
        string combined = vertical + horizontal;
        return string.IsNullOrEmpty(combined) ? "정지" : combined;
    }

    // 매 프레임 임시 페널티 타이머를 차감하고 만료된 셀을 정리한다.
    private void updateTemporaryPenalties(float deltaTime)
    {
        if (temporaryPenaltyTimers.Count == 0)
        {
            return;
        }

        penaltyKeyBuffer.Clear();
        foreach (GridPoint key in temporaryPenaltyTimers.Keys)
        {
            penaltyKeyBuffer.Add(key);
        }

        for (int i = 0; i < penaltyKeyBuffer.Count; i++)
        {
            GridPoint key = penaltyKeyBuffer[i];
            float remaining = temporaryPenaltyTimers[key] - deltaTime;
            if (remaining <= 0f)
            {
                temporaryPenaltyTimers.Remove(key);
                temporaryPenalties.Remove(key);
            }
            else
            {
                temporaryPenaltyTimers[key] = remaining;
            }
        }
    }

    // 직전 프레임 위치와의 거리로 플레이어의 실제 이동 속도를 지수 이동 평균으로 추정한다.
    private void updateEstimatedSpeed(Vector2 currentWorld, float deltaTime)
    {
        if (hasLastWorldPos && deltaTime > 0.0001f)
        {
            float instantSpeed = Vector2.Distance(currentWorld, lastWorldPos) / deltaTime;
            estimatedSpeed = estimatedSpeed <= 0.01f
                ? instantSpeed
                : (estimatedSpeed * 0.7f + instantSpeed * 0.3f);
        }

        lastWorldPos = currentWorld;
        hasLastWorldPos = true;
    }

    // 플레이어가 목표 타일과 맨해튼 거리 1인 대기 셀의 중심 근처에 도달했는지 검사한다.
    private static bool tryCheckArrival(
        TileManager tileMgr,
        Vector3Int playerCell,
        Vector3 playerWorld,
        List<Vector3Int> targetCells,
        out Vector3Int matchedTarget)
    {
        Vector3 standCenter = tileMgr.GetCellCenterWorld(playerCell);
        float centerDist = Vector2.Distance(
            new Vector2(playerWorld.x, playerWorld.y),
            new Vector2(standCenter.x, standCenter.y));

        if (centerDist <= standCellCenterDist)
        {
            foreach (Vector3Int target in targetCells)
            {
                int manhattan = Math.Abs(playerCell.x - target.x) + Math.Abs(playerCell.y - target.y);
                if (manhattan == 1)
                {
                    matchedTarget = target;
                    return true;
                }
            }
        }

        matchedTarget = Vector3Int.zero;
        return false;
    }

    // 대상 타일 방향으로 미스티아를 회전시키고 상호작용 포커스 타일을 갱신한다.
    private static void faceAndFocusTarget(
        WorkScenePlayerInputGenerator player,
        TileManager tileMgr,
        Vector3 playerWorld,
        Vector3Int targetCell)
    {
        try
        {
            Vector3 targetWorld = tileMgr.GetCellCenterWorld(targetCell);
            int rot = TileManager.FindDirection(playerWorld, targetWorld);
            player.UpdateRotation(rot);
            player.RefreshCurrentFocus();
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"방향 회전/포커스 갱신 오류: {ex.Message}");
        }
    }

    // 플레이어 캐릭터의 현재 월드 좌표를 안전하게 읽는다.
    private static Vector3 getPlayerWorldPosition(WorkScenePlayerInputGenerator player)
    {
        if (player.Character != null)
        {
            return player.Character.transform.position;
        }

        return player.transform.position;
    }

    // 진단 로그 출력을 위해 목표 셀 목록을 짧은 좌표 문자열로 변환한다.
    private static string formatTargetCells(List<Vector3Int> cells)
    {
        if (cells.Count == 0)
        {
            return "없음";
        }

        Vector3Int first = cells[0];
        return cells.Count == 1
            ? $"({first.x},{first.y})"
            : $"({first.x},{first.y}) 외 {cells.Count - 1}곳";
    }
}
