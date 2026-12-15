using System;
using System.Collections.Generic;
using DEYU.AdpUISystem.LogicalCollection;
using DEYU.AdpUISystem.PanelCollection;
using DEYU.AdpUISystem.Utils;
using DEYU.UniversalUISystem;
using GameData.Core.Collections;
using GameData.RunTime.NightSceneUtility;
using Il2CppInterop.Runtime;
using MystiaNightAI.Models;
using MystiaNightAI.Services;
using NightScene.GuestManagementUtility;
using NightScene.UI.CookingUtility;
using NightScene.UI.GuestManagementUtility;
using NightScene.UI.HUDUtility;
using UnityEngine;
using UnityEngine.EventSystems;

namespace MystiaNightAI.Automation;

// 조리 선택 패널 다단계 자동 조작 단계 열거형
public enum CookingPanelStep
{
    SelectRecipe = 0,
    AddExtras = 1,
    ConfirmOutput = 2
}

// 다단계 패널 실행의 현재 진행 상태 열거형
public enum PanelTickResult
{
    InProgress = 0,
    Completed = 1,
    Failed = 2
}

// 조리 선택 패널 1회 실행 동안 유지되는 단계·인덱스·재시도 상태 모델
public sealed class CookingPanelSession
{
    public CookingPanelStep step { get; set; } = CookingPanelStep.SelectRecipe;
    public List<int> pendingIngredientIds { get; } = new();
    public int nextExtraIndex { get; set; }
    public float stepTimer { get; set; }
    public bool usedRecipeShortcut { get; set; }
    public bool retriedRecipe { get; set; }
    public bool retriedOutput { get; set; }
    public int pendingVerifyIngredientId { get; set; } = -1;
    public int prevSelectedCount { get; set; }

    // 조리 패널 세션을 초기 단계 상태로 되돌린다.
    public void reset()
    {
        step = CookingPanelStep.SelectRecipe;
        pendingIngredientIds.Clear();
        nextExtraIndex = 0;
        stepTimer = 0f;
        usedRecipeShortcut = false;
        retriedRecipe = false;
        retriedOutput = false;
        pendingVerifyIngredientId = -1;
        prevSelectedCount = 0;
    }
}

// 게임 내 조리 선택·음료 보관함·쓰레기통·서빙 UI 패널을 원래 콜백 흐름대로 조작한다.
public static class PanelInteractionExecutor
{
    private const float cookingStepDelaySec = 0.10f;
    private const float cookingRetryDelaySec = 0.12f;

