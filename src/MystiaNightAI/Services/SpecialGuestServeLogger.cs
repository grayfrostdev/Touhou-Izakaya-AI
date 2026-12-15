using System;
using System.Collections.Generic;
using GameData.Core.Collections;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MystiaNightAI.AI;
using NightScene.CookingUtility;
using NightScene.GuestManagementUtility;

namespace MystiaNightAI.Services;

// 희귀손님 주문·음식/추가재료/음료 태그 조합·조리결과(암흑물질 포함)·대접결과를 Harmony 후킹으로 수집해 로그에 기록한다.
public static class SpecialGuestServeLogger
{
    // Evaluate 시점에 캡처해 PostEvaluation/LackMoneyEvaluate까지 전달하는 대접 스냅샷 모델
    private sealed class PendingServeContext
    {
        public int deskCode { get; set; } = -1;
        public string guestName { get; set; } = string.Empty;
        public string orderSummary { get; set; } = string.Empty;
        public string foodSummary { get; set; } = string.Empty;
        public string beverageSummary { get; set; } = string.Empty;
    }

    // 희귀손님용 조리 시작 시 기구 인덱스별로 저장해 두는 조리 추적 모델
    private sealed class PendingCookContext
    {
        public int deskCode { get; set; } = -1;
        public string guestName { get; set; } = string.Empty;
        public string orderSummary { get; set; } = string.Empty;
        public string recipeName { get; set; } = string.Empty;
        public List<string> extraIngredientNames { get; set; } = new();
    }

    private const string harmonyId = "com.touhouizakaya.nightai.specialguestservelogger";

    private static readonly Dictionary<IntPtr, PendingServeContext> pendingByControllerPtr = new();
    private static readonly Dictionary<int, PendingCookContext> pendingCookByCookerIndex = new();
    private static Harmony? harmonyInstance;

    // Harmony 패치를 1회 등록해 희귀손님 평가·예산 부족·조리 완료 이벤트를 후킹한다.
    public static void installPatches()
    {
        if (harmonyInstance != null)
        {
            return;
        }

        try
        {
            harmonyInstance = new Harmony(harmonyId);
            harmonyInstance.PatchAll(typeof(SpecialGuestServeLogger));
            Plugin.log?.LogInfo("[희귀손님대접] 평가·조리 결과 로그 패치 등록 완료");
        }
        catch (Exception ex)
        {
            Plugin.log?.LogError($"[희귀손님대접] Harmony 패치 등록 실패:\n{ex}");
        }
    }

    // 핫 리로드 또는 플러그인 종료 시 등록된 Harmony 패치를 모두 해제하고 임시 캐시를 비운다.
    public static void uninstallPatches()
    {
        try
        {
            harmonyInstance?.UnpatchSelf();
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[희귀손님대접] Harmony 패치 해제 오류: {ex.Message}");
        }
        finally
        {
            harmonyInstance = null;
            reset();
        }
    }

    // 밤 영업 종료/재시작 시 임시 캐시된 평가·조리 컨텍스트를 초기화한다.
    public static void reset()
    {
        pendingByControllerPtr.Clear();
        pendingCookByCookerIndex.Clear();
    }

    // AI가 희귀손님 대상 조리를 시작할 때 기구 인덱스와 주문·음식 조합을 연결해 둔다.
    public static void recordSpecialCookStart(
        int cookerGridIndex,
        int deskCode,
        string recipeName,
        IReadOnlyList<string>? extraIngredientNames)
    {
        if (cookerGridIndex < 0 || deskCode < 0)
        {
            return;
        }

        SpecialGuestsController? special = findSpecialGuestByDesk(deskCode);
        if (special == null)
        {
            pendingCookByCookerIndex.Remove(cookerGridIndex);
            return;
        }

        GuestsManager.OrderBase? order = NightSessionCache.safeCall(() => special.PeekOrders());
        pendingCookByCookerIndex[cookerGridIndex] = new PendingCookContext
        {
            deskCode = deskCode,
            guestName = NightSessionCache.safeText(() => special.OnGetGuestName(), $"희귀손님#{deskCode}"),
            orderSummary = formatOrderSummary(order),
            recipeName = recipeName ?? string.Empty,
            extraIngredientNames = extraIngredientNames != null ? new List<string>(extraIngredientNames) : new List<string>()
        };
    }

