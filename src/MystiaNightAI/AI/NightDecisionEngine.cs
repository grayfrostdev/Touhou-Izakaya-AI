using System;
using System.Collections.Generic;
using MystiaNightAI.Models;

namespace MystiaNightAI.AI;

// 밤 영업 상태 스냅샷을 입력받아 피버 점화, 특수/일반 손님 주문 우선순위, 조리기구 배정을 종합해 상위 N개 행동을 산출한다.
public static class NightDecisionEngine
{
    // 조리 시작 시 기록하는 '기구 인덱스 → 대상 좌석' 예약 테이블
    private static readonly Dictionary<int, int> cookerDeskReservations = new();
    // 예약 기구에서 수거한 뒤 서빙까지 이어주는 '대상 좌석 → 예약 음식명' 테이블
    private static readonly Dictionary<int, string> trayFoodDeskReservations = new();
    // 예약 조리 후 실제 완성 태그가 주문/기피 조건과 맞지 않아 서빙 실패한 '좌석 → 제외 레시피명' 테이블
    private static readonly Dictionary<int, HashSet<string>> rejectedFoodsByDesk = new();
    // 좌석별 마지막 손님·주문 시그니처 (동일 좌석에 새 손님/새 주문이 들어오면 이전 예약·차단을 즉시 초기화)
    private static readonly Dictionary<int, string> deskOrderSignatures = new();
    // 방금 완성 음식을 수거해 비워진 조리 기구 인덱스 (해당 기구 즉시 재조리 판단용)
    private static int lastExtractedCookerIndex = -1;
    // 던지기 버프 OFF 상태에서 손에 음식을 들고 직접 서빙하러 나간 상태 (트레이 보유 음식 전부 서빙 후 복귀)
    private static bool isDirectServeRunActive;
    // 예약 상태 변경 시 상태 시그니처 갱신을 유도하기 위한 버전 카운터
    public static int reservationVersion { get; private set; }
    // 마지막 의사결정에서 주문이 남아있음에도 행동 후보에서 누락된 희귀 손님 진단 사유 목록
    private static readonly List<string> lastSkippedSpecialDiagnostics = new();
    public static IReadOnlyList<string> skippedSpecialDiagnostics => lastSkippedSpecialDiagnostics;
    public static bool hasSkippedSpecialGuest => lastSkippedSpecialDiagnostics.Count > 0;
    // 지금 당장 실행할 수 없어 조건 충족을 기다리는 작업 대기열
    private static readonly List<WaitingAction> lastWaitingActions = new();
    public static IReadOnlyList<WaitingAction> waitingActions => lastWaitingActions;

    // 한 프레임 의사결정에 필요한 전역 배치 조건과 손님별 트레이·완성물 매칭 결과를 묶는 컨텍스트
    private sealed class DecisionContext
    {
        public bool isThrowDeliverActive { get; init; }
        public bool isDirectServeRun { get; init; }
        public bool allowSpecialCookerForNormal { get; init; }
        public bool allowNormalBeverageServe { get; init; }
        public bool shouldBatchExtractBeforeServe { get; init; }
        public bool shouldBatchFetchSpecialBeverages { get; init; }
        public CookerSnapshot? justExtractedIdleCooker { get; init; }
        public Dictionary<int, FoodItemSnapshot?> matchedTrayFoodByDesk { get; init; } = new();
        public Dictionary<int, FoodItemSnapshot?> matchedTrayBevByDesk { get; init; } = new();
        public Dictionary<int, CookerSnapshot?> matchedFinishedCookerByDesk { get; init; } = new();
        public HashSet<int> usedTrayBevIndices { get; init; } = new();
    }

    // 조리 시작 확정 시 해당 기구를 특정 손님 좌석 전용으로 예약한다.
    public static void reserveCookerForDesk(int cookerGridIndex, int targetDeskCode)
    {
        if (cookerGridIndex < 0 || targetDeskCode < 0)
        {
            return;
        }

        bool changed = false;
        if (lastExtractedCookerIndex == cookerGridIndex)
        {
            lastExtractedCookerIndex = -1;
            changed = true;
        }

        if (!cookerDeskReservations.TryGetValue(cookerGridIndex, out int existing) || existing != targetDeskCode)
        {
            cookerDeskReservations[cookerGridIndex] = targetDeskCode;
            changed = true;
        }

        if (changed)
        {
            reservationVersion++;
        }
    }

    // 예약 기구에서 완성 음식을 수거할 때 기구 예약을 해제하고 트레이 음식→좌석 예약으로 인계한다.
    public static void transferCookerReservationToTray(int cookerGridIndex, string? cookedFoodName)
    {
        bool changed = false;
        if (cookerGridIndex >= 0 && lastExtractedCookerIndex != cookerGridIndex)
        {
            lastExtractedCookerIndex = cookerGridIndex;
            changed = true;
        }

        if (cookerDeskReservations.TryGetValue(cookerGridIndex, out int deskCode))
        {
            cookerDeskReservations.Remove(cookerGridIndex);
            if (!string.IsNullOrWhiteSpace(cookedFoodName))
            {
                trayFoodDeskReservations[deskCode] = cookedFoodName;
            }
            changed = true;
        }

        if (changed)
        {
            reservationVersion++;
        }
    }

    // 던지기 버프 OFF 상태에서 직접 서빙 외출을 시작했음을 기록해 트레이 보유 음식을 전부 서빙하고 복귀하도록 유지한다.
    public static void enterDirectServeRun()
    {
        if (!isDirectServeRunActive)
        {
            isDirectServeRunActive = true;
            reservationVersion++;
        }
    }

    // 특정 좌석의 서빙 완료·주문 종료 시 트레이 음식 예약을 해제한다.
    public static void clearTrayReservationForDesk(int targetDeskCode)
    {
        if (trayFoodDeskReservations.Remove(targetDeskCode))
        {
            reservationVersion++;
        }
    }

    // 밤 영업 종료·재시작 시 모든 기구·트레이 예약과 실패 레시피 차단을 초기화한다.
    public static void resetReservations()
    {
        if (cookerDeskReservations.Count > 0 ||
            trayFoodDeskReservations.Count > 0 ||
            rejectedFoodsByDesk.Count > 0 ||
            deskOrderSignatures.Count > 0 ||
            lastExtractedCookerIndex >= 0 ||
            isDirectServeRunActive ||
            lastSkippedSpecialDiagnostics.Count > 0 ||
            lastWaitingActions.Count > 0)
        {
            cookerDeskReservations.Clear();
            trayFoodDeskReservations.Clear();
            rejectedFoodsByDesk.Clear();
            deskOrderSignatures.Clear();
            lastExtractedCookerIndex = -1;
            isDirectServeRunActive = false;
            lastSkippedSpecialDiagnostics.Clear();
            lastWaitingActions.Clear();
            reservationVersion++;
        }
    }

    // 현재 밤 영업 상태를 평가해 우선순위가 높은 최대 maxCount개의 행동 목록을 반환한다.
    public static List<PlannedAction> planTopActions(
        NightStateSnapshot snapshot,
        int maxCount = 5,
        SpecialGuestGuideConfig? guideConfig = null)
    {
        List<PlannedAction> candidates = new();
        lastSkippedSpecialDiagnostics.Clear();
        lastWaitingActions.Clear();
        if (!snapshot.isInNightScene)
        {
            return candidates;
        }

        pruneStaleReservations(snapshot);
        CookerRoleAllocator.assignRoles(snapshot.cookers);
        BusyLevel busyLevel = IngredientPolicyEvaluator.evaluateBusyLevel(snapshot);
        string busyText = IngredientPolicyEvaluator.toKoreanLabel(busyLevel);

        // 손님별로 최적 요리·음료 계획을 미리 계산해 트레이/완성물 매칭과 행동 생성에 재사용한다.
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans = new();
        foreach (GuestSnapshot guest in snapshot.guests)
        {
            if (guest.currentOrder == null || guest.currentOrder.isFullfilled)
            {
                continue;
            }

            double baseScore = computeGuestPriorityBaseScore(guest);
            BeverageSnapshot? bevPlan = null;
            bool isFixedBev = false;

            if (guest.currentOrder.needsBeverage)
            {
                if (guest.isSpecial)
                {
                    bevPlan = guideConfig != null
                        ? SpecialGuestGuideTable.trySelectFixedBeverage(guideConfig, snapshot, guest)
                        : null;
                    if (bevPlan != null)
                    {
                        isFixedBev = true;
                    }
                    else
                    {
                        bevPlan = RecipeAndBeverageOptimizer.selectBestBeverageForSpecial(snapshot, guest);
                    }
                }
                else
                {
                    bevPlan = RecipeAndBeverageOptimizer.selectBestBeverageForNormal(snapshot, guest);
                }
            }

            int reservedBevPrice = bevPlan != null ? bevPlan.price : 0;
            FoodPlanCandidate? foodPlan = null;

            if (guest.currentOrder.needsFood)
            {
                if (guest.isSpecial)
                {
                    rejectedFoodsByDesk.TryGetValue(guest.deskCode, out HashSet<string>? rejectedFoods);
                    foodPlan = guideConfig != null
                        ? SpecialGuestGuideTable.tryBuildFixedFoodPlan(guideConfig, snapshot, guest)
                        : null;
                    if (foodPlan != null && rejectedFoods != null && rejectedFoods.Contains(foodPlan.recipe.foodName))
                    {
                        foodPlan = null;
                    }
                    if (foodPlan == null)
                    {
                        foodPlan = RecipeAndBeverageOptimizer.selectBestFoodPlanForSpecial(
                            snapshot,
                            guest,
                            busyLevel,
                            reservedBevPrice,
                            rejectedFoods);
                        if (foodPlan == null && rejectedFoods != null && rejectedFoods.Count > 0)
                        {
                            // 모든 후보가 이전 차단 목록으로 탈락해 영구 패싱되는 것을 막기 위해 차단을 무시하고 최선 요리로 폴백한다.
                            foodPlan = RecipeAndBeverageOptimizer.selectBestFoodPlanForSpecial(
                                snapshot,
                                guest,
                                busyLevel,
                                reservedBevPrice,
                                null);
                        }
                        if (foodPlan != null && !foodPlan.reason.StartsWith("[", StringComparison.Ordinal))
                        {
                            foodPlan.reason = $"[동적계산] {foodPlan.reason}";
                        }
                    }
                }
                else
                {
                    foodPlan = RecipeAndBeverageOptimizer.selectBestFoodPlanForNormal(snapshot, guest, busyLevel);
                }
            }

            guestPlans.Add((guest, baseScore, foodPlan, bevPlan, isFixedBev));
        }

        // 0. 암흑물질(조리 실패물)은 피버/주문 상태와 무관하게 최우선으로 수거·폐기해 기구와 트레이를 비운다.
        planDarkMatterCleanup(snapshot, busyText, candidates);

        // 1. 초반 첫 피버 점화이거나 밀린 주문이 없을 때 피버가 꺼져 있으면 확정 피버 레시피 제작·폐기로 버프를 켠다.
        bool isInitialFeverStart = !snapshot.hasActivatedFeverOnce;
        bool hasPendingOrders = guestPlans.Count > 0;
        if (!snapshot.songBuff.isFeverActive && (isInitialFeverStart || !hasPendingOrders))
        {
            planFeverFirstActions(snapshot, guestPlans, busyText, candidates);
        }
        else
        {
            planLeftoverCleanup(snapshot, guestPlans, busyText, candidates);
        }

        // 2. 손님별 트레이·완성물 매칭과 일괄 수거/던지기/음료/특수기구 보조 규칙 컨텍스트를 계산한다.
        DecisionContext context = buildDecisionContext(snapshot, guestPlans);

        // 2-1. 플레이어 트레이(핸드)에 현재 어떤 손님에게도 배정되지 않은 무수요 음료가 있으면 음료 냉장고에 반납한다.
        planUnusedBeverageReturn(snapshot, context, busyText, candidates);

        // 3. 주문이 들어온 손님들에 대해 즉시 실행 행동과 대기열을 분리 생성한다.
        foreach (var entry in guestPlans)
        {
            planActionsForGuest(
                snapshot,
                context,
                entry.guest,
                entry.baseScore,
                entry.foodPlan,
                entry.bevPlan,
                entry.isFixedBev,
                busyLevel,
                busyText,
                candidates,
                lastWaitingActions);
        }

        // 3-0. 기다려야 하는 작업이 대기열에 있을 때 멈추지 않고 쳐낼 수 있는 보조 작업(트레이 비우기·빈 기구 보조·선행 음료 확보)을 보충한다.
        planWorkWhileWaiting(snapshot, context, guestPlans, busyText, candidates, lastWaitingActions);
        deduplicateAndSortWaitingActions(lastWaitingActions);

        // 3-1. 주문이 남아있는 희귀 손님이 최종 후보에서 누락되었는지 진단 기록을 남긴다.
        recordSkippedSpecialGuestDiagnostics(snapshot, context, guestPlans, candidates);

        // 방금 수거해 비운 기구를 필요로 하는 조리 후보가 없다면 즉시 재조리 추적 상태를 해제한다.
        if (context.justExtractedIdleCooker != null)
        {
            bool hasImmediateRecook = false;
            foreach (PlannedAction action in candidates)
            {
                if (action.actionKind == ActionKind.CookOrder && action.targetCookerIndex == lastExtractedCookerIndex)
                {
                    hasImmediateRecook = true;
                    break;
                }
            }

            if (!hasImmediateRecook)
            {
                lastExtractedCookerIndex = -1;
            }
        }

        // 중복 행동 키를 제거하고 점수 내림차순으로 상위 maxCount개만 추린다.
        List<PlannedAction> deduplicated = deduplicateAndSort(candidates);
        if (deduplicated.Count == 0)
        {
            deduplicated.Add(new PlannedAction
            {
                rank = 1,
                priorityScore = 0,
                actionKind = ActionKind.Idle,
                title = "대기 (처리할 주문 없음)",
                reason = "현재 진행 가능한 주문이나 조리 작업이 없습니다.",
                busyLevelText = busyText
            });
            return deduplicated;
        }

        int limit = Math.Min(maxCount, deduplicated.Count);
        List<PlannedAction> topActions = deduplicated.GetRange(0, limit);
        for (int i = 0; i < topActions.Count; i++)
        {
            topActions[i].rank = i + 1;
        }

        return topActions;
    }