    // 조리 선택 패널을 레시피(또는 기본재료 직접 투입) → 추가 재료 투입 → 출력 확정 3단계로 나누어 실행한다.
    public static PanelTickResult executeCookingPanelStep(
        WorkSceneCookingSelectionPannel panel,
        PlannedAction action,
        CookingPanelSession session,
        float deltaTime,
        out string logMessage)
    {
        logMessage = string.Empty;
        try
        {
            switch (session.step)
            {
                case CookingPanelStep.SelectRecipe:
                {
                    session.pendingIngredientIds.Clear();
                    session.pendingVerifyIngredientId = -1;
                    Recipe? targetRecipe = findTargetRecipe(panel, action);
                    if (targetRecipe != null)
                    {
                        switchActiveCookingGroup(panel, panel.m_StaticRecipeGroup);
                        if (!tryResolveScrollElementUi(
                                panel.m_StaticRecipeGroup,
                                targetRecipe,
                                r => r != null && r.Id == targetRecipe.Id,
                                out _,
                                out UIButtonSimple? recipeBtn) ||
                            recipeBtn == null)
                        {
                            logMessage = $"조리 패널에서 레시피 '{action.recipeName}' 버튼 슬롯을 찾지 못함";
                            closePanelSafely(panel);
                            return PanelTickResult.Failed;
                        }

                        submitButtonSafely(recipeBtn, preferCallSubmit: true);
                        session.usedRecipeShortcut = true;
                        session.pendingIngredientIds.AddRange(action.extraIngredientIds);
                        session.step = CookingPanelStep.AddExtras;
                        session.nextExtraIndex = 0;
                        session.stepTimer = 0f;
                        return PanelTickResult.InProgress;
                    }

                    // 오늘 메뉴에 없는 레시피(예: 미역 된장국)는 기본 재료를 직접 투입한 뒤 출력 조합을 선택한다.
                    if (action.baseIngredientIds.Count > 0)
                    {
                        session.usedRecipeShortcut = false;
                        session.pendingIngredientIds.AddRange(action.baseIngredientIds);
                        session.pendingIngredientIds.AddRange(action.extraIngredientIds);
                        session.step = CookingPanelStep.AddExtras;
                        session.nextExtraIndex = 0;
                        session.stepTimer = cookingStepDelaySec;
                        switchActiveCookingGroup(panel, panel.m_StaticIngredientsGroup);
                        Plugin.log?.LogInfo($"[자동영업] 메뉴 외 레시피 '{action.recipeName}' — 기본 재료 {action.baseIngredientIds.Count}개 직접 투입");
                        return PanelTickResult.InProgress;
                    }

                    logMessage = $"조리 패널에서 레시피 '{action.recipeName}'(ID={action.recipeId})와 기본 재료를 찾지 못함";
                    closePanelSafely(panel);
                    return PanelTickResult.Failed;
                }

                case CookingPanelStep.AddExtras:
                {
                    session.stepTimer += deltaTime;
                    float waitSec = session.retriedRecipe ? cookingRetryDelaySec : cookingStepDelaySec;
                    if (session.stepTimer < waitSec)
                    {
                        return PanelTickResult.InProgress;
                    }

                    if (session.usedRecipeShortcut && session.nextExtraIndex == 0 && session.pendingVerifyIngredientId < 0)
                    {
                        var selectedIngs = panel.selectedIngredients;
                        if (selectedIngs == null || selectedIngs.Count == 0)
                        {
                            if (!session.retriedRecipe)
                            {
                                session.retriedRecipe = true;
                                session.stepTimer = 0f;
                                Recipe? targetRecipe = findTargetRecipe(panel, action);
                                if (targetRecipe != null)
                                {
                                    switchActiveCookingGroup(panel, panel.m_StaticRecipeGroup);
                                    if (tryResolveScrollElementUi(
                                            panel.m_StaticRecipeGroup,
                                            targetRecipe,
                                            r => r != null && r.Id == targetRecipe.Id,
                                            out _,
                                            out UIButtonSimple? retryBtn) &&
                                        retryBtn != null)
                                    {
                                        submitButtonSafely(retryBtn, preferCallSubmit: false);
                                    }
                                }
                                return PanelTickResult.InProgress;
                            }

                            logMessage = $"레시피 선택 반영 실패: selectedIngredients=0, hasImported={panel.hasImported}, outputs={panel.m_OutputInstances?.Count ?? 0}";
                            closePanelSafely(panel);
                            return PanelTickResult.Failed;
                        }
                    }

                    // 직전 클릭한 재료가 panel.selectedIngredients에 실제로 반영되었는지 검증한다.
                    if (session.pendingVerifyIngredientId >= 0)
                    {
                        var selIngs = panel.selectedIngredients;
                        int curCount = selIngs != null ? selIngs.Count : 0;
                        int lastId = (selIngs != null && curCount > 0) ? selIngs[curCount - 1] : -1;
                        if (curCount <= session.prevSelectedCount || lastId != session.pendingVerifyIngredientId)
                        {
                            if (curCount > session.prevSelectedCount)
                            {
                                panel.TryReturnSelectedIngredients();
                            }

                            logMessage = $"재료 투입 검증 실패: 목표ID={session.pendingVerifyIngredientId}, 실제마지막ID={lastId}, 선택수={session.prevSelectedCount}->{curCount}";
                            closePanelSafely(panel);
                            return PanelTickResult.Failed;
                        }

                        session.pendingVerifyIngredientId = -1;
                        session.nextExtraIndex++;
                    }

                    if (session.nextExtraIndex < session.pendingIngredientIds.Count)
                    {
                        int ingId = session.pendingIngredientIds[session.nextExtraIndex];
                        if (tryResolveIngredientButton(panel, ingId, out UIButtonSimple? ingBtn, out string ingDiag) &&
                            ingBtn != null)
                        {
                            session.prevSelectedCount = panel.selectedIngredients != null ? panel.selectedIngredients.Count : 0;
                            session.pendingVerifyIngredientId = ingId;
                            submitButtonSafely(ingBtn, preferCallSubmit: true);
                            session.stepTimer = 0f;
                            return PanelTickResult.InProgress;
                        }

                        if (!session.usedRecipeShortcut)
                        {
                            panel.TryReturnSelectedIngredients();
                            logMessage = $"기본 재료 ID={ingId} 버튼 슬롯 조회 실패 ({ingDiag})";
                            closePanelSafely(panel);
                            return PanelTickResult.Failed;
                        }

                        Plugin.log?.LogWarning($"[자동영업] 추가 재료 ID={ingId} 버튼 슬롯 조회 실패 ({ingDiag})");
                        session.nextExtraIndex++;
                        session.stepTimer = 0f;
                        return PanelTickResult.InProgress;
                    }

                    session.step = CookingPanelStep.ConfirmOutput;
                    session.stepTimer = 0f;
                    return PanelTickResult.InProgress;
                }

                case CookingPanelStep.ConfirmOutput:
                {
                    session.stepTimer += deltaTime;
                    if (session.stepTimer < cookingStepDelaySec)
                    {
                        return PanelTickResult.InProgress;
                    }

                    Recipe? targetRecipe = findTargetRecipe(panel, action);
                    int targetId = targetRecipe != null ? targetRecipe.Id : action.recipeId;
                    WorkSceneCookingSelectionPannel.MatchedCookCombo? matchedCombo = findMatchingOutputCombo(panel, targetId, action.recipeName);
                    if (matchedCombo == null)
                    {
                        if (!session.retriedOutput)
                        {
                            session.retriedOutput = true;
                            session.stepTimer = 0f;
                            if (panel.m_OutputInstances != null)
                            {
                                panel.m_OutputInstances.Clear();
                                bool haveUnObtainedCombo = false;
                                panel.MatchingSelected(panel.m_OutputInstances, out haveUnObtainedCombo);
                            }
                            panel.UpdateOutputField();
                            return PanelTickResult.InProgress;
                        }

                        logMessage = $"출력 조합 없음: 선택재료={panel.selectedIngredients?.Count ?? 0}, 출력수={panel.m_OutputInstances?.Count ?? 0}";
                        closePanelSafely(panel);
                        return PanelTickResult.Failed;
                    }

                    // 조리 확정 직전 인게임 실제 결과물(GetResult)을 사전 검사해 암흑물질(어둠의 요리) 출고를 원천 차단한다.
                    Cooker? parentCooker = panel.CookerParent?.Cooker;
                    if (parentCooker != null)
                    {
                        Sellable? previewResult = matchedCombo.GetResult(parentCooker);
                        if (isDarkMatterSellable(previewResult))
                        {
                            panel.TryReturnSelectedIngredients();
                            SpecialGuestServeLogger.logDarkMatterBlocked(
                                action.targetDeskCode,
                                action.recipeName,
                                action.extraIngredientNames);
                            logMessage = $"암흑물질 출고 사전 차단: {action.recipeName} (추가재료=[{string.Join(", ", action.extraIngredientNames)}])";
                            Plugin.log?.LogWarning($"[자동영업] {logMessage}");
                            closePanelSafely(panel);
                            return PanelTickResult.Failed;
                        }
                    }

                    switchActiveCookingGroup(panel, panel.m_StaticOutputGroup);
                    int comboRecipeId = matchedCombo.Recipe != null ? matchedCombo.Recipe.Id : targetId;
                    if (!tryResolveScrollElementUi(
                            panel.m_StaticOutputGroup,
                            matchedCombo,
                            c => c != null && c.Recipe != null && c.Recipe.Id == comboRecipeId,
                            out _,
                            out UIButtonSimple? outBtn) ||
                        outBtn == null)
                    {
                        logMessage = $"조리 패널에서 '{action.recipeName}' 출력 버튼 슬롯을 찾지 못함";
                        closePanelSafely(panel);
                        return PanelTickResult.Failed;
                    }

                    int selCount = panel.selectedIngredients?.Count ?? 0;
                    int outCount = panel.m_OutputInstances?.Count ?? 0;
                    submitButtonSafely(outBtn, preferCallSubmit: true);
                    logMessage = $"조리 시작 확정: {action.recipeName} (선택재료={selCount}, 출력후보={outCount})";
                    return PanelTickResult.Completed;
                }
            }
        }
        catch (Exception ex)
        {
            logMessage = $"조리 패널 실행 오류: {ex.Message}";
            closePanelSafely(panel);
            return PanelTickResult.Failed;
        }

        return PanelTickResult.Failed;
    }