    // 조리 패널에서 암흑물질 출고가 사전 차단되었을 때 희귀손님 대상이면 조리결과 로그로 남긴다.
    public static void logDarkMatterBlocked(
        int deskCode,
        string recipeName,
        IReadOnlyList<string>? extraIngredientNames)
    {
        if (deskCode < 0)
        {
            return;
        }

        SpecialGuestsController? special = findSpecialGuestByDesk(deskCode);
        if (special == null)
        {
            return;
        }

        string guestName = NightSessionCache.safeText(() => special.OnGetGuestName(), $"희귀손님#{deskCode}");
        GuestsManager.OrderBase? order = NightSessionCache.safeCall(() => special.PeekOrders());
        string orderSummary = formatOrderSummary(order);
        string comboText = formatComboWithExtras(recipeName, extraIngredientNames);

        Plugin.log?.LogInfo(
            $"[희귀손님조리] #{deskCode} {guestName} | 주문: {orderSummary} | 조합: {comboText} | 조리결과: 암흑물질(사전차단)");
    }

    // CookController.FinishCooking() 직후 희귀손님용 조리 결과(정상 완성 또는 암흑물질)를 로그로 출력한다.
    [HarmonyPatch(typeof(CookController), nameof(CookController.FinishCooking))]
    [HarmonyPostfix]
    private static void onFinishCookingPostfix(CookController __instance)
    {
        try
        {
            if (__instance == null)
            {
                return;
            }

            int gridIndex = __instance.GridIndex;
            Sellable? result = __instance.Result;
            bool isDark = isDarkMatterSellable(result);

            if (pendingCookByCookerIndex.TryGetValue(gridIndex, out PendingCookContext? cookCtx))
            {
                pendingCookByCookerIndex.Remove(gridIndex);

                string comboText = formatComboWithExtras(cookCtx.recipeName, cookCtx.extraIngredientNames);
                string resultText = formatCookResult(result, isDark);
                Plugin.log?.LogInfo(
                    $"[희귀손님조리] #{cookCtx.deskCode} {cookCtx.guestName} | 주문: {cookCtx.orderSummary} | 조합: {comboText} | 조리결과: {resultText}");
                return;
            }

            // 수동 조리 등 AI 예약 없이 암흑물질이 생성된 경우도 누락 없이 기록한다.
            if (isDark)
            {
                string chosenName = __instance.ChosenRecipe != null
                    ? NightSessionCache.getCachedSellableName(__instance.ChosenRecipe.Food)
                    : "알수없음";
                List<string> modNames = resolveModifierIngredientNames(result?.Modifier);
                string comboText = formatComboWithExtras(chosenName, modNames);
                string resultText = formatCookResult(result, true);
                Plugin.log?.LogInfo(
                    $"[조리결과] 기구[{gridIndex}] | 조합: {comboText} | 조리결과: {resultText}");
            }
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[희귀손님조리] FinishCooking 로그 오류: {ex.Message}");
        }
    }

    // GuestGroupController.Evaluate() 직후 희귀손님의 주문과 실제 제공된 음식·음료 조합을 캡처한다.
    [HarmonyPatch(typeof(GuestGroupController), nameof(GuestGroupController.Evaluate))]
    [HarmonyPostfix]
    private static void onEvaluatePostfix(GuestGroupController __instance)
    {
        try
        {
            SpecialGuestsController? special = tryAsSpecialGuest(__instance);
            if (special == null)
            {
                return;
            }

            pendingByControllerPtr[special.Pointer] = captureContext(special);
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[희귀손님대접] Evaluate 캡처 오류: {ex.Message}");
        }
    }

    // SpecialGuestsController.PostEvaluation() 진입 시 주문·음식/추가재료/태그·음료/태그·요리 결과를 로그로 출력한다.
    [HarmonyPatch(typeof(SpecialGuestsController), nameof(SpecialGuestsController.PostEvaluation))]
    [HarmonyPrefix]
    private static void onSpecialPostEvaluationPrefix(
        SpecialGuestsController __instance,
        GuestGroupController.EvaluationResult evaluationType)
    {
        try
        {
            if (__instance == null)
            {
                return;
            }

            PendingServeContext ctx = takeOrCaptureContext(__instance);
            string evalLabel = formatEvaluationLabel(evaluationType);
            writeServeLog(ctx, evalLabel);
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[희귀손님대접] PostEvaluation 로그 오류: {ex.Message}");
        }
    }