    // 피버·주문 상태와 무관하게 트레이나 조리기구에 남은 암흑물질(실패물)을 최우선 수거·폐기하도록 계획한다.
    private static void planDarkMatterCleanup(
        NightStateSnapshot snapshot,
        string busyText,
        List<PlannedAction> candidates)
    {
        foreach (FoodItemSnapshot item in snapshot.tray.items)
        {
            if (isDarkMatterName(item.name))
            {
                candidates.Add(new PlannedAction
                {
                    priorityScore = 9600.0,
                    actionKind = ActionKind.FeverDiscardFood,
                    title = $"[암흑물질정리] '{item.name}' 폐기",
                    reason = "트레이 내 조리 실패물(암흑물질) 즉시 폐기",
                    recipeId = item.id,
                    recipeName = item.name,
                    busyLevelText = busyText
                });
                break;
            }
        }

        if (!snapshot.tray.isTrayFull)
        {
            foreach (CookerSnapshot cooker in snapshot.cookers)
            {
                if (cooker.isEmptyDesk ||
                    !string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (isDarkMatterName(cooker.resultName))
                {
                    candidates.Add(new PlannedAction
                    {
                        priorityScore = 9550.0,
                        actionKind = ActionKind.ExtractCookedFood,
                        title = $"[암흑물질정리] [{cooker.gridIndex}]{cooker.cookerName} '{cooker.resultName}' 수거",
                        reason = "기구 점유 중인 암흑물질 수거 후 폐기 예정",
                        targetCookerIndex = cooker.gridIndex,
                        targetCookerName = cooker.cookerName,
                        recipeName = cooker.resultName,
                        busyLevelText = busyText
                    });
                    break;
                }
            }
        }
    }

    // 음식 이름이 조리 실패물(암흑물질)에 해당하는지 판별한다.
    private static bool isDarkMatterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("암흑물질", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Dark", StringComparison.OrdinalIgnoreCase);
    }

    // 손님 우선순위 점수 계산: 특수 손님(퀘스트 > 스펠카드 > 유대 < 5 > 기타 특수) > 일반 손님 + 인내심 긴급도 - 거리
    private static double computeGuestPriorityBaseScore(GuestSnapshot guest)
    {
        double score;
        if (guest.isSpecial)
        {
            if (guest.isQuestTarget)
            {
                score = 5000.0;
            }
            else if (guest.canTriggerSpellCard)
            {
                score = 3500.0;
            }
            else if (guest.bondLevel < 5)
            {
                score = 2500.0 + (5 - guest.bondLevel) * 100.0;
            }
            else
            {
                score = 2000.0;
            }
        }
        else
        {
            score = 800.0;
        }

        if (guest.maxPatient > 0 && guest.currentPatient >= 0)
        {
            double ratio = Math.Clamp((double)guest.currentPatient / guest.maxPatient, 0.0, 1.0);
            score += (1.0 - ratio) * 600.0;
        }

        if (guest.distanceFromPlayer > 0)
        {
            score -= guest.distanceFromPlayer * 3.0;
        }

        return score;
    }

    // 피버 미발동 시 열정 상태에 따라 즉시 발동, 불필요 음식 폐기, 완성물 수거, 초간단 요리 제작을 우선 배치한다.
    private static void planFeverFirstActions(
        NightStateSnapshot snapshot,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans,
        string busyText,
        List<PlannedAction> candidates)
    {
        if (snapshot.songBuff.passion >= 100)
        {
            // 열정 100 자동 발동은 게임이 처리하므로 실행 큐를 막지 않고 대기열로 분리해 그동안 다른 일을 계속 쳐낸다.
            lastWaitingActions.Add(new WaitingAction
            {
                waitingReason = WaitingReason.WaitingFeverAutoTrigger,
                priorityScore = 10000.0,
                title = "피버 자동 발동 대기",
                detail = $"열정({snapshot.songBuff.passion})/노래단계({snapshot.songBuff.currentMusicLevel}) 충족 — 대기 중 타 작업 병행"
            });
            return;
        }

        // 트레이에 현재 어떤 대기 손님에게도 필요 없는 음식이 있다면 즉시 폐기한다.
        foreach (FoodItemSnapshot trayItem in snapshot.tray.items)
        {
            if (string.Equals(trayItem.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!isItemNeededByAnyGuest(trayItem, guestPlans))
            {
                candidates.Add(new PlannedAction
                {
                    priorityScore = 9500.0,
                    actionKind = ActionKind.FeverDiscardFood,
                    title = $"[피버충전] '{trayItem.name}' 폐기",
                    reason = "피버 미발동 상태 — 주문과 무관한 트레이 음식 폐기로 열정 순환",
                    recipeId = trayItem.id,
                    recipeName = trayItem.name,
                    busyLevelText = busyText
                });
                break;
            }
        }

        // 일반·공용 기구에 조리가 완료(Finished)된 불필요 음식이 있다면 수거해 버릴 수 있도록 우선 추출한다.
        if (!snapshot.tray.isTrayFull)
        {
            foreach (CookerSnapshot cooker in snapshot.cookers)
            {
                if (cooker.isEmptyDesk ||
                    cooker.assignedRole == CookerRole.SpecialOnly ||
                    !string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!isFinishedCookerNeededByAnyGuest(cooker, guestPlans))
                {
                    candidates.Add(new PlannedAction
                    {
                        priorityScore = 9400.0,
                        actionKind = ActionKind.ExtractCookedFood,
                        title = $"[피버충전] [{cooker.gridIndex}]{cooker.cookerName} '{cooker.resultName}' 수거",
                        reason = "피버용 완성 요리 수거 후 폐기 예정",
                        targetCookerIndex = cooker.gridIndex,
                        targetCookerName = cooker.cookerName,
                        recipeName = cooker.resultName,
                        busyLevelText = busyText
                    });
                    break;
                }
            }
        }

        // 일반·피버용 또는 공용 유휴 기구에 가장 간단한 요리를 올려 피버 게이지를 채운다. (이미 같은 요리를 조리 중이면 중복 제작하지 않는다)
        RecipeSnapshot? simplest = RecipeAndBeverageOptimizer.selectSimplestFeverRecipe(snapshot);
        if (simplest != null && !isFoodAlreadyInCookers(snapshot.cookers, simplest.foodName))
        {
            CookerSnapshot? idleCooker = CookerRoleAllocator.findIdleCooker(
                snapshot.cookers,
                simplest.cookerTypeName,
                forSpecialGuest: false,
                forFeverBoost: true);

            if (idleCooker != null)
            {
                float estSec = simplest.cookTime * Math.Max(0.1f, idleCooker.cookTimeMultiplier);
                bool isPreferredMiso = isPreferredFeverFoodName(simplest.foodName);
                string cookReason = isPreferredMiso
                    ? $"초반/유휴 피버 버프 점화 — 확정 레시피({simplest.foodName}, {estSec:F1}s) 제작·폐기"
                    : $"피버 미발동 — 최단({estSec:F1}s)·최소재료({simplest.ingredientCount}개) 제작·폐기";

                candidates.Add(new PlannedAction
                {
                    priorityScore = 9200.0,
                    actionKind = ActionKind.FeverCookSimple,
                    title = $"[피버충전] [{idleCooker.gridIndex}]{idleCooker.cookerName} ← {simplest.foodName}",
                    reason = cookReason,
                    targetCookerIndex = idleCooker.gridIndex,
                    targetCookerName = idleCooker.cookerName,
                    recipeId = simplest.id,
                    recipeName = simplest.foodName,
                    baseIngredientIds = new List<int>(simplest.ingredientIds),
                    estimatedCookSeconds = estSec,
                    busyLevelText = busyText
                });
            }
        }
    }

    // 손님 우선순위 순으로 트레이 보유물·완성 기구를 중복 없이 배정하고 배치 규칙 플래그를 계산한다.
    private static DecisionContext buildDecisionContext(
        NightStateSnapshot snapshot,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans)
    {
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> sortedPlans = new(guestPlans);
        sortedPlans.Sort((a, b) => b.baseScore.CompareTo(a.baseScore));

        HashSet<int> usedTrayFoodIndices = new();
        HashSet<int> usedTrayBevIndices = new();
        HashSet<int> usedFinishedCookerIndices = new();
        Dictionary<int, FoodItemSnapshot?> matchedTrayFoodByDesk = new();
        Dictionary<int, FoodItemSnapshot?> matchedTrayBevByDesk = new();
        Dictionary<int, CookerSnapshot?> matchedFinishedCookerByDesk = new();

        int trayMatchedFoodCount = 0;
        int finishedExtractableCount = 0;
        int pendingBeverageCount = 0;
        int unstartedFoodOrderCount = 0;
        int specialNeedingBevCount = 0;
        int specialUnfetchedBevCount = 0;

        // 1차 패스: 다른 좌석에 예약된 트레이 음식을 희귀/타 손님이 가로채지 못하도록 예약 좌석 슬롯부터 우선 선점한다.
        foreach (var entry in sortedPlans)
        {
            GuestSnapshot guest = entry.guest;
            OrderSnapshot order = guest.currentOrder!;
            if (!order.needsFood || order.isFoodOccupiedByPartnerWaitress)
            {
                continue;
            }

            FoodItemSnapshot? reservedFood = findReservedTrayFood(snapshot.tray.items, guest, usedTrayFoodIndices, out int reservedIdx);
            if (reservedFood != null && reservedIdx >= 0)
            {
                usedTrayFoodIndices.Add(reservedIdx);
                matchedTrayFoodByDesk[guest.deskCode] = reservedFood;
                trayMatchedFoodCount++;
            }
        }

        // 2차 패스: 예약 외 트레이 음식, 완성 기구, 음료를 우선순위 순으로 매칭한다.
        foreach (var entry in sortedPlans)
        {
            GuestSnapshot guest = entry.guest;
            OrderSnapshot order = guest.currentOrder!;
            bool foodHandledByWaitress = order.isFoodOccupiedByPartnerWaitress;
            bool bevHandledByBarmaid = order.isBeverageOccupiedByPartnerBarmaid;

            matchedTrayFoodByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedFood);
            if (matchedFood == null && order.needsFood && !foodHandledByWaitress)
            {
                matchedFood = findMatchingTrayFood(snapshot.tray.items, snapshot.cookers, guest, entry.foodPlan, usedTrayFoodIndices, out int foodIdx);
                if (matchedFood != null && foodIdx >= 0)
                {
                    usedTrayFoodIndices.Add(foodIdx);
                    trayMatchedFoodCount++;
                }
            }
            matchedTrayFoodByDesk[guest.deskCode] = matchedFood;

            CookerSnapshot? finishedCooker = null;
            if (order.needsFood && !foodHandledByWaitress && matchedFood == null && !snapshot.tray.isTrayFull)
            {
                finishedCooker = findMatchingFinishedCooker(snapshot.cookers, guest, entry.foodPlan, usedFinishedCookerIndices);
                if (finishedCooker != null)
                {
                    usedFinishedCookerIndices.Add(finishedCooker.gridIndex);
                    finishedExtractableCount++;
                }
            }
            matchedFinishedCookerByDesk[guest.deskCode] = finishedCooker;

            // 트레이 보유·완성 대기·조리 중·동료 담당을 제외한 순수 미착수 음식 주문 수를 집계한다.
            if (order.needsFood &&
                !foodHandledByWaitress &&
                !(!guest.isSpecial && order.isFoodOccupiedByPartnerCook) &&
                matchedFood == null &&
                finishedCooker == null &&
                !hasActiveReservedCookerForDesk(snapshot.cookers, guest.deskCode))
            {
                string targetFoodName = entry.foodPlan != null
                    ? entry.foodPlan.recipe.foodName
                    : order.requestFoodText;
                bool alreadyInUnreservedCooker = !string.IsNullOrWhiteSpace(targetFoodName) &&
                                                 isUnreservedFoodAlreadyInCookers(snapshot.cookers, targetFoodName);
                if (!alreadyInUnreservedCooker)
                {
                    unstartedFoodOrderCount++;
                }
            }

            FoodItemSnapshot? matchedBev = null;
            if (order.needsBeverage && !bevHandledByBarmaid)
            {
                pendingBeverageCount++;
                matchedBev = findMatchingTrayBeverage(snapshot.tray.items, guest, entry.bevPlan, entry.isFixedBev, usedTrayBevIndices, out int bevIdx);
                if (matchedBev != null && bevIdx >= 0)
                {
                    usedTrayBevIndices.Add(bevIdx);
                }

                if (guest.isSpecial && (matchedBev != null || entry.bevPlan != null))
                {
                    specialNeedingBevCount++;
                    if (matchedBev == null && entry.bevPlan != null)
                    {
                        specialUnfetchedBevCount++;
                    }
                }
            }
            matchedTrayBevByDesk[guest.deskCode] = matchedBev;
        }

        bool isThrowDeliverActive = snapshot.songBuff.isThrowDeliver;
        bool hasAnyServableTrayItem = trayMatchedFoodCount > 0 || usedTrayBevIndices.Count > 0;
        if (isThrowDeliverActive || !hasAnyServableTrayItem)
        {
            isDirectServeRunActive = false;
        }
        bool isDirectServeRun = isDirectServeRunActive && !isThrowDeliverActive && hasAnyServableTrayItem;

        bool allowSpecialCookerForNormal = guestPlans.Count >= 4;
        // 미착수 음식 주문이 3개 이상 밀려 있으면 일반 손님 음료 3개+ 서빙 로직을 취소하고 조리를 우선한다.
        bool allowNormalBeverageServe = isThrowDeliverActive &&
                                        pendingBeverageCount >= 3 &&
                                        unstartedFoodOrderCount < 3;
        bool shouldBatchExtractBeforeServe = !isDirectServeRun &&
                                             !snapshot.tray.isTrayFull &&
                                             finishedExtractableCount >= 1 &&
                                             (finishedExtractableCount + trayMatchedFoodCount) >= 2;
        bool shouldBatchFetchSpecialBeverages = !isDirectServeRun &&
                                                !snapshot.tray.isTrayFull &&
                                                specialNeedingBevCount >= 2 &&
                                                specialUnfetchedBevCount >= 1;

        return new DecisionContext
        {
            isThrowDeliverActive = isThrowDeliverActive,
            isDirectServeRun = isDirectServeRun,
            allowSpecialCookerForNormal = allowSpecialCookerForNormal,
            allowNormalBeverageServe = allowNormalBeverageServe,
            shouldBatchExtractBeforeServe = shouldBatchExtractBeforeServe,
            shouldBatchFetchSpecialBeverages = shouldBatchFetchSpecialBeverages,
            justExtractedIdleCooker = findJustExtractedIdleCooker(snapshot.cookers),
            matchedTrayFoodByDesk = matchedTrayFoodByDesk,
            matchedTrayBevByDesk = matchedTrayBevByDesk,
            matchedFinishedCookerByDesk = matchedFinishedCookerByDesk,
            usedTrayBevIndices = usedTrayBevIndices
        };
    }

    // 방금 완성 음식을 수거한 기구가 현재 유휴(Idle) 상태라면 해당 기구 스냅샷을 반환한다.
    private static CookerSnapshot? findJustExtractedIdleCooker(List<CookerSnapshot> cookers)
    {
        if (lastExtractedCookerIndex < 0)
        {
            return null;
        }

        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.gridIndex == lastExtractedCookerIndex &&
                !cooker.isEmptyDesk &&
                string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                return cooker;
            }
        }