    // 음료 보관함 패널에서 AI가 선정한 음료를 트레이로 추출한 뒤 정상 종료(ClosePanel)로 닫는다.
    public static bool executeStoragePanel(
        WorkSceneStoragePannel panel,
        PlannedAction action,
        out string logMessage)
    {
        try
        {
            Sellable? targetBev = findTargetBeverage(panel, action);
            if (targetBev == null)
            {
                logMessage = $"음료 보관함에서 '{action.beverageName}'(ID={action.beverageId})를 찾지 못함";
                closePanelSafely(panel);
                return false;
            }

            panel.Extract(targetBev);
            closePanelNormally(panel);
            logMessage = $"음료 추출 완료: {action.beverageName}";
            return true;
        }
        catch (Exception ex)
        {
            logMessage = $"음료 보관함 실행 오류: {ex.Message}";
            closePanelSafely(panel);
            return false;
        }
    }

    // 음료 보관함 패널에서 트레이의 수요 없는 음료를 냉장고로 반납한 뒤 정상 종료(ClosePanel)로 닫는다.
    public static bool executeReturnBeveragePanel(
        WorkSceneStoragePannel panel,
        PlannedAction action,
        out string logMessage)
    {
        try
        {
            Sellable? targetBev = findTrayItem(Sellable.SellableType.Beverage, action.beverageId, action.beverageName);
            if (targetBev == null)
            {
                logMessage = $"트레이에서 반납할 음료 '{action.beverageName}'(ID={action.beverageId})를 찾지 못함";
                closePanelSafely(panel);
                return false;
            }

            panel.ReturnTrayToStorage(targetBev);
            closePanelNormally(panel);
            logMessage = $"음료 냉장고 반납 완료: {action.beverageName}";
            return true;
        }
        catch (Exception ex)
        {
            logMessage = $"음료 냉장고 반납 실행 오류: {ex.Message}";
            closePanelSafely(panel);
            return false;
        }
    }