    // GuestsManager.LackMoneyEvaluate() 진입 시 희귀손님의 예산 부족 결과를 로그로 출력한다.
    [HarmonyPatch(typeof(GuestsManager), nameof(GuestsManager.LackMoneyEvaluate))]
    [HarmonyPrefix]
    private static void onLackMoneyEvaluatePrefix(GuestGroupController toEvaluate)
    {
        try
        {
            SpecialGuestsController? special = tryAsSpecialGuest(toEvaluate);
            if (special == null)
            {
                return;
            }

            PendingServeContext ctx = takeOrCaptureContext(special);
            writeServeLog(ctx, "예산부족");
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[희귀손님대접] LackMoneyEvaluate 로그 오류: {ex.Message}");
        }
    }

    // 캡처된 대접 컨텍스트와 최종 평가 결과를 한 줄 로그로 출력한다.
    private static void writeServeLog(PendingServeContext ctx, string resultLabel)
    {
        Plugin.log?.LogInfo(
            $"[희귀손님대접] #{ctx.deskCode} {ctx.guestName} | 주문: {ctx.orderSummary} | {ctx.foodSummary} | {ctx.beverageSummary} | 결과: {resultLabel}");
    }

    // Evaluate 시점에 캡처해 둔 컨텍스트를 꺼내거나, 없으면 현재 상태에서 즉시 캡처한다.
    private static PendingServeContext takeOrCaptureContext(SpecialGuestsController special)
    {
        if (pendingByControllerPtr.TryGetValue(special.Pointer, out PendingServeContext? ctx))
        {
            pendingByControllerPtr.Remove(special.Pointer);
            return ctx;
        }

        return captureContext(special);
    }

    // 좌석 번호로 현재 착석 중인 희귀손님 컨트롤러를 조회한다.
    private static SpecialGuestsController? findSpecialGuestByDesk(int deskCode)
    {
        if (!GuestsManager.hasInstance || GuestsManager.Instance == null)
        {
            return null;
        }

        var deskDict = GuestsManager.Instance.AllGuestsControllersInDesk;
        if (deskDict == null || !deskDict.ContainsKey(deskCode))
        {
            return null;
        }

        return tryAsSpecialGuest(deskDict[deskCode]);
    }

    // GuestGroupController가 희귀손님 컨트롤러인지 안전하게 변환해 반환한다.
    private static SpecialGuestsController? tryAsSpecialGuest(GuestGroupController? controller)
    {
        return controller != null ? controller.TryCast<SpecialGuestsController>() : null;
    }

    // 현재 희귀손님 컨트롤러에서 주문(음식·음료 요구 태그)과 제공된 음식·음료 정보를 추출한다.
    private static PendingServeContext captureContext(SpecialGuestsController special)
    {
        int deskCode = special.DeskCode;
        string guestName = NightSessionCache.safeText(() => special.OnGetGuestName(), $"희귀손님#{deskCode}");
        GuestsManager.OrderBase? order = NightSessionCache.safeCall(() => special.PeekOrders());

        return new PendingServeContext
        {
            deskCode = deskCode,
            guestName = guestName,
            orderSummary = formatOrderSummary(order),
            foodSummary = formatFoodSummary(order?.ServFood),
            beverageSummary = formatBeverageSummary(order?.ServBeverage)
        };
    }

    // 주문 객체(SpecialOrder 우선)에서 요구 음식 태그와 요구 음료 태그를 문자열로 포맷한다.
    private static string formatOrderSummary(GuestsManager.OrderBase? order)
    {
        if (order == null)
        {
            return "주문정보없음";
        }

        GuestsManager.SpecialOrder? specialOrder = order.TryCast<GuestsManager.SpecialOrder>();
        int foodReq = specialOrder != null ? specialOrder.RequestFoodTag : order.foodRequest;
        int bevReq = specialOrder != null ? specialOrder.RequestBeverageTag : order.beverageRequest;

        return $"음식={formatFoodTag(foodReq)}, 음료={formatBevTag(bevReq)}";
    }

    // 제공된 음식(음식명 + 추가재료 + 붙은 태그)을 문자열로 포맷한다.
    private static string formatFoodSummary(Sellable? food)
    {
        if (food == null)
        {
            return "음식=미제공";
        }

        string foodName = NightSessionCache.getCachedSellableName(food);
        List<string> modifierNames = resolveModifierIngredientNames(food.Modifier);
        List<string> foodTags = NightSessionCache.resolveFoodTags(food.Tags);

        string modPart = modifierNames.Count > 0
            ? $" + [{string.Join(", ", modifierNames)}]"
            : string.Empty;
        string tagPart = foodTags.Count > 0
            ? string.Join(", ", foodTags)
            : "없음";

        return $"음식={foodName}{modPart} (태그: {tagPart})";
    }