        return null;
    }

    // 개별 손님(특수/일반)의 현재 주문에 맞춰 즉시 실행 행동과 조건 대기열(waitingQueue)을 분리 생성한다.
    private static void planActionsForGuest(
        NightStateSnapshot snapshot,
        DecisionContext context,
        GuestSnapshot guest,
        double baseScore,
        FoodPlanCandidate? foodPlan,
        BeverageSnapshot? bevPlan,
        bool isFixedBev,
        BusyLevel busyLevel,
        string busyText,
        List<PlannedAction> candidates,
        List<WaitingAction> waitingQueue)
    {
        OrderSnapshot order = guest.currentOrder!;
        string tierLabel = buildGuestTierLabel(guest);

        // 동료(웨이트리스·바메이드·요리사)가 이미 처리 중인 작업은 중복을 피하고, 일반 손님 인내심이 25% 미만일 때만 백업 조리를 허용한다.
        bool foodHandledByWaitress = order.isFoodOccupiedByPartnerWaitress;
        bool bevHandledByBarmaid = order.isBeverageOccupiedByPartnerBarmaid;
        bool isUrgentPatience = guest.maxPatient > 0 && guest.currentPatient >= 0 &&
                                ((double)guest.currentPatient / guest.maxPatient) < 0.25;
        bool skipNormalFoodCook = !guest.isSpecial &&
                                  (order.isFoodOccupiedByPartnerCook || foodHandledByWaitress) &&
                                  !isUrgentPatience;

        // A. 트레이에 이미 조건에 맞는 음식이나 음료가 있으면 서빙한다.
        // 일반 손님은 던지기 버프 활성 시, 직접 서빙 외출 중, 또는 12시 마감 후 음식이 이미 나온 손님의 음료일 때 서빙을 허용한다.
        context.matchedTrayFoodByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedTrayFood);
        context.matchedTrayBevByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedTrayBev);
        bool isClosingServedFoodBeverageGuest = snapshot.isIzakayaClosing &&
                                                !order.needsFood &&
                                                order.needsBeverage;

        bool canServeMatchedTray = (context.isThrowDeliverActive ||
                                    guest.isSpecial ||
                                    context.isDirectServeRun ||
                                    (isClosingServedFoodBeverageGuest && matchedTrayBev != null)) &&
                                   (matchedTrayFood != null || matchedTrayBev != null);
        if (canServeMatchedTray)
        {
            List<string> deliverParts = new();
            if (matchedTrayFood != null)
            {
                deliverParts.Add($"음식:{matchedTrayFood.name}");
            }
            if (matchedTrayBev != null)
            {
                deliverParts.Add($"음료:{matchedTrayBev.name}");
            }

            double serveScore = context.isDirectServeRun
                ? 8900.0 + baseScore * 0.1
                : baseScore + 800.0;
            string serveReason = context.isThrowDeliverActive
                ? "던지기 버프 활성 — 트레이 보유 즉시 서빙"
                : (context.isDirectServeRun
                    ? "직접 서빙 외출 중 — 트레이 보유 음식 전부 서빙 후 복귀"
                    : (isClosingServedFoodBeverageGuest && !guest.isSpecial
                        ? "12시 마감 — 음식 서빙 완료 손님 음료 서빙"
                        : "희귀 손님 트레이 보유 직접 서빙(패싱 방지)"));

            candidates.Add(new PlannedAction
            {
                priorityScore = serveScore,
                actionKind = ActionKind.ServeOrder,
                title = $"[{tierLabel}] #{guest.deskCode} {guest.guestName} 서빙 ({string.Join(" + ", deliverParts)})",
                reason = buildGuestReason(guest, serveReason),
                targetDeskCode = guest.deskCode,
                targetGuestName = guest.guestName,
                recipeId = matchedTrayFood?.id ?? -1,
                recipeName = matchedTrayFood?.name ?? string.Empty,
                beverageId = matchedTrayBev?.id ?? -1,
                beverageName = matchedTrayBev?.name ?? string.Empty,
                busyLevelText = busyText
            });
        }
        else if (matchedTrayFood != null || matchedTrayBev != null)
        {
            waitingQueue.Add(new WaitingAction
            {
                waitingReason = WaitingReason.WaitingThrowBuff,
                priorityScore = baseScore + 200.0,
                targetDeskCode = guest.deskCode,
                title = $"[{tierLabel}] #{guest.deskCode} {guest.guestName} 던지기 버프 대기",
                detail = "트레이 보유 중 — 던지기 버프 OFF 대기"
            });
        }

        // B. 조리 기구에서 이미 완성(Finished)된 요리가 있고 트레이에 빈칸이 있으면 수거 (2개 이상 완성 시 전부 회수 후 일괄 서빙)
        context.matchedFinishedCookerByDesk.TryGetValue(guest.deskCode, out CookerSnapshot? finishedCooker);
        if (finishedCooker != null)
        {
            double extractScore = context.shouldBatchExtractBeforeServe
                ? 6800.0 + baseScore * 0.1
                : baseScore + 600.0;
            string extractDetail = context.shouldBatchExtractBeforeServe
                ? "완성 음식 2개+ 일괄 회수 후 서빙"
                : "조리 완료물 수거";

            candidates.Add(new PlannedAction
            {
                priorityScore = extractScore,
                actionKind = ActionKind.ExtractCookedFood,
                title = $"[{tierLabel}] #{guest.deskCode}용 '{finishedCooker.resultName}' 수거 ([{finishedCooker.gridIndex}]{finishedCooker.cookerName})",
                reason = buildGuestReason(guest, extractDetail),
                targetDeskCode = guest.deskCode,
                targetGuestName = guest.guestName,
                targetCookerIndex = finishedCooker.gridIndex,
                targetCookerName = finishedCooker.cookerName,
                recipeName = finishedCooker.resultName,
                busyLevelText = busyText
            });
        }
        else if (order.needsFood && !foodHandledByWaitress && matchedTrayFood == null && snapshot.tray.isTrayFull)
        {
            CookerSnapshot? blockedFinished = findMatchingFinishedCooker(snapshot.cookers, guest, foodPlan, new HashSet<int>());
            if (blockedFinished != null)
            {
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingTraySpace,
                    priorityScore = baseScore + 650.0,
                    targetDeskCode = guest.deskCode,
                    targetCookerIndex = blockedFinished.gridIndex,
                    title = $"[{tierLabel}] #{guest.deskCode} '{blockedFinished.resultName}' 수거 대기",
                    detail = "트레이 가득 참 — 서빙/폐기 후 즉시 수거"
                });
            }
        }

        // C. 음료 확보: 희귀 손님은 항상 허용, 일반 손님은 (1) 던지기 버프+음료 3개+ 밀림 또는 (2) 12시 마감 후 음식이 이미 나온 손님일 때 허용
        bool canFetchBeverage = guest.isSpecial || context.allowNormalBeverageServe || isClosingServedFoodBeverageGuest;
        if (order.needsBeverage && !bevHandledByBarmaid && matchedTrayBev == null && bevPlan != null &&
            !snapshot.tray.isTrayFull && canFetchBeverage)
        {
            bool isSpecialBatchFetch = guest.isSpecial && context.shouldBatchFetchSpecialBeverages;
            double fetchScore = isSpecialBatchFetch
                ? 6600.0 + baseScore * 0.1
                : baseScore + 450.0;
            string bevReason = guest.isSpecial
                ? (isSpecialBatchFetch
                    ? "희귀 손님 2명+ 음료 일괄 확보 후 동시 투척"
                    : (isFixedBev ? "[고정공략] 공략표 우선 음료" : "[동적계산] 특수 손님 음료 태그 최적화"))
                : (isClosingServedFoodBeverageGuest
                    ? "12시 마감 — 음식 서빙 완료 손님 음료 확보"
                    : "음료 3개+ 밀림 & 던지기 버프 — 일반 손님 음료 확보");

            candidates.Add(new PlannedAction
            {
                priorityScore = fetchScore,
                actionKind = ActionKind.FetchBeverage,
                title = $"[{tierLabel}] #{guest.deskCode} {guest.guestName} 음료 확보 ({bevPlan.name})",
                reason = buildGuestReason(guest, bevReason),
                targetDeskCode = guest.deskCode,
                targetGuestName = guest.guestName,
                beverageId = bevPlan.id,
                beverageName = bevPlan.name,
                estimatedPrice = bevPlan.price,
                busyLevelText = busyText
            });
        }
        else if (order.needsBeverage && matchedTrayBev == null)
        {
            if (bevHandledByBarmaid)
            {
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingPartner,
                    priorityScore = baseScore + 100.0,
                    targetDeskCode = guest.deskCode,
                    title = $"[{tierLabel}] #{guest.deskCode} 음료 동료 처리 대기",
                    detail = "바메이드 서빙 진행 중"
                });
            }
            else if (snapshot.tray.isTrayFull && bevPlan != null && canFetchBeverage)
            {
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingTraySpace,
                    priorityScore = baseScore + 450.0,
                    targetDeskCode = guest.deskCode,
                    title = $"[{tierLabel}] #{guest.deskCode} 음료({bevPlan.name}) 확보 대기",
                    detail = "트레이 가득 참 — 트레이 비움 대기"
                });
            }
        }

        // D. 음식이 필요하고 동료·트레이·예약기구·미예약 중복조리 상태가 아니라면 유휴 기구에 병렬 조리 시작
        // (방금 수거해 비운 기구가 필요한 요리라면 최우선으로 바로 조리 시작, 주문 4개+ 시 일반 손님도 특수 기구 보조 사용)
        bool hasReservedCookerForGuest = hasActiveReservedCookerForDesk(snapshot.cookers, guest.deskCode);
        if (order.needsFood && !skipNormalFoodCook && matchedTrayFood == null && foodPlan != null &&
            !hasReservedCookerForGuest)
        {
            FoodPlanCandidate? activeFoodPlan = foodPlan;
            bool isImmediateReCook = false;
            CookerSnapshot? idleCooker = null;

            bool blockedByUnreservedDuplicate = isUnreservedFoodAlreadyInCookers(snapshot.cookers, activeFoodPlan.recipe.foodName);
            if (!blockedByUnreservedDuplicate)
            {
                idleCooker = resolveIdleCookerForPlan(
                    snapshot.cookers,
                    context,
                    activeFoodPlan,
                    guest.isSpecial,
                    out isImmediateReCook);
            }

            // 희귀 손님의 1순위 요리(고정공략 등)가 기구 점유·중복으로 막혔을 때, 현재 Idle 기구로 즉시 조리 가능한 동적 요리로 폴백해 패싱을 방지한다.
            if (idleCooker == null && guest.isSpecial)
            {
                rejectedFoodsByDesk.TryGetValue(guest.deskCode, out HashSet<string>? rejectedFoods);
                HashSet<string> fallbackExcluded = rejectedFoods != null
                    ? new HashSet<string>(rejectedFoods, StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                fallbackExcluded.Add(activeFoodPlan.recipe.foodName);

                FoodPlanCandidate? fallbackPlan = RecipeAndBeverageOptimizer.selectBestFoodPlanForSpecial(
                    snapshot,
                    guest,
                    busyLevel,
                    bevPlan != null ? bevPlan.price : 0,
                    fallbackExcluded);
                if (fallbackPlan != null && !isUnreservedFoodAlreadyInCookers(snapshot.cookers, fallbackPlan.recipe.foodName))
                {
                    CookerSnapshot? fallbackCooker = resolveIdleCookerForPlan(
                        snapshot.cookers,
                        context,
                        fallbackPlan,
                        forSpecialGuest: true,
                        out isImmediateReCook);
                    if (fallbackCooker != null)
                    {
                        fallbackPlan.reason = $"[유휴기구폴백] {fallbackPlan.reason}";
                        activeFoodPlan = fallbackPlan;
                        idleCooker = fallbackCooker;
                    }
                }
            }

            if (idleCooker != null)
            {
                List<int> extraIds = new();
                List<string> extraNames = new();
                foreach (StockItemSnapshot ex in activeFoodPlan.extraIngredients)
                {
                    extraIds.Add(ex.id);
                    extraNames.Add(ex.name);
                }

                string extraText = extraNames.Count > 0 ? $" + [{string.Join(", ", extraNames)}]" : string.Empty;
                float estSeconds = activeFoodPlan.estimatedCookSeconds * Math.Max(0.1f, idleCooker.cookTimeMultiplier);
                double cookScore = isImmediateReCook
                    ? 7500.0 + baseScore * 0.1
                    : baseScore + 400.0;
                string cookDetail = isImmediateReCook
                    ? $"수거 직후 기구 즉시 조리 | {activeFoodPlan.reason}, 기구={toCookerRoleLabel(idleCooker.assignedRole)}"
                    : $"{activeFoodPlan.reason}, 기구={toCookerRoleLabel(idleCooker.assignedRole)}";

                candidates.Add(new PlannedAction
                {
                    priorityScore = cookScore,
                    actionKind = ActionKind.CookOrder,
                    title = $"[{tierLabel}] #{guest.deskCode} ← {activeFoodPlan.recipe.foodName}{extraText} ([{idleCooker.gridIndex}]{idleCooker.cookerName})",
                    reason = buildGuestReason(guest, cookDetail),
                    targetDeskCode = guest.deskCode,
                    targetGuestName = guest.guestName,
                    targetCookerIndex = idleCooker.gridIndex,
                    targetCookerName = idleCooker.cookerName,
                    recipeId = activeFoodPlan.recipe.id,
                    recipeName = activeFoodPlan.recipe.foodName,
                    baseIngredientIds = new List<int>(activeFoodPlan.recipe.ingredientIds),
                    extraIngredientIds = extraIds,
                    extraIngredientNames = extraNames,
                    estimatedPrice = activeFoodPlan.estimatedPrice,
                    estimatedCookSeconds = estSeconds,
                    expectedTagMatches = activeFoodPlan.matchedLikeTagCount,
                    busyLevelText = busyText
                });
            }
            else if (blockedByUnreservedDuplicate)
            {
                CookerSnapshot? dupCooker = findActiveCookerByFoodName(snapshot.cookers, activeFoodPlan.recipe.foodName);
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingCookingFinish,
                    priorityScore = baseScore + 350.0,
                    targetDeskCode = guest.deskCode,
                    targetCookerIndex = dupCooker?.gridIndex ?? -1,
                    title = $"[{tierLabel}] #{guest.deskCode} '{activeFoodPlan.recipe.foodName}' 조리 완료 대기",
                    detail = dupCooker != null
                        ? $"[{dupCooker.gridIndex}]{dupCooker.cookerName} 진행 {dupCooker.cookingProgress:P0}"
                        : "동일 요리 조리 중",
                    progress = dupCooker?.cookingProgress ?? -1f
                });
            }
            else
            {
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingIdleCooker,
                    priorityScore = baseScore + 300.0,
                    targetDeskCode = guest.deskCode,
                    title = $"[{tierLabel}] #{guest.deskCode} '{activeFoodPlan.recipe.foodName}' 빈 기구 대기",
                    detail = $"필요 기구({activeFoodPlan.recipe.cookerTypeName}) 모두 조리 중"
                });
            }
        }
        else if (order.needsFood && matchedTrayFood == null)
        {
            if (hasReservedCookerForGuest)
            {
                CookerSnapshot? reservedCooker = findReservedCookerForDesk(snapshot.cookers, guest.deskCode);
                if (reservedCooker != null && !string.Equals(reservedCooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase))
                {
                    waitingQueue.Add(new WaitingAction
                    {
                        waitingReason = WaitingReason.WaitingCookingFinish,
                        priorityScore = baseScore + 380.0,
                        targetDeskCode = guest.deskCode,
                        targetCookerIndex = reservedCooker.gridIndex,
                        title = $"[{tierLabel}] #{guest.deskCode} '{reservedCooker.chosenRecipeName}' 조리 중",
                        detail = $"[{reservedCooker.gridIndex}]{reservedCooker.cookerName} 진행 {reservedCooker.cookingProgress:P0}",
                        progress = reservedCooker.cookingProgress
                    });
                }
            }
            else if (skipNormalFoodCook)
            {
                waitingQueue.Add(new WaitingAction
                {
                    waitingReason = WaitingReason.WaitingPartner,
                    priorityScore = baseScore + 80.0,
                    targetDeskCode = guest.deskCode,
                    title = $"[{tierLabel}] #{guest.deskCode} 음식 동료 처리 대기",
                    detail = "동료 요리사/웨이트리스 담당 중"
                });
            }
        }
    }

    // 대기열에 기다려야 하는 작업이 있을 때 유휴 시간을 낭비하지 않고 병렬로 쳐낼 수 있는 보조 작업을 즉시 실행 큐에 보충한다.
    private static void planWorkWhileWaiting(
        NightStateSnapshot snapshot,
        DecisionContext context,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans,
        string busyText,
        List<PlannedAction> candidates,
        List<WaitingAction> waitingQueue)
    {
        if (waitingQueue.Count == 0)
        {
            return;
        }

        bool hasTraySpaceWait = false;
        bool hasCookingOrCookerWait = false;
        bool hasIdleCookerWait = false;
        foreach (WaitingAction w in waitingQueue)
        {
            if (w.waitingReason == WaitingReason.WaitingTraySpace)
            {
                hasTraySpaceWait = true;
            }
            if (w.waitingReason == WaitingReason.WaitingCookingFinish ||
                w.waitingReason == WaitingReason.WaitingIdleCooker ||
                w.waitingReason == WaitingReason.WaitingFeverAutoTrigger)
            {
                hasCookingOrCookerWait = true;
            }
            if (w.waitingReason == WaitingReason.WaitingIdleCooker)
            {
                hasIdleCookerWait = true;
            }
        }

        // 1. 트레이 만석으로 수거/음료 확보가 대기 중인데 던지기 OFF로 서빙 후보가 막혔다면 일반 손님 트레이 음식도 직접 서빙해 즉시 비운다.
        if (hasTraySpaceWait && !context.isThrowDeliverActive)
        {
            foreach (var entry in guestPlans)
            {
                GuestSnapshot guest = entry.guest;
                if (guest.isSpecial)
                {
                    continue;
                }

                context.matchedTrayFoodByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? trayFood);
                context.matchedTrayBevByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? trayBev);
                if (trayFood == null && trayBev == null)
                {
                    continue;
                }

                List<string> deliverParts = new();
                if (trayFood != null) deliverParts.Add($"음식:{trayFood.name}");
                if (trayBev != null) deliverParts.Add($"음료:{trayBev.name}");

                candidates.Add(new PlannedAction
                {
                    priorityScore = entry.baseScore + 750.0,
                    actionKind = ActionKind.ServeOrder,
                    title = $"[일반] #{guest.deskCode} {guest.guestName} 직접 서빙 ({string.Join(" + ", deliverParts)})",
                    reason = buildGuestReason(guest, "대기열 트레이 만석 해소 — 직접 서빙으로 공간 확보"),
                    targetDeskCode = guest.deskCode,
                    targetGuestName = guest.guestName,
                    recipeId = trayFood?.id ?? -1,
                    recipeName = trayFood?.name ?? string.Empty,
                    beverageId = trayBev?.id ?? -1,
                    beverageName = trayBev?.name ?? string.Empty,
                    busyLevelText = busyText
                });
            }
        }

        // 2. 일반 기구 점유로 대기 중인 일반 손님이 있고 특수 손님이 해당 기구 타입을 당장 쓰지 않으면 빈 특수 기구로 즉시 병렬 조리한다.
        if (hasIdleCookerWait && !context.allowSpecialCookerForNormal)
        {
            HashSet<string> specialNeededCookerTypes = new(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in guestPlans)
            {
                if (entry.guest.isSpecial && entry.guest.currentOrder != null &&
                    entry.guest.currentOrder.needsFood && entry.foodPlan != null &&
                    !hasActiveReservedCookerForDesk(snapshot.cookers, entry.guest.deskCode))
                {
                    specialNeededCookerTypes.Add(entry.foodPlan.recipe.cookerTypeName);
                }
            }

            foreach (var entry in guestPlans)
            {
                GuestSnapshot guest = entry.guest;
                OrderSnapshot? order = guest.currentOrder;
                if (guest.isSpecial || order == null || !order.needsFood || entry.foodPlan == null)
                {
                    continue;
                }

                if (specialNeededCookerTypes.Contains(entry.foodPlan.recipe.cookerTypeName))
                {
                    continue;
                }

                context.matchedTrayFoodByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedTrayFood);
                if (matchedTrayFood != null ||
                    hasActiveReservedCookerForDesk(snapshot.cookers, guest.deskCode) ||
                    isUnreservedFoodAlreadyInCookers(snapshot.cookers, entry.foodPlan.recipe.foodName))
                {
                    continue;
                }

                CookerSnapshot? fallbackSpecialCooker = CookerRoleAllocator.findIdleCooker(
                    snapshot.cookers,
                    entry.foodPlan.recipe.cookerTypeName,
                    forSpecialGuest: false,
                    forFeverBoost: false,
                    allowSpecialCookerForNormal: true);
                if (fallbackSpecialCooker == null)
                {
                    continue;
                }

                List<int> extraIds = new();
                List<string> extraNames = new();
                foreach (StockItemSnapshot ex in entry.foodPlan.extraIngredients)
                {
                    extraIds.Add(ex.id);
                    extraNames.Add(ex.name);
                }
                string extraText = extraNames.Count > 0 ? $" + [{string.Join(", ", extraNames)}]" : string.Empty;
                float estSeconds = entry.foodPlan.estimatedCookSeconds * Math.Max(0.1f, fallbackSpecialCooker.cookTimeMultiplier);

                candidates.Add(new PlannedAction
                {
                    priorityScore = entry.baseScore + 380.0,
                    actionKind = ActionKind.CookOrder,
                    title = $"[일반] #{guest.deskCode} ← {entry.foodPlan.recipe.foodName}{extraText} ([{fallbackSpecialCooker.gridIndex}]{fallbackSpecialCooker.cookerName})",
                    reason = buildGuestReason(guest, $"대기열 병렬 가속 — 유휴 특수기구 보조 투입, 기구={toCookerRoleLabel(fallbackSpecialCooker.assignedRole)}"),
                    targetDeskCode = guest.deskCode,
                    targetGuestName = guest.guestName,
                    targetCookerIndex = fallbackSpecialCooker.gridIndex,
                    targetCookerName = fallbackSpecialCooker.cookerName,
                    recipeId = entry.foodPlan.recipe.id,
                    recipeName = entry.foodPlan.recipe.foodName,
                    baseIngredientIds = new List<int>(entry.foodPlan.recipe.ingredientIds),
                    extraIngredientIds = extraIds,
                    extraIngredientNames = extraNames,
                    estimatedPrice = entry.foodPlan.estimatedPrice,
                    estimatedCookSeconds = estSeconds,
                    expectedTagMatches = entry.foodPlan.matchedLikeTagCount,
                    busyLevelText = busyText
                });
            }
        }

        // 3. 조리·기구·피버 발동 대기 중이고 트레이에 수거용 여유(최소 1칸)가 있으면 일반 손님 음료를 선행 확보해 틈새 시간을 활용한다.
        int trayReserveLimit = Math.Max(1, snapshot.tray.trayMaxNum - 1);
        if (hasCookingOrCookerWait && !context.allowNormalBeverageServe &&
            !snapshot.tray.isTrayFull && snapshot.tray.items.Count < trayReserveLimit)
        {
            foreach (var entry in guestPlans)
            {
                GuestSnapshot guest = entry.guest;
                OrderSnapshot? order = guest.currentOrder;
                if (guest.isSpecial || order == null || !order.needsBeverage ||
                    order.isBeverageOccupiedByPartnerBarmaid || entry.bevPlan == null)
                {
                    continue;
                }

                context.matchedTrayBevByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedBev);
                if (matchedBev != null)
                {
                    continue;
                }

                candidates.Add(new PlannedAction
                {
                    priorityScore = entry.baseScore + 320.0,
                    actionKind = ActionKind.FetchBeverage,
                    title = $"[일반] #{guest.deskCode} {guest.guestName} 음료 선행 확보 ({entry.bevPlan.name})",
                    reason = buildGuestReason(guest, "조리 대기 틈새 작업 — 일반 손님 음료 미리 확보"),
                    targetDeskCode = guest.deskCode,
                    targetGuestName = guest.guestName,
                    beverageId = entry.bevPlan.id,
                    beverageName = entry.bevPlan.name,
                    estimatedPrice = entry.bevPlan.price,
                    busyLevelText = busyText
                });
            }
        }
    }

    // 대기열에서 중복 항목을 제거하고 우선순위 내림차순으로 정렬한다.
    private static void deduplicateAndSortWaitingActions(List<WaitingAction> raw)
    {
        if (raw.Count <= 1)
        {
            return;
        }

        raw.Sort((a, b) => b.priorityScore.CompareTo(a.priorityScore));
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<WaitingAction> unique = new(raw.Count);
        foreach (WaitingAction item in raw)
        {
            string key = $"{item.waitingReason}:{item.targetDeskCode}:{item.targetCookerIndex}:{item.title}";
            if (seen.Add(key))
            {
                unique.Add(item);
            }
        }

        raw.Clear();
        raw.AddRange(unique);
    }

    // 특정 좌석에 예약되어 현재 동작 중인 조리 기구 스냅샷을 찾아 반환한다.
    private static CookerSnapshot? findReservedCookerForDesk(List<CookerSnapshot> cookers, int deskCode)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk || string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (cookerDeskReservations.TryGetValue(cooker.gridIndex, out int reservedDesk) && reservedDesk == deskCode)
            {
                return cooker;
            }
        }

        return null;
    }

    // 특정 요리명을 현재 조리 중이거나 완성 대기 중인 기구 스냅샷을 찾아 반환한다.
    private static CookerSnapshot? findActiveCookerByFoodName(List<CookerSnapshot> cookers, string foodName)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk || string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(cooker.chosenRecipeName, foodName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cooker.resultName, foodName, StringComparison.OrdinalIgnoreCase))
            {
                return cooker;
            }
        }

        return null;
    }

    // 주어진 요리 계획에 대해 방금 수거한 기구 우선 → 일반 유휴 기구 순으로 사용 가능한 기구를 탐색한다.
    private static CookerSnapshot? resolveIdleCookerForPlan(
        List<CookerSnapshot> cookers,
        DecisionContext context,
        FoodPlanCandidate foodPlan,
        bool forSpecialGuest,
        out bool isImmediateReCook)
    {
        if (context.justExtractedIdleCooker != null &&
            CookerRoleAllocator.canUseCookerForGuest(
                context.justExtractedIdleCooker,
                foodPlan.recipe.cookerTypeName,
                forSpecialGuest: forSpecialGuest,
                allowSpecialCookerForNormal: context.allowSpecialCookerForNormal))
        {
            isImmediateReCook = true;
            return context.justExtractedIdleCooker;
        }

        isImmediateReCook = false;
        return CookerRoleAllocator.findIdleCooker(
            cookers,
            foodPlan.recipe.cookerTypeName,
            forSpecialGuest: forSpecialGuest,
            forFeverBoost: false,
            allowSpecialCookerForNormal: context.allowSpecialCookerForNormal);
    }

    // 주문이 남아있는 희귀 손님이 최종 행동 후보에서 빠졌을 때 정확한 원인을 진단 문자열로 기록한다.
    private static void recordSkippedSpecialGuestDiagnostics(
        NightStateSnapshot snapshot,
        DecisionContext context,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans,
        List<PlannedAction> candidates)
    {
        foreach (var entry in guestPlans)
        {
            GuestSnapshot guest = entry.guest;
            OrderSnapshot? order = guest.currentOrder;
            if (!guest.isSpecial || order == null || order.isFullfilled)
            {
                continue;
            }

            if (!order.needsFood && !order.needsBeverage)
            {
                continue;
            }

            bool hasCandidateForDesk = false;
            foreach (PlannedAction action in candidates)
            {
                if (action.targetDeskCode == guest.deskCode)
                {
                    hasCandidateForDesk = true;
                    break;
                }
            }

            if (hasCandidateForDesk)
            {
                continue;
            }

            // 이미 해당 좌석용 기구가 정상적으로 조리 중이면 패싱이 아니라 정상 대기 상태다.
            if (order.needsFood && !order.needsBeverage && hasActiveReservedCookerForDesk(snapshot.cookers, guest.deskCode))
            {
                continue;
            }

            List<string> reasons = new();
            if (order.needsFood)
            {
                context.matchedTrayFoodByDesk.TryGetValue(guest.deskCode, out FoodItemSnapshot? matchedFood);
                if (entry.foodPlan == null)
                {
                    reasons.Add($"foodPlan=null(요구='{order.requestFoodText}'/{order.requestFoodIdOrTag})");
                }
                else
                {
                    if (isUnreservedFoodAlreadyInCookers(snapshot.cookers, entry.foodPlan.recipe.foodName))
                    {
                        reasons.Add($"미예약중복조리('{entry.foodPlan.recipe.foodName}')");
                    }

                    CookerSnapshot? idle = CookerRoleAllocator.findIdleCooker(
                        snapshot.cookers,
                        entry.foodPlan.recipe.cookerTypeName,
                        forSpecialGuest: true,
                        forFeverBoost: false);
                    if (idle == null)
                    {
                        reasons.Add($"유휴기구없음(요리='{entry.foodPlan.recipe.foodName}', 기구='{entry.foodPlan.recipe.cookerTypeName}')");
                    }
                }

                if (matchedFood != null)
                {
                    reasons.Add($"트레이매칭('{matchedFood.name}', 던지기={context.isThrowDeliverActive})");
                }
                if (order.isFoodOccupiedByPartnerWaitress)
                {
                    reasons.Add("웨이트리스점유");
                }
            }

            if (order.needsBeverage)
            {
                if (entry.bevPlan == null)
                {
                    reasons.Add($"bevPlan=null(요구='{order.requestBeverageText}'/{order.requestBeverageIdOrTag})");
                }
                if (snapshot.tray.isTrayFull)
                {
                    reasons.Add("트레이가득참");
                }
                if (order.isBeverageOccupiedByPartnerBarmaid)
                {
                    reasons.Add("바메이드점유");
                }
            }

            string reasonText = reasons.Count > 0 ? string.Join(", ", reasons) : "원인미상";
            lastSkippedSpecialDiagnostics.Add($"좌석 #{guest.deskCode} {guest.guestName}: {reasonText}");
        }
    }

    // 피버 활성 이후에도 기구나 트레이에 남은 불필요 완성 음식(미역 된장국, 주인 없는 완성물 등)을 수거·폐기해 기구·트레이 교착을 방지한다.
    private static void planLeftoverCleanup(
        NightStateSnapshot snapshot,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans,
        string busyText,
        List<PlannedAction> candidates)
    {
        foreach (FoodItemSnapshot trayItem in snapshot.tray.items)
        {
            if (string.Equals(trayItem.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (isItemNeededByAnyGuest(trayItem, guestPlans))
            {
                continue;
            }

            bool isFeverLeftover = isFeverCleanupFoodName(snapshot, trayItem.name);
            double discardScore = snapshot.tray.isTrayFull
                ? 8800.0
                : (isFeverLeftover ? 6500.0 : 100.0);

            candidates.Add(new PlannedAction
            {
                priorityScore = discardScore,
                actionKind = ActionKind.FeverDiscardFood,
                title = isFeverLeftover
                    ? $"[잔여정리] '{trayItem.name}' 폐기"
                    : (snapshot.tray.isTrayFull ? $"[트레이비우기] '{trayItem.name}' 폐기" : $"[잔여정리] 주인없는 '{trayItem.name}' 폐기"),
                reason = isFeverLeftover
                    ? "피버 점화 후 남은 미역 된장국 등 잔여 음식 폐기"
                    : (snapshot.tray.isTrayFull
                        ? "트레이 가득 참 — 불필요 음식 폐기로 수거·음료 확보 공간 마련"
                        : "대기 손님 주문과 무관한 잔여 음식 폐기로 트레이 공간 확보"),
                recipeId = trayItem.id,
                recipeName = trayItem.name,
                busyLevelText = busyText
            });
            break;
        }

        if (!snapshot.tray.isTrayFull)
        {
            foreach (CookerSnapshot cooker in snapshot.cookers)
            {
                if (cooker.isEmptyDesk ||
                    !string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (isFinishedCookerNeededByAnyGuest(cooker, guestPlans))
                {
                    continue;
                }

                bool isFeverLeftover = isFeverCleanupFoodName(snapshot, cooker.resultName);
                candidates.Add(new PlannedAction
                {
                    priorityScore = cooker.assignedRole == CookerRole.SpecialOnly ? 6450.0 : 6400.0,
                    actionKind = ActionKind.ExtractCookedFood,
                    title = $"[잔여정리] [{cooker.gridIndex}]{cooker.cookerName} '{cooker.resultName}' 수거",
                    reason = isFeverLeftover
                        ? "피버 점화 후 기구에 남은 미역 된장국 수거 후 폐기 예정"
                        : "주인 없는 완성 음식 수거로 조리 기구 교착 해소",
                    targetCookerIndex = cooker.gridIndex,
                    targetCookerName = cooker.cookerName,
                    recipeName = cooker.resultName,
                    busyLevelText = busyText
                });
                break;
            }
        }
    }

    // 플레이어 트레이(핸드)를 검사해 현재 어떤 손님에게도 매칭되지 않은 수요 없는 음료를 음료 냉장고에 반납하도록 계획한다.
    private static void planUnusedBeverageReturn(
        NightStateSnapshot snapshot,
        DecisionContext context,
        string busyText,
        List<PlannedAction> candidates)
    {
        if (snapshot.tray.items.Count == 0)
        {
            return;
        }

        double returnScore = snapshot.tray.isTrayFull ? 8750.0 : 120.0;

        for (int i = 0; i < snapshot.tray.items.Count; i++)
        {
            FoodItemSnapshot item = snapshot.tray.items[i];
            if (!string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (context.usedTrayBevIndices.Contains(i))
            {
                continue;
            }

            candidates.Add(new PlannedAction
            {
                priorityScore = returnScore,
                actionKind = ActionKind.ReturnBeverage,
                title = snapshot.tray.isTrayFull
                    ? $"[트레이비우기] 음료 '{item.name}' 냉장고 반납"
                    : $"[음료반납] 수요 없는 '{item.name}' 냉장고 반납",
                reason = snapshot.tray.isTrayFull
                    ? "트레이 가득 참 — 수요 없는 음료 냉장고 반납으로 공간 확보"
                    : "현재 대기 손님 주문과 무관한 트레이 음료 냉장고 반납",
                beverageId = item.id,
                beverageName = item.name,
                busyLevelText = busyText
            });
        }
    }

    // 음식명이 버프 점화용 확정 레시피(미역 된장국) 또는 현재 세션의 피버 전용 음식인지 판별한다.
    private static bool isFeverCleanupFoodName(NightStateSnapshot snapshot, string? foodName)
    {
        if (isPreferredFeverFoodName(foodName))
        {
            return true;
        }

        if (snapshot.preferredFeverRecipe != null &&
            !string.IsNullOrWhiteSpace(foodName) &&
            string.Equals(foodName.Trim(), snapshot.preferredFeverRecipe.foodName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    // 공백을 무시해 음식명이 '미역 된장국'인지 판별한다.
    private static bool isPreferredFeverFoodName(string? foodName)
    {
        if (string.IsNullOrWhiteSpace(foodName))
        {
            return false;
        }

        return string.Equals(foodName.Replace(" ", string.Empty), "미역된장국", StringComparison.OrdinalIgnoreCase);
    }

    // 트레이의 완성 음식이 어떤 대기 손님의 주문(또는 예약)과 일치하는지 확인한다.
    private static bool isItemNeededByAnyGuest(
        FoodItemSnapshot item,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans)
    {
        foreach (var entry in guestPlans)
        {
            OrderSnapshot? order = entry.guest.currentOrder;
            if (order == null || !order.needsFood)
            {
                continue;
            }

            if (trayFoodDeskReservations.TryGetValue(entry.guest.deskCode, out string? reservedName) &&
                string.Equals(item.name, reservedName, StringComparison.OrdinalIgnoreCase) &&
                doesFoodMatchGuestOrder(item, entry.guest))
            {
                return true;
            }

            if (doesFoodMatchGuestOrder(item, entry.guest))
            {
                return true;
            }
        }

        return false;
    }

    // 기구에서 조리 완료된 음식이 어떤 대기 손님의 예약 또는 주문과 일치하는지 확인한다.
    private static bool isFinishedCookerNeededByAnyGuest(
        CookerSnapshot cooker,
        List<(GuestSnapshot guest, double baseScore, FoodPlanCandidate? foodPlan, BeverageSnapshot? bevPlan, bool isFixedBev)> guestPlans)
    {
        if (cookerDeskReservations.TryGetValue(cooker.gridIndex, out int reservedDesk))
        {
            foreach (var entry in guestPlans)
            {
                if (entry.guest.deskCode == reservedDesk &&
                    entry.guest.currentOrder != null &&
                    entry.guest.currentOrder.needsFood)
                {
                    return true;
                }
            }

            return false;
        }

        foreach (var entry in guestPlans)
        {
            if (entry.guest.currentOrder == null || !entry.guest.currentOrder.needsFood)
            {
                continue;
            }

            if (entry.foodPlan != null &&
                string.Equals(cooker.resultName, entry.foodPlan.recipe.foodName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!entry.guest.isSpecial &&
                string.Equals(cooker.resultName, entry.guest.currentOrder.requestFoodText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // 좌석에 예약된 트레이 음식을 우선 매칭한다. 동일 요리명이 여러 개면 희귀 손님 기준 선호 태그 적중 수가 가장 높은 슬롯을 선택한다.
    private static FoodItemSnapshot? findReservedTrayFood(
        List<FoodItemSnapshot> trayItems,
        GuestSnapshot guest,
        HashSet<int> excludedIndices,
        out int matchedIndex)
    {
        matchedIndex = -1;
        if (!trayFoodDeskReservations.TryGetValue(guest.deskCode, out string? reservedFoodName))
        {
            return null;
        }

        FoodItemSnapshot? bestItem = null;
        int bestIndex = -1;
        int bestLikeHits = -1;

        for (int i = 0; i < trayItems.Count; i++)
        {
            if (excludedIndices.Contains(i))
            {
                continue;
            }

            FoodItemSnapshot item = trayItems[i];
            if (string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(item.name, reservedFoodName, StringComparison.OrdinalIgnoreCase) &&
                doesFoodMatchGuestOrder(item, guest))
            {
                if (!guest.isSpecial)
                {
                    matchedIndex = i;
                    return item;
                }

                int likeHits = countLikeTagHits(item.tagIds, guest.likeFoodTagIds);
                if (likeHits > bestLikeHits)
                {
                    bestLikeHits = likeHits;
                    bestItem = item;
                    bestIndex = i;
                }
            }
        }

        matchedIndex = bestIndex;
        return bestItem;
    }

    // 미예약 트레이 음식 중 손님 주문에 맞는 음식을 찾는다. 희귀 손님은 전용 기구 조리 중이거나 깡통 음식일 경우 가로채기를 차단한다.
    private static FoodItemSnapshot? findMatchingTrayFood(
        List<FoodItemSnapshot> trayItems,
        List<CookerSnapshot> cookers,
        GuestSnapshot guest,
        FoodPlanCandidate? foodPlan,
        HashSet<int> excludedIndices,
        out int matchedIndex)
    {
        matchedIndex = -1;

        bool isUrgentPatience = guest.maxPatient > 0 && guest.currentPatient >= 0 &&
                                ((double)guest.currentPatient / guest.maxPatient) < 0.25;

        // 희귀 손님 전용으로 예약된 기구가 현재 조리/완성 중이면, 타 손님용 미예약 트레이 음식을 가로채지 않고 전용 요리를 기다린다.
        if (guest.isSpecial && !isUrgentPatience && hasActiveReservedCookerForDesk(cookers, guest.deskCode))
        {
            return null;
        }

        bool requireFixedFood = guest.isSpecial &&
                                foodPlan != null &&
                                foodPlan.reason.StartsWith("[고정공략]", StringComparison.Ordinal);

        // 희귀 손님이 추가 재료를 투입해 높은 선호 태그를 노리는 계획이라면, 깡통 음식(선호 태그 미달) 가로채기를 차단한다.
        int minRequiredLikeHits = 0;
        if (guest.isSpecial && !isUrgentPatience && foodPlan != null && foodPlan.extraIngredients.Count > 0)
        {
            minRequiredLikeHits = Math.Max(0, foodPlan.matchedLikeTagCount);
        }

        FoodItemSnapshot? bestItem = null;
        int bestIndex = -1;
        int bestLikeHits = -1;

        for (int i = 0; i < trayItems.Count; i++)
        {
            if (excludedIndices.Contains(i))
            {
                continue;
            }

            FoodItemSnapshot item = trayItems[i];
            if (string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (requireFixedFood &&
                !string.Equals(item.name, foodPlan!.recipe.foodName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!doesFoodMatchGuestOrder(item, guest))
            {
                continue;
            }

            if (!guest.isSpecial)
            {
                matchedIndex = i;
                return item;
            }

            int likeHits = countLikeTagHits(item.tagIds, guest.likeFoodTagIds);
            if (likeHits < minRequiredLikeHits)
            {
                continue;
            }

            if (likeHits > bestLikeHits)
            {
                bestLikeHits = likeHits;
                bestItem = item;
                bestIndex = i;
            }
        }

        matchedIndex = bestIndex;
        return bestItem;
    }

    // 트레이 음식의 실제 태그와 손님 선호 태그 리스트의 고유 교집합 개수를 계산한다.
    private static int countLikeTagHits(List<int> itemTagIds, List<int> guestLikeTagIds)
    {
        if (itemTagIds.Count == 0 || guestLikeTagIds.Count == 0)
        {
            return 0;
        }

        HashSet<int> likeSet = new(guestLikeTagIds);
        HashSet<int> matched = new();
        foreach (int tag in itemTagIds)
        {
            if (likeSet.Contains(tag))
            {
                matched.Add(tag);
            }
        }

        return matched.Count;
    }

    // 트레이에서 손님 주문(또는 선정된 음료 계획)에 맞는 음료를 찾으며, 이미 다른 손님에게 배정된 슬롯은 제외한다.
    private static FoodItemSnapshot? findMatchingTrayBeverage(
        List<FoodItemSnapshot> trayItems,
        GuestSnapshot guest,
        BeverageSnapshot? bevPlan,
        bool isFixedBev,
        HashSet<int> excludedIndices,
        out int matchedIndex)
    {
        matchedIndex = -1;
        for (int i = 0; i < trayItems.Count; i++)
        {
            if (excludedIndices.Contains(i))
            {
                continue;
            }

            FoodItemSnapshot item = trayItems[i];
            if (!string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!guest.isSpecial)
            {
                if (item.id == guest.currentOrder!.requestBeverageIdOrTag)
                {
                    matchedIndex = i;
                    return item;
                }
            }
            else
            {
                if (containsAny(item.tagIds, guest.hateBevTagIds))
                {
                    continue;
                }

                if (isFixedBev && bevPlan != null)
                {
                    if (item.id == bevPlan.id)
                    {
                        matchedIndex = i;
                        return item;
                    }
                    continue;
                }

                int reqTag = guest.currentOrder!.requestBeverageIdOrTag;
                bool hasReqTag = RecipeAndBeverageOptimizer.hasRequiredBeverageTag(reqTag, guest.currentOrder.requestBeverageText);
                if (!hasReqTag ||
                    RecipeAndBeverageOptimizer.matchesBeverageTag(item.tagIds, 0, reqTag) ||
                    (bevPlan != null && item.id == bevPlan.id))
                {
                    matchedIndex = i;
                    return item;
                }
            }
        }

        return null;
    }

    // 조리 완료(Finished) 상태인 기구 중 해당 손님에게 예약되었거나 주문과 맞는 음식을 들고 있는 기구를 찾는다.
    private static CookerSnapshot? findMatchingFinishedCooker(
        List<CookerSnapshot> cookers,
        GuestSnapshot guest,
        FoodPlanCandidate? foodPlan,
        HashSet<int> excludedCookerIndices)
    {
        // 1순위: 이 좌석 전용으로 예약된 기구가 Finished 상태이면 foodPlan 변동과 무관하게 즉시 수거한다.
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                excludedCookerIndices.Contains(cooker.gridIndex) ||
                !string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase) ||
                isDarkMatterName(cooker.resultName))
            {
                continue;
            }

            if (cookerDeskReservations.TryGetValue(cooker.gridIndex, out int reservedDesk) &&
                reservedDesk == guest.deskCode)
            {
                return cooker;
            }
        }

        // 희귀 손님 전용으로 예약된 기구가 이미 조리 중이면, 다른 미예약 기구의 동일명 깡통 완성물을 오수거하지 않도록 보호한다.
        if (guest.isSpecial && hasActiveReservedCookerForDesk(cookers, guest.deskCode))
        {
            return null;
        }

        // 2순위: 다른 좌석에 예약되지 않은 Finished 기구 중 주문/요리명 일치 항목을 찾는다.
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                excludedCookerIndices.Contains(cooker.gridIndex) ||
                !string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase) ||
                cookerDeskReservations.ContainsKey(cooker.gridIndex))
            {
                continue;
            }

            if (!guest.isSpecial)
            {
                if (string.Equals(cooker.resultName, guest.currentOrder!.requestFoodText, StringComparison.OrdinalIgnoreCase))
                {
                    return cooker;
                }
            }
            else if (foodPlan != null &&
                     string.Equals(cooker.resultName, foodPlan.recipe.foodName, StringComparison.OrdinalIgnoreCase))
            {
                return cooker;
            }
        }

        return null;
    }

    // 해당 좌석 전용으로 예약된 기구가 현재 조리 중이거나 완성 대기 중인지 확인한다.
    private static bool hasActiveReservedCookerForDesk(List<CookerSnapshot> cookers, int deskCode)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (cookerDeskReservations.TryGetValue(cooker.gridIndex, out int reservedDesk) &&
                reservedDesk == deskCode)
            {
                return true;
            }
        }

        return false;
    }

    // 기구가 Idle로 돌아갔거나 예약 좌석이 완료·퇴장한 만료 예약을 정리하고, 트레이 예약 음식의 실제 태그 불일치를 감지해 반복 조리를 차단한다.
    private static void pruneStaleReservations(NightStateSnapshot snapshot)
    {
        if (lastExtractedCookerIndex >= 0)
        {
            bool stillIdleOrFinished = false;
            foreach (CookerSnapshot cooker in snapshot.cookers)
            {
                if (cooker.gridIndex == lastExtractedCookerIndex &&
                    !cooker.isEmptyDesk &&
                    (string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cooker.phaseName, "Finished", StringComparison.OrdinalIgnoreCase)))
                {
                    stillIdleOrFinished = true;
                    break;
                }
            }

            if (!stillIdleOrFinished)
            {
                lastExtractedCookerIndex = -1;
                reservationVersion++;
            }
        }

        Dictionary<int, GuestSnapshot> activeNeedFoodGuests = new();
        HashSet<int> changedOrderDesks = new();
        foreach (GuestSnapshot guest in snapshot.guests)
        {
            if (guest.currentOrder != null && !guest.currentOrder.isFullfilled && guest.currentOrder.needsFood)
            {
                activeNeedFoodGuests[guest.deskCode] = guest;
                string orderSig = $"{guest.guestName}|{guest.isSpecial}|{guest.currentOrder.requestFoodIdOrTag}";
                if (deskOrderSignatures.TryGetValue(guest.deskCode, out string? prevSig) &&
                    !string.Equals(prevSig, orderSig, StringComparison.Ordinal))
                {
                    changedOrderDesks.Add(guest.deskCode);
                }
                deskOrderSignatures[guest.deskCode] = orderSig;
            }
        }

        // 좌석이 비거나 음식이 완료된 경우 시그니처 테이블에서도 제거한다.
        if (deskOrderSignatures.Count > 0)
        {
            List<int> staleSigDesks = new();
            foreach (int desk in deskOrderSignatures.Keys)
            {
                if (!activeNeedFoodGuests.ContainsKey(desk))
                {
                    staleSigDesks.Add(desk);
                }
            }
            foreach (int desk in staleSigDesks)
            {
                deskOrderSignatures.Remove(desk);
            }
        }

        if (cookerDeskReservations.Count == 0 && trayFoodDeskReservations.Count == 0 && rejectedFoodsByDesk.Count == 0)
        {
            return;
        }

        if (cookerDeskReservations.Count > 0)
        {
            Dictionary<int, CookerSnapshot> cookerByIndex = new();
            foreach (CookerSnapshot cooker in snapshot.cookers)
            {
                cookerByIndex[cooker.gridIndex] = cooker;
            }

            List<int> removeCookers = new();
            foreach (var pair in cookerDeskReservations)
            {
                if (!activeNeedFoodGuests.ContainsKey(pair.Value) ||
                    changedOrderDesks.Contains(pair.Value) ||
                    !cookerByIndex.TryGetValue(pair.Key, out CookerSnapshot? cooker) ||
                    cooker.isEmptyDesk ||
                    string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
                {
                    removeCookers.Add(pair.Key);
                }
            }

            foreach (int idx in removeCookers)
            {
                cookerDeskReservations.Remove(idx);
                reservationVersion++;
            }
        }

        if (trayFoodDeskReservations.Count > 0)
        {
            List<int> removeDesks = new();
            foreach (var pair in trayFoodDeskReservations)
            {
                if (!activeNeedFoodGuests.TryGetValue(pair.Key, out GuestSnapshot? guest) ||
                    changedOrderDesks.Contains(pair.Key))
                {
                    removeDesks.Add(pair.Key);
                    continue;
                }

                bool foundInTray = false;
                bool matchedOrder = false;
                foreach (FoodItemSnapshot item in snapshot.tray.items)
                {
                    if (string.Equals(item.sellableTypeName, "Beverage", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.Equals(item.name, pair.Value, StringComparison.OrdinalIgnoreCase))
                    {
                        foundInTray = true;
                        if (doesFoodMatchGuestOrder(item, guest))
                        {
                            matchedOrder = true;
                            break;
                        }
                    }
                }

                if (!foundInTray)
                {
                    removeDesks.Add(pair.Key);
                }
                else if (!matchedOrder)
                {
                    // 수거된 예약 음식의 실제 태그가 기피/필수 조건과 맞지 않으면 같은 요리를 다시 만들지 않도록 차단한다.
                    if (!rejectedFoodsByDesk.TryGetValue(pair.Key, out HashSet<string>? rejectedSet))
                    {
                        rejectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        rejectedFoodsByDesk[pair.Key] = rejectedSet;
                    }
                    rejectedSet.Add(pair.Value);
                    removeDesks.Add(pair.Key);
                }
            }

            foreach (int desk in removeDesks)
            {
                trayFoodDeskReservations.Remove(desk);
                reservationVersion++;
            }
        }

        if (rejectedFoodsByDesk.Count > 0)
        {
            List<int> expiredRejectedDesks = new();
            foreach (int desk in rejectedFoodsByDesk.Keys)
            {
                if (!activeNeedFoodGuests.ContainsKey(desk) || changedOrderDesks.Contains(desk))
                {
                    expiredRejectedDesks.Add(desk);
                }
            }

            foreach (int desk in expiredRejectedDesks)
            {
                rejectedFoodsByDesk.Remove(desk);
                reservationVersion++;
            }
        }
    }

    // 다른 좌석에 예약되지 않은 기구에서 해당 음식명이 이미 조리 중이거나 완성 대기 중인지 확인한다.
    // (이미 다른 좌석에 예약된 기구는 별도 손님 몫이므로 동일 요리 병렬 조리를 막지 않는다.)
    private static bool isUnreservedFoodAlreadyInCookers(List<CookerSnapshot> cookers, string foodName)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase) ||
                cookerDeskReservations.ContainsKey(cooker.gridIndex))
            {
                continue;
            }

            if (string.Equals(cooker.chosenRecipeName, foodName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cooker.resultName, foodName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // 해당 음식명이 이미 어떤 기구에서 조리 중이거나 완성 대기 상태인지 확인한다.
    private static bool isFoodAlreadyInCookers(List<CookerSnapshot> cookers, string foodName)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk)
            {
                continue;
            }

            if (string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(cooker.chosenRecipeName, foodName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cooker.resultName, foodName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // 트레이 음식이 일반/특수 손님 주문 조건을 만족하는지 판별한다.
    private static bool doesFoodMatchGuestOrder(FoodItemSnapshot item, GuestSnapshot guest)
    {
        OrderSnapshot? order = guest.currentOrder;
        if (order == null)
        {
            return false;
        }

        if (!guest.isSpecial)
        {
            return item.id == order.requestFoodIdOrTag;
        }

        if (containsAny(item.tagIds, guest.hateFoodTagIds))
        {
            return false;
        }

        int reqTag = order.requestFoodIdOrTag;
        bool hasReqTag = RecipeAndBeverageOptimizer.hasRequiredFoodTag(reqTag, order.requestFoodText);
        return !hasReqTag || item.tagIds.Contains(reqTag);
    }

    // 손님의 우선순위 계층 라벨(특수-퀘스트/스펠/유대/일반)을 생성한다.
    private static string buildGuestTierLabel(GuestSnapshot guest)
    {
        if (!guest.isSpecial)
        {
            return "일반";
        }

        if (guest.isQuestTarget)
        {
            return "특수:퀘스트";
        }

        if (guest.canTriggerSpellCard)
        {
            return "특수:스펠";
        }

        if (guest.bondLevel < 5)
        {
            return $"특수:유대Lv{guest.bondLevel}";
        }

        return "특수";
    }

    // 행동 사유 문자열에 손님 세부 사유(퀘스트·인내심 등)를 덧붙인다.
    private static string buildGuestReason(GuestSnapshot guest, string detail)
    {
        List<string> parts = new();
        if (guest.isQuestTarget && !string.IsNullOrWhiteSpace(guest.questReason))
        {
            parts.Add(guest.questReason);
        }
        parts.Add(detail);
        if (guest.maxPatient > 0 && guest.currentPatient >= 0)
        {
            parts.Add($"인내 {guest.currentPatient}/{guest.maxPatient}");
        }

        return string.Join(" | ", parts);
    }

    // 조리 기구 역할을 한국어 문자열로 변환한다.
    private static string toCookerRoleLabel(CookerRole role)
    {
        return role switch
        {
            CookerRole.SpecialOnly => "특수전용",
            CookerRole.NormalAndFever => "일반/피버용",
            _ => "공용"
        };
    }

    // 동일 대상에 대한 중복 행동을 제거하고 priorityScore 내림차순으로 정렬한다.
    private static List<PlannedAction> deduplicateAndSort(List<PlannedAction> raw)
    {
        raw.Sort((a, b) => b.priorityScore.CompareTo(a.priorityScore));

        HashSet<string> seenKeys = new(StringComparer.Ordinal);
        List<PlannedAction> result = new();

        foreach (PlannedAction action in raw)
        {
            string key = $"{action.actionKind}:{action.targetDeskCode}:{action.targetCookerIndex}:{action.recipeId}:{action.beverageId}";
            if (seenKeys.Add(key))
            {
                result.Add(action);
            }
        }

        return result;
    }

    // 정수 리스트에 특정 금지 태그가 포함되어 있는지 확인한다.
    private static bool containsAny(List<int> tags, List<int> hateList)
    {
        if (hateList.Count == 0 || tags.Count == 0)
        {
            return false;
        }

        HashSet<int> hateSet = new(hateList);
        foreach (int tag in tags)
        {
            if (hateSet.Contains(tag))
            {
                return true;
            }
        }

        return false;
    }
}