    // 쓰레기통 패널에서 불필요한 트레이 음식을 찾아 즉시 폐기 처리한 뒤 정상 종료한다.
    public static bool executeBinPanel(
        WorkSceneBinPannel panel,
        PlannedAction action,
        out string logMessage)
    {
        try
        {
            Sellable? targetFood = findTrayFoodForAction(action);
            if (targetFood == null)
            {
                logMessage = $"트레이에서 폐기할 음식 '{action.recipeName}'(ID={action.recipeId})를 찾지 못함";
                closePanelSafely(panel);
                return false;
            }

            panel.Store(targetFood, true);
            closePanelNormally(panel);
            logMessage = $"음식 폐기 완료: {action.recipeName}";
            return true;
        }
        catch (Exception ex)
        {
            logMessage = $"쓰레기통 패널 실행 오류: {ex.Message}";
            closePanelSafely(panel);
            return false;
        }
    }

    // 서빙 패널에서 손님 주문에 필요한 음식·음료를 전달한 뒤 ClosePanel()로 확정 커밋한다.
    public static bool executeServePanel(
        WorkSceneServePannel panel,
        PlannedAction action,
        out string logMessage)
    {
        try
        {
            GuestsManager.OrderBase? order = panel.operatingOrder;
            bool needFood = order == null || (order.ServFood == null && order.ServedFoodInAir == null);
            bool needBev = order == null || (order.ServBeverage == null && order.ServedBeverageInAir == null);
            int sentCount = 0;

            if (needFood && panel.willServeFood == null && (action.recipeId >= 0 || !string.IsNullOrEmpty(action.recipeName)))
            {
                Sellable? foodItem = findTrayItem(Sellable.SellableType.Food, action.recipeId, action.recipeName);
                if (foodItem != null)
                {
                    panel.Send(foodItem);
                    if (panel.willServeFood != null)
                    {
                        sentCount++;
                    }
                }
            }

            if (needBev && panel.willServeBeverage == null && (action.beverageId >= 0 || !string.IsNullOrEmpty(action.beverageName)))
            {
                Sellable? bevItem = findTrayItem(Sellable.SellableType.Beverage, action.beverageId, action.beverageName);
                if (bevItem != null)
                {
                    panel.Send(bevItem);
                    if (panel.willServeBeverage != null)
                    {
                        sentCount++;
                    }
                }
            }

            bool hasFood = panel.willServeFood != null;
            bool hasBev = panel.willServeBeverage != null;
            bool isThrow = panel.isThrowDeliverMode;

            // WorkSceneServePannel은 ClosePanel() 경로에서 OnPanelClose → FinishOrderStatus/OnThrowDelivering을 확정 실행한다.
            if (sentCount > 0 && (hasFood || hasBev))
            {
                closePanelNormally(panel);
            }
            else
            {
                closePanelSafely(panel);
            }

            logMessage = (sentCount > 0 && (hasFood || hasBev))
                ? $"좌석 #{action.targetDeskCode} 서빙 확정({sentCount}건, 음식={hasFood}, 음료={hasBev}, 던지기={isThrow})"
                : $"좌석 #{action.targetDeskCode} 서빙 반영 없음(음식={hasFood}, 음료={hasBev}, 비행음식={order?.ServedFoodInAir != null}, 비행음료={order?.ServedBeverageInAir != null})";
            return sentCount > 0 && (hasFood || hasBev);
        }
        catch (Exception ex)
        {
            logMessage = $"서빙 패널 실행 오류: {ex.Message}";
            closePanelSafely(panel);
            return false;
        }
    }

    // 조리 패널의 레시피 인스턴스 목록에서 ID 또는 음식명으로 대상 레시피를 찾는다.
    private static Recipe? findTargetRecipe(WorkSceneCookingSelectionPannel panel, PlannedAction action)
    {
        var recipes = panel.m_RecipeInstances;
        if (recipes == null)
        {
            return null;
        }

        Recipe? byName = null;
        for (int i = 0; i < recipes.Count; i++)
        {
            Recipe? r = recipes[i];
            if (r == null)
            {
                continue;
            }

            if (action.recipeId >= 0 && r.Id == action.recipeId)
            {
                return r;
            }

            if (byName == null && !string.IsNullOrEmpty(action.recipeName))
            {
                string foodName = NightSessionCache.getCachedSellableName(r.Food);
                if (string.Equals(foodName, action.recipeName, StringComparison.OrdinalIgnoreCase))
                {
                    byName = r;
                }
            }
        }

        return byName;
    }