    // 제공된 음료(음료명 + 붙은 태그)를 문자열로 포맷한다.
    private static string formatBeverageSummary(Sellable? bev)
    {
        if (bev == null)
        {
            return "음료=미제공";
        }

        string bevName = NightSessionCache.getCachedSellableName(bev);
        List<string> bevTags = NightSessionCache.resolveBevTags(bev.Tags);
        string tagPart = bevTags.Count > 0
            ? string.Join(", ", bevTags)
            : "없음";

        return $"음료={bevName} (태그: {tagPart})";
    }

    // 조리 완료 결과물(정상 완성 vs 암흑물질, 완성음식명, 붙은 태그)을 문자열로 포맷한다.
    private static string formatCookResult(Sellable? result, bool isDark)
    {
        if (result == null)
        {
            return isDark ? "암흑물질" : "결과없음";
        }

        string resultName = NightSessionCache.getCachedSellableName(result);
        List<string> tags = NightSessionCache.resolveFoodTags(result.Tags);
        string tagPart = tags.Count > 0 ? string.Join(", ", tags) : "없음";
        string status = isDark ? "암흑물질" : "완성";

        return $"{status} -> {resultName} (태그: {tagPart})";
    }

    // 레시피명과 추가재료 목록을 '레시피명 + [재료1, 재료2]' 형식으로 조합한다.
    private static string formatComboWithExtras(string? recipeName, IReadOnlyList<string>? extraIngredientNames)
    {
        string baseName = string.IsNullOrWhiteSpace(recipeName) ? "알수없음" : recipeName;
        if (extraIngredientNames == null || extraIngredientNames.Count == 0)
        {
            return baseName;
        }

        return $"{baseName} + [{string.Join(", ", extraIngredientNames)}]";
    }

    // 완성물(Sellable)이 암흑물질(어둠의 요리, 태그 -4 또는 명칭 매칭)인지 판별한다.
    private static bool isDarkMatterSellable(Sellable? sellable)
    {
        if (sellable == null)
        {
            return false;
        }

        Il2CppStructArray<int>? tags = sellable.Tags;
        if (tags != null)
        {
            for (int i = 0; i < tags.Length; i++)
            {
                if (tags[i] == RecipeAndBeverageOptimizer.tagDarkFood)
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

    // Sellable.Modifier 배열의 재료 ID를 한국어 재료명 목록으로 변환한다.
    private static List<string> resolveModifierIngredientNames(Il2CppStructArray<int>? modifiers)
    {
        List<string> names = new();
        if (modifiers == null || modifiers.Length == 0)
        {
            return names;
        }

        for (int i = 0; i < modifiers.Length; i++)
        {
            int ingId = modifiers[i];
            if (ingId < 0)
            {
                continue;
            }

            names.Add(NightSessionCache.getOrLoadIngredientMeta(ingId).name);
        }

        return names;
    }

    // EvaluationResult 열거값을 게임 내 표기 색상/의미가 드러나는 한국어 라벨로 변환한다.
    private static string formatEvaluationLabel(GuestGroupController.EvaluationResult evalResult)
    {
        return evalResult switch
        {
            GuestGroupController.EvaluationResult.ExGood => "ExGood(분홍/최고)",
            GuestGroupController.EvaluationResult.Good => "Good(주황/만족)",
            GuestGroupController.EvaluationResult.Normal => "Normal(초록/보통)",
            GuestGroupController.EvaluationResult.Bad => "Bad(파랑/불만)",
            GuestGroupController.EvaluationResult.Exbad => "Exbad(어둠/최악)",
            _ => evalResult.ToString()
        };
    }

    // 음식 요구 태그 ID를 태그명 문자열로 변환한다.
    private static string formatFoodTag(int tagId)
    {
        if (tagId == int.MinValue)
        {
            return "없음";
        }

        string resolved = NightSessionCache.resolveSingleFoodTag(tagId);
        return string.IsNullOrWhiteSpace(resolved) ? $"#{tagId}" : resolved;
    }

    // 음료 요구 태그 ID를 태그명 문자열로 변환한다.
    private static string formatBevTag(int tagId)
    {
        if (tagId == int.MinValue)
        {
            return "없음";
        }

        string resolved = NightSessionCache.resolveSingleBevTag(tagId);
        return string.IsNullOrWhiteSpace(resolved) ? $"#{tagId}" : resolved;
    }
}