    // 조리 패널의 4개 논리 스크롤 그룹 중 지정 그룹만 활성(IsInGroup) 상태로 전환한다.
    private static void switchActiveCookingGroup(
        WorkSceneCookingSelectionPannel panel,
        Il2CppSystem.Object? targetGroup)
    {
        try
        {
            if (panel.m_StaticRecipeGroup != null && !ReferenceEquals(panel.m_StaticRecipeGroup, targetGroup) && panel.m_StaticRecipeGroup.IsInGroup)
            {
                panel.m_StaticRecipeGroup.ExitGroup();
            }

            if (panel.m_StaticIngredientsGroup != null && !ReferenceEquals(panel.m_StaticIngredientsGroup, targetGroup) && panel.m_StaticIngredientsGroup.IsInGroup)
            {
                panel.m_StaticIngredientsGroup.ExitGroup();
            }

            if (panel.m_StaticSelectedIngredientsGroup != null && !ReferenceEquals(panel.m_StaticSelectedIngredientsGroup, targetGroup) && panel.m_StaticSelectedIngredientsGroup.IsInGroup)
            {
                panel.m_StaticSelectedIngredientsGroup.ExitGroup();
            }

            if (panel.m_StaticOutputGroup != null && !ReferenceEquals(panel.m_StaticOutputGroup, targetGroup) && panel.m_StaticOutputGroup.IsInGroup)
            {
                panel.m_StaticOutputGroup.ExitGroup();
            }

            if (ReferenceEquals(panel.m_StaticRecipeGroup, targetGroup) && panel.m_StaticRecipeGroup != null && !panel.m_StaticRecipeGroup.IsInGroup)
            {
                panel.m_StaticRecipeGroup.EnterGroupSilent();
            }
            else if (ReferenceEquals(panel.m_StaticIngredientsGroup, targetGroup) && panel.m_StaticIngredientsGroup != null && !panel.m_StaticIngredientsGroup.IsInGroup)
            {
                panel.m_StaticIngredientsGroup.EnterGroupSilent();
            }
            else if (ReferenceEquals(panel.m_StaticOutputGroup, targetGroup) && panel.m_StaticOutputGroup != null && !panel.m_StaticOutputGroup.IsInGroup)
            {
                panel.m_StaticOutputGroup.EnterGroupSilent();
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"조리 그룹 포커스 전환 오류: {ex.Message}");
        }
    }

    // 재료 스크롤 그룹의 컬럼 정의에서 목표 재료의 정확한 열·행 좌표를 찾아 스크롤 정렬 후 UIButtonSimple을 추출한다.
    private static bool tryResolveIngredientButton(
        WorkSceneCookingSelectionPannel panel,
        int ingredientId,
        out UIButtonSimple? button,
        out string diagnostic)
    {
        button = null;
        diagnostic = string.Empty;

        var group = panel.m_StaticIngredientsGroup;
        if (group == null)
        {
            diagnostic = "m_StaticIngredientsGroup null";
            return false;
        }

        switchActiveCookingGroup(panel, group);

        if (!tryFindIngredientInColumnDef(group, ingredientId, out var exactPair, out int gridCol, out int dataRow, out string colDiag))
        {
            bool hasInList = tryFindIngredientPair(panel, ingredientId, out _);
            diagnostic = $"{colDiag}, 원본목록보유={hasInList}";
            return false;
        }

        // 1차: 컬럼 정의에서 꺼낸 원본 pair로 MoveToAndSelect 시도 후 목표 셀 좌표 일치 여부를 검증한다.
        try
        {
            group.MoveToAndSelect(exactPair);
            int landedRow = group.m_CurrentRowIndex + group.m_LastSelectedRowIndex;
            if (group.m_LastSelectedColumnIndex == gridCol && landedRow == dataRow)
            {
                GameObject? selectedGo = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                button = selectedGo != null ? selectedGo.GetComponent<UIButtonSimple>() : null;
                if (button != null)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"재료 1차 MoveToAndSelect 오류(ID={ingredientId}): {ex.Message}");
        }

        // 2차: MoveToAndSelect가 KeyValuePair 비교에 실패한 경우 직접 스크롤 행을 맞추고 (gridCol, visibleRow) 슬롯을 선택한다.
        try
        {
            int maxStartRow = Math.Max(0, group.GetMaxRowIndex());
            int targetStartRow = Math.Clamp(dataRow, 0, maxStartRow);
            if (dataRow < group.m_CurrentRowIndex || dataRow >= group.m_CurrentRowIndex + Math.Max(1, group.m_RowCount))
            {
                group.m_CurrentRowIndex = targetStartRow;
                group.UpdateElements();
            }

            int visibleRow = dataRow - group.m_CurrentRowIndex;
            if (visibleRow < 0 || visibleRow >= Math.Max(1, group.m_RowCount))
            {
                diagnostic = $"스크롤 범위 초과(dataRow={dataRow}, curStart={group.m_CurrentRowIndex}, rowCount={group.m_RowCount})";
                return false;
            }

            group.ReselectItemAtRow(gridCol, visibleRow);
            int landedRow = group.m_CurrentRowIndex + group.m_LastSelectedRowIndex;
            if (group.m_LastSelectedColumnIndex == gridCol && landedRow == dataRow)
            {
                GameObject? selectedGo = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                button = selectedGo != null ? selectedGo.GetComponent<UIButtonSimple>() : null;
                if (button != null)
                {
                    return true;
                }
            }

            if (tryGetColumnUiButton(group, gridCol, visibleRow, out button) && button != null)
            {
                return true;
            }

            diagnostic = $"직접 선택 실패(target={gridCol}:{dataRow}, landed={group.m_LastSelectedColumnIndex}:{landedRow}, curStart={group.m_CurrentRowIndex}, visibleRow={visibleRow})";
            return false;
        }
        catch (Exception ex)
        {
            diagnostic = $"2차 직접 스크롤 오류: {ex.Message}";
            return false;
        }
    }

    // m_StaticIngredientsGroup.m_ColumnDefinition을 순회해 목표 재료의 원본 KeyValuePair와 그리드 열·논리 행 좌표를 찾는다.
    private static bool tryFindIngredientInColumnDef(
        StaticVerticalGridScrollListUILogicalGroupT<
            Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int>,
            UIElementCluster,
            UIButtonSimple> group,
        int ingredientId,
        out Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int> matchedPair,
        out int gridCol,
        out int dataRow,
        out string diagnostic)
    {
        matchedPair = default!;
        gridCol = -1;
        dataRow = -1;

        var colDefs = group.m_ColumnDefinition;
        if (colDefs == null || colDefs.Length == 0)
        {
            diagnostic = "m_ColumnDefinition 비어 있음";
            return false;
        }

        for (int defIdx = 0; defIdx < colDefs.Length; defIdx++)
        {
            var colDef = colDefs[defIdx];
            var rawReadOnly = colDef.Item1;
            var colIndices = colDef.Item2;
            if (rawReadOnly == null)
            {
                continue;
            }

            int colsInDef = (colIndices != null && colIndices.Length > 0) ? colIndices.Length : 1;
            var asList = rawReadOnly.TryCast<Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int>>>();
            if (asList != null)
            {
                for (int i = 0; i < asList.Count; i++)
                {
                    var pair = asList[i];
                    if (pair.Key != null && pair.Key.Id == ingredientId && pair.Value > 0)
                    {
                        matchedPair = pair;
                        gridCol = (colIndices != null && colIndices.Length > 0) ? colIndices[i % colsInDef] : defIdx;
                        dataRow = i / colsInDef;
                        diagnostic = string.Empty;
                        return true;
                    }
                }
                continue;
            }

            int idx = 0;
            var enumerable = rawReadOnly.TryCast<Il2CppSystem.Collections.Generic.IEnumerable<Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int>>>();
            if (enumerable != null)
            {
                var enumerator = enumerable.GetEnumerator();
                var baseEnum = enumerator?.TryCast<Il2CppSystem.Collections.IEnumerator>();
                try
                {
                    while (baseEnum != null && baseEnum.MoveNext())
                    {
                        var pair = enumerator!.Current;
                        if (pair.Key != null && pair.Key.Id == ingredientId && pair.Value > 0)
                        {
                            matchedPair = pair;
                            gridCol = (colIndices != null && colIndices.Length > 0) ? colIndices[idx % colsInDef] : defIdx;
                            dataRow = idx / colsInDef;
                            diagnostic = string.Empty;
                            return true;
                        }
                        idx++;
                    }
                }
                finally
                {
                    enumerator?.TryCast<Il2CppSystem.IDisposable>()?.Dispose();
                }
            }
        }

        diagnostic = $"m_ColumnDefinition({colDefs.Length}개 그룹)에서 ID={ingredientId} 미발견";
        return false;
    }

    // 지정 그리드 열의 UI 요소 목록에서 화면 행 인덱스(visibleRow)에 해당하는 UIButtonSimple을 추출한다.
    private static bool tryGetColumnUiButton(
        StaticVerticalGridScrollListUILogicalGroupT<
            Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int>,
            UIElementCluster,
            UIButtonSimple> group,
        int gridCol,
        int visibleRow,
        out UIButtonSimple? button)
    {
        button = null;
        var colUnits = group.GetUIElementsByColumIndex(gridCol);
        if (colUnits == null)
        {
            return false;
        }

        int curRow = 0;
        var enumerator = colUnits.GetEnumerator();
        var baseEnum = enumerator?.TryCast<Il2CppSystem.Collections.IEnumerator>();
        try
        {
            while (baseEnum != null && baseEnum.MoveNext())
            {
                var unit = enumerator!.Current;
                if (curRow == visibleRow)
                {
                    button = unit != null ? unit.TryCast<UIButtonSimple>() : null;
                    return button != null;
                }
                curRow++;
            }
        }
        finally
        {
            enumerator?.TryCast<Il2CppSystem.IDisposable>()?.Dispose();
        }

        return false;
    }

    // 조리 패널의 4개 분류별 재료 목록에서 지정 ID 및 잔여 수량이 있는 재료 항목을 찾는다.
    private static bool tryFindIngredientPair(
        WorkSceneCookingSelectionPannel panel,
        int ingredientId,
        out Il2CppSystem.Collections.Generic.KeyValuePair<Ingredient, int> matchedPair)
    {
        var lists = new[]
        {
            panel.m_Ingredient_MeatInstances,
            panel.m_Ingredient_SeaFoodInstances,
            panel.m_Ingredient_VeggiesInsatance,
            panel.m_Ingredient_OtherInstances
        };

        for (int idx = 0; idx < lists.Length; idx++)
        {
            var list = lists[idx];
            if (list == null)
            {
                continue;
            }

            for (int i = 0; i < list.Count; i++)
            {
                var pair = list[i];
                if (pair.Key != null && pair.Key.Id == ingredientId && pair.Value > 0)
                {
                    matchedPair = pair;
                    return true;
                }
            }
        }

        matchedPair = default!;
        return false;
    }

    // 조리 예정 결과물(Sellable)이 '어둠의 요리'(태그 -4) 또는 암흑물질인지 판별한다.
    private static bool isDarkMatterSellable(Sellable? sellable)
    {
        if (sellable == null)
        {
            return false;
        }

        var tags = sellable.Tags;
        if (tags != null)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                if (tags[i] == MystiaNightAI.AI.RecipeAndBeverageOptimizer.tagDarkFood)
                {
                    return true;
                }
            }
        }

        string name = NightSessionCache.getCachedSellableName(sellable);
        return !string.IsNullOrWhiteSpace(name) &&
               (name.Contains("암흑", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("어둠", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Dark", StringComparison.OrdinalIgnoreCase));
    }

    // 현재 선택된 재료로부터 생성된 출력 조합 중 목표 레시피 ID 또는 음식명이 일치하는 항목을 찾는다.
    private static WorkSceneCookingSelectionPannel.MatchedCookCombo? findMatchingOutputCombo(
        WorkSceneCookingSelectionPannel panel,
        int targetRecipeId,
        string targetFoodName)
    {
        var outputs = panel.m_OutputInstances;
        if (outputs == null || outputs.Count == 0)
        {
            return null;
        }

        string normalizedTarget = string.IsNullOrWhiteSpace(targetFoodName)
            ? string.Empty
            : targetFoodName.Replace(" ", string.Empty);
        WorkSceneCookingSelectionPannel.MatchedCookCombo? byName = null;

        for (int i = 0; i < outputs.Count; i++)
        {
            var combo = outputs[i];
            if (combo == null || combo.Recipe == null)
            {
                continue;
            }

            if (targetRecipeId >= 0 && combo.Recipe.Id == targetRecipeId)
            {
                return combo;
            }

            if (byName == null && !string.IsNullOrEmpty(normalizedTarget))
            {
                string foodName = NightSessionCache.getCachedSellableName(combo.Recipe.Food);
                if (!string.IsNullOrEmpty(foodName) &&
                    string.Equals(foodName.Replace(" ", string.Empty), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    byName = combo;
                }
            }
        }

        return byName ?? outputs[0];
    }

    // 음료 보관함 목록에서 지정 음료 ID(폴백: 이름)에 해당하는 실물 Sellable을 찾는다.
    private static Sellable? findTargetBeverage(WorkSceneStoragePannel panel, PlannedAction action)
    {
        var bevs = panel.m_Beverages;
        if (bevs == null)
        {
            return null;
        }

        Sellable? byName = null;
        for (int i = 0; i < bevs.Count; i++)
        {
            var pair = bevs[i];
            if (pair.Key == null || pair.Value <= 0)
            {
                continue;
            }

            if (action.beverageId >= 0 && pair.Key.Id == action.beverageId)
            {
                return pair.Key;
            }

            if (byName == null && !string.IsNullOrEmpty(action.beverageName))
            {
                string name = NightSessionCache.getCachedSellableName(pair.Key);
                if (string.Equals(name, action.beverageName, StringComparison.OrdinalIgnoreCase))
                {
                    byName = pair.Key;
                }
            }
        }

        return byName;
    }

    // 폐기 대상 행동과 일치하는 트레이 내 음식 실물 참조를 찾는다.
    private static Sellable? findTrayFoodForAction(PlannedAction action)
    {
        Sellable? matched = findTrayItem(Sellable.SellableType.Food, action.recipeId, action.recipeName);
        if (matched != null)
        {
            return matched;
        }

        // ID·이름 폴백으로도 찾지 못했다면 트레이의 첫 번째 음식이라도 찾아 데드락을 방지한다.
        IzakayaTray? trayMgr = IzakayaTray.Instance;
        if (trayMgr?.Tray?.Elements == null)
        {
            return null;
        }

        foreach (Sellable? item in trayMgr.Tray.Elements)
        {
            if (item != null && item.Type == Sellable.SellableType.Food)
            {
                return item;
            }
        }

        return null;
    }

    // IzakayaTray에서 종류와 ID(폴백: 이름)가 일치하는 실물 Sellable 참조를 찾는다.
    private static Sellable? findTrayItem(Sellable.SellableType sellableType, int targetId, string targetName)
    {
        IzakayaTray? trayMgr = IzakayaTray.Instance;
        if (trayMgr == null || trayMgr.Tray == null || trayMgr.Tray.Elements == null)
        {
            return null;
        }

        Sellable? byName = null;
        foreach (Sellable? item in trayMgr.Tray.Elements)
        {
            if (item == null || item.Type != sellableType)
            {
                continue;
            }

            if (targetId >= 0 && item.Id == targetId)
            {
                return item;
            }

            if (byName == null && !string.IsNullOrEmpty(targetName))
            {
                string name = NightSessionCache.getCachedSellableName(item);
                if (string.Equals(name, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    byName = item;
                }
            }
        }

        return byName;
    }

    // 정적 수직 그리드 스크롤 그룹에서 대상 항목을 화면에 맞춘 뒤 UIElementCluster와 UIButtonSimple 참조를 추출한다.
    private static bool tryResolveScrollElementUi<T>(
        StaticVerticalGridScrollListUILogicalGroupT<T, UIElementCluster, UIButtonSimple>? group,
        T targetValue,
        Func<T, bool> predicate,
        out UIElementCluster? cluster,
        out UIButtonSimple? button)
    {
        cluster = null;
        button = null;
        if (group == null)
        {
            return false;
        }

        bool canConvertPredicate = !typeof(T).IsValueType &&
                                   !typeof(T).Name.StartsWith("KeyValuePair", StringComparison.Ordinal);
        if (canConvertPredicate)
        {
            try
            {
                var il2cppPred = DelegateSupport.ConvertDelegate<Il2CppSystem.Predicate<T>>(predicate);
                var info = group.MoveToAndGetInternal(il2cppPred);
                if (info != null)
                {
                    cluster = info.ElementComponent;
                    button = info.ElementUIComponent;
                    if (cluster != null || button != null)
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.log?.LogWarning($"스크롤 슬롯 1차 조회 오류({typeof(T).Name}): {ex.Message}");
            }
        }

        try
        {
            group.MoveToAndSelect(targetValue);
            GameObject? selectedGo = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selectedGo != null)
            {
                cluster = selectedGo.GetComponent<UIElementCluster>();
                button = selectedGo.GetComponent<UIButtonSimple>();
                return cluster != null || button != null;
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"스크롤 슬롯 2차 폴백 오류({typeof(T).Name}): {ex.Message}");
        }

        return false;
    }

    // UIButtonSimple의 확정 입력(CallSubmitAction 또는 SubmitExtern)을 안전하게 호출한다.
    private static void submitButtonSafely(UIButtonSimple button, bool preferCallSubmit)
    {
        if (preferCallSubmit)
        {
            try
            {
                button.CallSubmitAction();
                return;
            }
            catch
            {
                button.SubmitExtern();
                return;
            }
        }

        try
        {
            button.SubmitExtern();
        }
        catch
        {
            button.CallSubmitAction();
        }
    }

    // 던지기 서빙 대상 선택 패널에서 목표 좌석 번호에 해당하는 버튼을 찾아 클릭한다.
    public static bool executeThrowDeliverSelect(
        WorkSceneThrowDeliverPanel panel,
        int targetDeskCode,
        out string logMessage)
    {
        try
        {
            var group = panel.m_Group;
            if (group == null)
            {
                logMessage = $"던지기 패널 논리 그룹(m_Group) 없음 (#{targetDeskCode})";
                closeBasePanelSafely(panel);
                return false;
            }

            var values = group.ChildrenValues;
            var units = group.ChildrenUIUnits;
            int matchedIndex = -1;
            UIButtonSimple? targetBtn = null;

            if (values != null && units != null)
            {
                int count = group.Count;
                for (int i = 0; i < count; i++)
                {
                    if (values[i] == targetDeskCode)
                    {
                        matchedIndex = i;
                        targetBtn = units[i]?.TryCast<UIButtonSimple>();
                        break;
                    }
                }
            }

            if (targetBtn == null && matchedIndex >= 0)
            {
                group.EnterGroupByIndex(matchedIndex);
                GameObject? selectedGo = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                if (selectedGo != null)
                {
                    targetBtn = selectedGo.GetComponent<UIButtonSimple>();
                }
            }

            if (targetBtn == null)
            {
                logMessage = $"던지기 패널에서 좌석 #{targetDeskCode} 버튼을 찾지 못함";
                closeBasePanelSafely(panel);
                return false;
            }

            submitButtonSafely(targetBtn, preferCallSubmit: true);
            logMessage = $"던지기 대상 좌석 #{targetDeskCode} 선택 완료";
            return true;
        }
        catch (Exception ex)
        {
            logMessage = $"던지기 대상 선택 오류: {ex.Message}";
            closeBasePanelSafely(panel);
            return false;
        }
    }

    // 정상 완료된 패널을 ClosePanel()로 닫아 OnPanelClose 완료 커밋 훅이 정상 실행되도록 한다.
    public static void closePanelNormally(UIPanelBaseImpl? panel)
    {
        if (panel == null)
        {
            return;
        }

        try
        {
            if (panel.IsPanelOpened)
            {
                panel.ClosePanel();
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"정상 패널 닫기 처리 오류: {ex.Message}");
        }
    }

    // UIPanelExtern 계열 패널의 오류·취소 중단 시 CloseExternPanel 및 ClosePanel로 안전하게 닫는다.
    public static void closePanelSafely(UIPanelExtern? panel)
    {
        if (panel == null)
        {
            return;
        }

        try
        {
            if (panel.IsPanelOpened)
            {
                panel.CloseExternPanel();
            }

            if (panel.IsPanelOpened)
            {
                panel.ClosePanel();
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"패널 닫기 처리 오류: {ex.Message}");
        }
    }

    // 일반 UIPanelBaseImpl 계열 패널이 열려 있으면 ClosePanel로 안전하게 닫는다.
    public static void closeBasePanelSafely(UIPanelBaseImpl? panel)
    {
        if (panel == null)
        {
            return;
        }

        try
        {
            if (panel.IsPanelOpened)
            {
                panel.ClosePanel();
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"기본 패널 닫기 처리 오류: {ex.Message}");
        }
    }
}
