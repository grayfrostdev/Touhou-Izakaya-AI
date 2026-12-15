using System;
using System.Collections.Generic;
using MystiaNightAI.Models;

namespace MystiaNightAI.AI;

// 주문 조건, 선호/기피 태그, 유행, 예산, 재고 비용, 조리 시간을 반영해 최적의 요리·추가재료·음료를 선정한다.
public static class RecipeAndBeverageOptimizer
{
    public const int tagFull = 9;          // 배부름 (총 재료 4개 이상 시 강제 부여)
    public const int tagLarge = -1;        // 대량
    public const int tagCheap = -2;        // 저가
    public const int tagExpensive = -3;    // 고가
    public const int tagDarkFood = -4;     // 어둠의 요리 (암흑물질)
    public const int tagPopular = -20;     // 인기 있음 (오늘의 유행 태그 포함 시 동적 부여)
    public const int tagUnpopular = -21;   // 인기 없음 (오늘의 비인기 태그 포함 시 동적 부여)
    public const int bevTagNonAlcohol = -1; // 무알콜 (도수 태그 0/1/2 미보유 시)
    public const int bevTagCheap = -2;      // 저렴함
    public const int bevTagExpensive = -3;  // 비쌈
    public const int bevTagLowAlcohol = 0;  // 도수 낮음
    public const int bevTagMidAlcohol = 1;  // 도수 보통
    public const int bevTagHighAlcohol = 2; // 도수 높음
    public const int foodCheapMaxPrice = 30;
    public const int foodExpensiveMinPrice = 100;
    public const int bevCheapMaxPrice = 20;
    public const int bevExpensiveMinPrice = 60;
    public const int maxTotalIngredients = 5;

    // 음료의 정적 태그, 가격, 오늘의 유행/비인기 규칙을 바탕으로 동적 태그(-1/-2/-3/-20/-21)가 반영된 최종 태그 목록을 생성한다.
    public static List<int> buildEffectiveBeverageTagIds(
        List<int> baseTagIds,
        int price,
        IEnumerable<int>? popLikeTagIds = null,
        IEnumerable<int>? popHateTagIds = null)
    {
        List<int> effective = new(baseTagIds.Count + 4);
        HashSet<int> seen = new();
        bool hasAlcoholTag = false;
        bool hasPriceTag = false;

        foreach (int tag in baseTagIds)
        {
            if (seen.Add(tag))
            {
                effective.Add(tag);
            }

            if (tag == bevTagLowAlcohol || tag == bevTagMidAlcohol || tag == bevTagHighAlcohol)
            {
                hasAlcoholTag = true;
            }
            else if (tag == bevTagCheap || tag == bevTagExpensive)
            {
                hasPriceTag = true;
            }
        }

        // 알콜 도수 태그(0/1/2)가 하나도 없으면 무알콜(-1) 동적 태그를 부여한다.
        if (!hasAlcoholTag && seen.Add(bevTagNonAlcohol))
        {
            effective.Add(bevTagNonAlcohol);
        }

        // 게임 PriceTag가 비어 있더라도 가격 기준으로 저렴함(-2)/비쌈(-3)을 보조 판정한다.
        if (!hasPriceTag && price > 0)
        {
            if (price <= bevCheapMaxPrice && seen.Add(bevTagCheap))
            {
                effective.Add(bevTagCheap);
            }
            else if (price >= bevExpensiveMinPrice && seen.Add(bevTagExpensive))
            {
                effective.Add(bevTagExpensive);
            }
        }

        // 오늘의 유행/비인기 음료 태그와 일치하면 인기 있음(-20)/인기 없음(-21) 동적 태그를 부여한다.
        appendPopularityDynamicTags(effective, seen, popLikeTagIds, popHateTagIds);

        return effective;
    }

    // 음료 태그 목록과 가격이 요구 태그(음수 동적 태그 -1 무알콜/-2 저렴함/-3 비쌈 포함)를 충족하는지 판별한다.
    public static bool matchesBeverageTag(List<int> baseTagIds, int price, int requiredTagId)
    {
        if (requiredTagId == bevTagNonAlcohol)
        {
            if (baseTagIds.Contains(bevTagNonAlcohol))
            {
                return true;
            }

            return !baseTagIds.Contains(bevTagLowAlcohol) &&
                   !baseTagIds.Contains(bevTagMidAlcohol) &&
                   !baseTagIds.Contains(bevTagHighAlcohol);
        }

        if (requiredTagId == bevTagCheap)
        {
            return baseTagIds.Contains(bevTagCheap) ||
                   (!baseTagIds.Contains(bevTagExpensive) && price > 0 && price <= bevCheapMaxPrice);
        }

        if (requiredTagId == bevTagExpensive)
        {
            return baseTagIds.Contains(bevTagExpensive) ||
                   (!baseTagIds.Contains(bevTagCheap) && price >= bevExpensiveMinPrice);
        }

        return baseTagIds.Contains(requiredTagId);
    }

    // 주문 필수 음료 태그가 유효한지 판별한다. (음수 동적 태그 -1 무알콜/-2 저렴함/-3 비쌈 포함)
    public static bool hasRequiredBeverageTag(int requiredTagId, string? requestBeverageText = null)
    {
        if (requiredTagId >= 0)
        {
            return true;
        }

        if (requiredTagId == bevTagCheap || requiredTagId == bevTagExpensive)
        {
            return true;
        }

        return requiredTagId == bevTagNonAlcohol && !string.IsNullOrWhiteSpace(requestBeverageText);
    }

    // 주문 필수 음식 태그가 유효한지 판별한다. (음수 동적 태그 -3 고가/-2 저가/-1 대량 포함)
    public static bool hasRequiredFoodTag(int requiredTagId, string? requestFoodText = null)
    {
        if (requiredTagId >= 0)
        {
            return true;
        }

        if (requiredTagId == tagCheap || requiredTagId == tagExpensive)
        {
            return true;
        }

        return requiredTagId == tagLarge && !string.IsNullOrWhiteSpace(requestFoodText);
    }

    // 기본 재료와 추가 재료를 합산한 총 투입 재료 수를 계산한다.
    public static int getTotalIngredientCount(RecipeSnapshot recipe, List<StockItemSnapshot> extras)
    {
        int baseCount = Math.Max(recipe.ingredientCount, recipe.ingredientIds.Count);
        return baseCount + extras.Count;
    }

    // 총 재료 5슬롯 초과, 추가 재료의 요리 금지 태그(BanTags) 충돌, 또는 4개+ 강제 '배부름' 금지 충돌 여부를 판별한다.
    public static bool hasBannedExtraTag(RecipeSnapshot recipe, List<StockItemSnapshot> extras)
    {
        int totalIngredients = getTotalIngredientCount(recipe, extras);
        if (totalIngredients > maxTotalIngredients)
        {
            return true;
        }

        if (recipe.foodBanTagIds.Count == 0)
        {
            return false;
        }

        HashSet<int> banSet = new(recipe.foodBanTagIds);
        if (totalIngredients >= 4 && banSet.Contains(tagFull))
        {
            return true;
        }

        foreach (StockItemSnapshot extra in extras)
        {
            if (containsAny(extra.tagIds, banSet))
            {
                return true;
            }
        }

        return false;
    }

    // 기본 레시피 태그 + 추가 재료 태그 + 강제/가격/유행·비인기 동적 태그 - 금지 태그 + 태그 우선순위 규칙을 반영해 최종 태그 목록을 시뮬레이션한다.
    public static List<int> simulateFinalFoodTags(
        RecipeSnapshot recipe,
        List<StockItemSnapshot> extras,
        Dictionary<int, List<int>> tagRules,
        IEnumerable<int>? popLikeTagIds = null,
        IEnumerable<int>? popHateTagIds = null)
    {
        HashSet<int> banSet = new(recipe.foodBanTagIds);
        List<int> rawTags = new();
        HashSet<int> seen = new();

        foreach (int tag in recipe.foodTagIds)
        {
            if (tag != tagDarkFood && !banSet.Contains(tag) && seen.Add(tag))
            {
                rawTags.Add(tag);
            }
        }

        foreach (StockItemSnapshot extra in extras)
        {
            foreach (int tag in extra.tagIds)
            {
                if (tag != tagDarkFood && !banSet.Contains(tag) && seen.Add(tag))
                {
                    rawTags.Add(tag);
                }
            }
        }

        // 재료가 총 4개 이상 투입되면 '배부름'(ID 9), 5개 이상이면 '대량'(ID -1) 태그가 강제로 부여된다.
        int totalIngredients = getTotalIngredientCount(recipe, extras);
        if (totalIngredients >= 4 && !banSet.Contains(tagFull) && seen.Add(tagFull))
        {
            rawTags.Add(tagFull);
        }

        if (totalIngredients >= maxTotalIngredients && !banSet.Contains(tagLarge) && seen.Add(tagLarge))
        {
            rawTags.Add(tagLarge);
        }

        // 기본 레시피 가격과 추가 재료 가격 합산에 따라 동적 가격 태그(-2 저가 / -3 고가)를 보정한다.
        int extraPrice = 0;
        foreach (StockItemSnapshot extra in extras)
        {
            extraPrice += Math.Max(0, extra.price);
        }
        int estimatedPrice = Math.Max(0, recipe.basePrice) + extraPrice;
        if (estimatedPrice > 0)
        {
            if (estimatedPrice <= foodCheapMaxPrice)
            {
                if (!banSet.Contains(tagCheap) && seen.Add(tagCheap))
                {
                    rawTags.Add(tagCheap);
                }
                rawTags.Remove(tagExpensive);
            }
            else if (estimatedPrice >= foodExpensiveMinPrice)
            {
                if (!banSet.Contains(tagExpensive) && seen.Add(tagExpensive))
                {
                    rawTags.Add(tagExpensive);
                }
                rawTags.Remove(tagCheap);
            }
            else
            {
                rawTags.Remove(tagCheap);
                rawTags.Remove(tagExpensive);
            }
        }

        // DataBaseCore.TagRules에 따라 상위 태그가 존재하면 충돌하는 하위 태그를 제거한다.
        HashSet<int> suppressed = new();
        foreach (int tag in rawTags)
        {
            if (tagRules.TryGetValue(tag, out List<int>? weakTags))
            {
                foreach (int weak in weakTags)
                {
                    if (weak != tag)
                    {
                        suppressed.Add(weak);
                    }
                }
            }
        }

        List<int> finalTags = new();
        HashSet<int> finalSeen = new();
        foreach (int tag in rawTags)
        {
            if (!suppressed.Contains(tag) && finalSeen.Add(tag))
            {
                finalTags.Add(tag);
            }
        }

        // 오늘의 유행/비인기 음식 태그와 최종 태그가 일치하면 인기 있음(-20)/인기 없음(-21) 동적 태그를 부여한다.
        appendPopularityDynamicTags(finalTags, finalSeen, popLikeTagIds, popHateTagIds);

        return finalTags;
    }

    // 최종 태그 목록이 오늘의 유행/비인기 태그와 겹치면 인기 있음(-20)/인기 없음(-21) 동적 태그를 추가한다.
    private static void appendPopularityDynamicTags(
        List<int> targetTags,
        HashSet<int> targetSeen,
        IEnumerable<int>? popLikeTagIds,
        IEnumerable<int>? popHateTagIds)
    {
        if (popLikeTagIds != null)
        {
            foreach (int popTag in popLikeTagIds)
            {
                if (targetSeen.Contains(popTag))
                {
                    if (targetSeen.Add(tagPopular))
                    {
                        targetTags.Add(tagPopular);
                    }
                    break;
                }
            }
        }

        if (popHateTagIds != null)
        {
            foreach (int popTag in popHateTagIds)
            {
                if (targetSeen.Contains(popTag))
                {
                    if (targetSeen.Add(tagUnpopular))
                    {
                        targetTags.Add(tagUnpopular);
                    }
                    break;
                }
            }
        }
    }

    // 손님의 목표 예산 상한을 계산한다. (정보가 없으면 int.MaxValue로 제한 없음 처리)
    public static int computeEffectiveBudget(GuestSnapshot guest)
    {
        int baseMax = Math.Max(guest.maxFund, guest.baseFund) + Math.Max(0, guest.extraFund);
        return baseMax > 0 ? baseMax : int.MaxValue;
    }

    // 특수 손님 주문에 대해 필수 태그 충족, 선호 태그 최대화, 기피 태그 회피, 예산·재고 균형을 만족하는 최적 요리 조합을 찾는다.
    public static FoodPlanCandidate? selectBestFoodPlanForSpecial(
        NightStateSnapshot snapshot,
        GuestSnapshot guest,
        BusyLevel busyLevel,
        int reservedBeveragePrice,
        HashSet<string>? excludedFoodNames = null)
    {
        if (guest.currentOrder == null)
        {
            return null;
        }

        int requiredTag = guest.currentOrder.requestFoodIdOrTag;
        bool hasReqTag = hasRequiredFoodTag(requiredTag, guest.currentOrder.requestFoodText);
        bool isFreeOrder = guest.currentOrder.isFreeOrder;
        int effectiveBudget = computeEffectiveBudget(guest);
        int maxExtraSlots = IngredientPolicyEvaluator.getMaxExtraIngredientSlots(guest, busyLevel);

        HashSet<int> hateTags = new(guest.hateFoodTagIds);
        HashSet<int> likeTags = new(guest.likeFoodTagIds);
        HashSet<int> popLikeTags = new(snapshot.popLikeFoodTagIds);
        HashSet<int> popHateTags = new(snapshot.popHateFoodTagIds);

        List<StockItemSnapshot> candidateExtras = filterCandidateExtras(
            snapshot.ingredients,
            requiredTag,
            hasReqTag,
            likeTags,
            hateTags,
            popLikeTags,
            popHateTags);

        FoodPlanCandidate? best = null;
        List<RecipeSnapshot> recipePool = snapshot.allRecipes.Count > 0 ? snapshot.allRecipes : snapshot.dailyRecipes;
        Dictionary<int, int> stockById = new(snapshot.ingredients.Count);
        foreach (StockItemSnapshot ing in snapshot.ingredients)
        {
            stockById[ing.id] = ing.count;
        }

        // 동적 계산 태그(-1/-2/-3/9/-20)는 재료 태그 목록에 직접 없어도 조합으로 생성될 수 있으므로 사전 가지치기에서 제외한다.
        bool canPruneByStaticReqTag = hasReqTag &&
                                      requiredTag >= 0 &&
                                      requiredTag != tagFull;
        HashSet<int> extraIdsProvidingReq = new();
        if (canPruneByStaticReqTag)
        {
            foreach (StockItemSnapshot ex in candidateExtras)
            {
                if (ex.tagIds.Contains(requiredTag))
                {
                    extraIdsProvidingReq.Add(ex.id);
                }
            }
        }

        foreach (RecipeSnapshot recipe in recipePool)
        {
            if (recipe.cookCount <= 0)
            {
                continue;
            }

            if (excludedFoodNames != null && excludedFoodNames.Contains(recipe.foodName))
            {
                continue;
            }

            if (!CookerRoleAllocator.hasUsableCookerType(snapshot.cookers, recipe.cookerTypeName, forSpecialGuest: true))
            {
                continue;
            }

            bool recipeHasReqTag = !canPruneByStaticReqTag || recipe.foodTagIds.Contains(requiredTag);
            if (!recipeHasReqTag && extraIdsProvidingReq.Count == 0)
            {
                continue;
            }

            bool hasIdleCooker = CookerRoleAllocator.findIdleCooker(
                snapshot.cookers,
                recipe.cookerTypeName,
                forSpecialGuest: true,
                forFeverBoost: false) != null;

            // 0개 추가 재료 조합 평가
            if (recipeHasReqTag)
            {
                best = pickBetterFoodPlan(best, evaluateSpecialFoodCandidate(
                    recipe,
                    new List<StockItemSnapshot>(),
                    stockById,
                    snapshot.tagRules,
                    requiredTag,
                    hasReqTag,
                    likeTags,
                    hateTags,
                    popLikeTags,
                    popHateTags,
                    effectiveBudget,
                    reservedBeveragePrice,
                    isFreeOrder,
                    hasIdleCooker));
            }

            if (maxExtraSlots >= 1)
            {
                for (int i = 0; i < candidateExtras.Count; i++)
                {
                    bool firstHelpsReq = recipeHasReqTag || extraIdsProvidingReq.Contains(candidateExtras[i].id);
                    if (firstHelpsReq)
                    {
                        List<StockItemSnapshot> one = new() { candidateExtras[i] };
                        best = pickBetterFoodPlan(best, evaluateSpecialFoodCandidate(
                            recipe,
                            one,
                            stockById,
                            snapshot.tagRules,
                            requiredTag,
                            hasReqTag,
                            likeTags,
                            hateTags,
                            popLikeTags,
                            popHateTags,
                            effectiveBudget,
                            reservedBeveragePrice,
                            isFreeOrder,
                            hasIdleCooker));
                    }

                    if (maxExtraSlots >= 2)
                    {
                        for (int j = i + 1; j < candidateExtras.Count; j++)
                        {
                            if (!firstHelpsReq && !extraIdsProvidingReq.Contains(candidateExtras[j].id))
                            {
                                continue;
                            }

                            List<StockItemSnapshot> two = new() { candidateExtras[i], candidateExtras[j] };
                            best = pickBetterFoodPlan(best, evaluateSpecialFoodCandidate(
                                recipe,
                                two,
                                stockById,
                                snapshot.tagRules,
                                requiredTag,
                                hasReqTag,
                                likeTags,
                                hateTags,
                                popLikeTags,
                                popHateTags,
                                effectiveBudget,
                                reservedBeveragePrice,
                                isFreeOrder,
                                hasIdleCooker));
                        }
                    }
                }
            }
        }

        return best;
    }

    // 일반 손님 주문에 맞는 오늘의 레시피와(여유 시) 선호 태그 추가 재료 1종을 선정한다.
    public static FoodPlanCandidate? selectBestFoodPlanForNormal(
        NightStateSnapshot snapshot,
        GuestSnapshot guest,
        BusyLevel busyLevel)
    {
        if (guest.currentOrder == null)
        {
            return null;
        }

        int requestedFoodId = guest.currentOrder.requestFoodIdOrTag;
        RecipeSnapshot? matchedRecipe = null;

        foreach (RecipeSnapshot recipe in snapshot.dailyRecipes)
        {
            if (recipe.foodId == requestedFoodId && recipe.cookCount > 0)
            {
                matchedRecipe = recipe;
                break;
            }
        }

        if (matchedRecipe == null)
        {
            return null;
        }

        int maxExtras = IngredientPolicyEvaluator.getMaxExtraIngredientSlots(guest, busyLevel);
        HashSet<int> hateTags = new(guest.hateFoodTagIds);
        HashSet<int> likeTags = new(guest.likeFoodTagIds);
        HashSet<int> popLikeTags = new(snapshot.popLikeFoodTagIds);
        HashSet<int> popHateTags = new(snapshot.popHateFoodTagIds);
        int effectiveBudget = computeEffectiveBudget(guest);
        bool isFreeOrder = guest.currentOrder.isFreeOrder;

        FoodPlanCandidate? best = evaluateNormalFoodCandidate(
            matchedRecipe,
            new List<StockItemSnapshot>(),
            snapshot.tagRules,
            likeTags,
            hateTags,
            popLikeTags,
            popHateTags,
            effectiveBudget,
            isFreeOrder);

        if (maxExtras >= 1)
        {
            foreach (StockItemSnapshot ing in snapshot.ingredients)
            {
                if (ing.count < 20 || containsAny(ing.tagIds, hateTags))
                {
                    continue;
                }

                if (!containsAny(ing.tagIds, likeTags))
                {
                    continue;
                }

                FoodPlanCandidate? cand = evaluateNormalFoodCandidate(
                    matchedRecipe,
                    new List<StockItemSnapshot> { ing },
                    snapshot.tagRules,
                    likeTags,
                    hateTags,
                    popLikeTags,
                    popHateTags,
                    effectiveBudget,
                    isFreeOrder);
                best = pickBetterFoodPlan(best, cand);
            }
        }

        return best;
    }

    // 특수 손님 주문에 대해 필수 음료 태그·선호/기피·예산·재고를 반영한 최적 음료를 선정한다.
    public static BeverageSnapshot? selectBestBeverageForSpecial(
        NightStateSnapshot snapshot,
        GuestSnapshot guest)
    {
        if (guest.currentOrder == null)
        {
            return null;
        }

        int requiredTag = guest.currentOrder.requestBeverageIdOrTag;
        bool hasReqTag = hasRequiredBeverageTag(requiredTag, guest.currentOrder.requestBeverageText);
        bool isFreeOrder = guest.currentOrder.isFreeOrder;
        int effectiveBudget = computeEffectiveBudget(guest);

        HashSet<int> hateTags = new(guest.hateBevTagIds);
        HashSet<int> likeTags = new(guest.likeBevTagIds);
        HashSet<int> popLikeTags = new(snapshot.popLikeBevTagIds);
        HashSet<int> popHateTags = new(snapshot.popHateBevTagIds);

        BeverageSnapshot? bestBev = null;
        double bestScore = double.NegativeInfinity;

        foreach (BeverageSnapshot bev in snapshot.dailyBeverages)
        {
            if (bev.stockCount <= 0)
            {
                continue;
            }

            List<int> effectiveTagIds = buildEffectiveBeverageTagIds(bev.tagIds, bev.price, popLikeTags, popHateTags);
            if (containsAny(effectiveTagIds, hateTags))
            {
                continue;
            }

            bool matchedReq = !hasReqTag || effectiveTagIds.Contains(requiredTag);
            double stockCost = IngredientPolicyEvaluator.computeStockCost(bev.stockCount, matchedReq && hasReqTag);
            if (double.IsInfinity(stockCost))
            {
                continue;
            }

            double score = 0.0;
            score += matchedReq ? 1000.0 : -600.0;
            score += countIntersection(effectiveTagIds, likeTags) * 100.0;
            score += countIntersection(effectiveTagIds, popLikeTags) * 20.0;
            score -= countIntersection(effectiveTagIds, popHateTags) * 30.0;

            if (!isFreeOrder && effectiveBudget < int.MaxValue && bev.price > effectiveBudget)
            {
                score -= 400.0;
            }

            score -= stockCost;

            if (score > bestScore)
            {
                bestScore = score;
                bestBev = bev;
            }
        }

        return bestBev;
    }

    // 일반 손님이 요청한 음료 ID에 해당하는 오늘의 음료를 반환한다.
    public static BeverageSnapshot? selectBestBeverageForNormal(
        NightStateSnapshot snapshot,
        GuestSnapshot guest)
    {
        if (guest.currentOrder == null)
        {
            return null;
        }

        int requestedBevId = guest.currentOrder.requestBeverageIdOrTag;
        foreach (BeverageSnapshot bev in snapshot.dailyBeverages)
        {
            if (bev.id == requestedBevId && bev.stockCount > 0)
            {
                return bev;
            }
        }

        return null;
    }

    // 피버가 꺼져 있을 때 확정 피버 점화 레시피(미역 된장국)를 최우선 선정하고, 불가 시 최단·최소재료 레시피로 폴백한다.
    public static RecipeSnapshot? selectSimplestFeverRecipe(NightStateSnapshot snapshot)
    {
        Dictionary<int, int> stockById = new();
        foreach (StockItemSnapshot ing in snapshot.ingredients)
        {
            stockById[ing.id] = ing.count;
        }

        RecipeSnapshot? preferred = findUsablePreferredFeverRecipe(snapshot, stockById);
        if (preferred != null)
        {
            return preferred;
        }

        RecipeSnapshot? bestPlenty = null;
        int bestPlentyMinStock = -1;

        RecipeSnapshot? bestAny = null;
        int bestAnyMinStock = -1;

        foreach (RecipeSnapshot recipe in snapshot.dailyRecipes)
        {
            if (recipe.cookCount <= 0)
            {
                continue;
            }

            if (!CookerRoleAllocator.hasUsableCookerType(snapshot.cookers, recipe.cookerTypeName, forSpecialGuest: false))
            {
                continue;
            }

            int minStock = getRecipeMinIngredientStock(recipe, stockById);
            if (minStock <= 0)
            {
                continue;
            }

            if (minStock > 10 && isSimplerRecipe(recipe, minStock, bestPlenty, bestPlentyMinStock))
            {
                bestPlenty = recipe;
                bestPlentyMinStock = minStock;
            }

            if (isSimplerRecipe(recipe, minStock, bestAny, bestAnyMinStock))
            {
                bestAny = recipe;
                bestAnyMinStock = minStock;
            }
        }

        return bestPlenty ?? bestAny;
    }

    // 초반 및 유휴 피버 점화용 확정 레시피(미역 된장국)가 현재 조리 가능한지 검증해 반환한다.
    private static RecipeSnapshot? findUsablePreferredFeverRecipe(
        NightStateSnapshot snapshot,
        Dictionary<int, int> stockById)
    {
        if (isUsablePreferredRecipe(snapshot.preferredFeverRecipe, snapshot, stockById))
        {
            return snapshot.preferredFeverRecipe;
        }

        foreach (RecipeSnapshot recipe in snapshot.dailyRecipes)
        {
            if (isUsablePreferredRecipe(recipe, snapshot, stockById))
            {
                return recipe;
            }
        }

        return null;
    }

    // 단일 레시피가 '미역 된장국'이며 일반·공용 기구와 필수 재고로 조리 가능한지 판별한다.
    private static bool isUsablePreferredRecipe(
        RecipeSnapshot? recipe,
        NightStateSnapshot snapshot,
        Dictionary<int, int> stockById)
    {
        if (recipe == null || string.IsNullOrWhiteSpace(recipe.foodName))
        {
            return false;
        }

        string normalized = recipe.foodName.Replace(" ", string.Empty);
        if (!string.Equals(normalized, "미역된장국", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!CookerRoleAllocator.hasUsableCookerType(snapshot.cookers, recipe.cookerTypeName, forSpecialGuest: false))
        {
            return false;
        }

        return getRecipeMinIngredientStock(recipe, stockById) > 0;
    }

    // 추가 재료 탐색량을 줄이기 위해 주문 필수·선호 태그에 기여하는 재고 보유 재료를 비용 낮은 순으로 최대 12개 추린다.
    private static List<StockItemSnapshot> filterCandidateExtras(
        List<StockItemSnapshot> allIngredients,
        int requiredTag,
        bool hasReqTag,
        HashSet<int> likeTags,
        HashSet<int> hateTags,
        HashSet<int> popLikeTags,
        HashSet<int> popHateTags)
    {
        List<(StockItemSnapshot item, double rankScore)> scored = new();
        bool hatesUnpopular = hateTags.Contains(tagUnpopular);

        foreach (StockItemSnapshot ing in allIngredients)
        {
            if (ing.count <= 0 || containsAny(ing.tagIds, hateTags))
            {
                continue;
            }

            // 손님이 '인기 없음(-21)'을 기피할 때는 오늘의 비인기 태그를 유발하는 재료를 후보에서 제외한다.
            if (hatesUnpopular && containsAny(ing.tagIds, popHateTags))
            {
                continue;
            }

            bool contributesRequired = hasReqTag && ing.tagIds.Contains(requiredTag);
            int likeHits = countIntersection(ing.tagIds, likeTags);
            int popHits = countIntersection(ing.tagIds, popLikeTags);

            if (!contributesRequired && likeHits == 0 && popHits == 0)
            {
                continue;
            }

            double stockCost = IngredientPolicyEvaluator.computeStockCost(ing.count, contributesRequired);
            if (double.IsInfinity(stockCost))
            {
                continue;
            }

            double rankScore = (contributesRequired ? 500.0 : 0.0) + likeHits * 100.0 + popHits * 20.0 - stockCost;
            scored.Add((ing, rankScore));
        }

        scored.Sort((a, b) => b.rankScore.CompareTo(a.rankScore));

        List<StockItemSnapshot> result = new();
        int limit = Math.Min(12, scored.Count);
        for (int i = 0; i < limit; i++)
        {
            result.Add(scored[i].item);
        }

        return result;
    }

    // 특수 손님 대상 레시피 + 추가 재료 조합의 적합 점수를 계산한다. 금지·기피·필수 태그 미충족 또는 재고 부족 시 null(탈락) 반환.
    private static FoodPlanCandidate? evaluateSpecialFoodCandidate(
        RecipeSnapshot recipe,
        List<StockItemSnapshot> extras,
        Dictionary<int, int> stockById,
        Dictionary<int, List<int>> tagRules,
        int requiredTag,
        bool hasReqTag,
        HashSet<int> likeTags,
        HashSet<int> hateTags,
        HashSet<int> popLikeTags,
        HashSet<int> popHateTags,
        int effectiveBudget,
        int reservedBeveragePrice,
        bool isFreeOrder,
        bool hasIdleCooker)
    {
        if (hasBannedExtraTag(recipe, extras))
        {
            return null;
        }

        // 기본 재료 + 추가 재료의 합산 수량이 실제 보유 재고를 초과하지 않는지 검증한다.
        if (extras.Count > 0)
        {
            Dictionary<int, int> usedById = new();
            foreach (int baseId in recipe.ingredientIds)
            {
                usedById[baseId] = usedById.TryGetValue(baseId, out int prev) ? prev + 1 : 1;
            }
            foreach (StockItemSnapshot ex in extras)
            {
                int nextUsed = usedById.TryGetValue(ex.id, out int prev) ? prev + 1 : 1;
                int available = stockById.TryGetValue(ex.id, out int found) ? found : 0;
                if (nextUsed > available)
                {
                    return null;
                }
                usedById[ex.id] = nextUsed;
            }
        }

        List<int> finalTags = simulateFinalFoodTags(recipe, extras, tagRules, popLikeTags, popHateTags);
        if (containsAny(finalTags, hateTags))
        {
            return null;
        }

        bool matchedRequired = !hasReqTag || finalTags.Contains(requiredTag);
        // 필수 태그가 지정된 주문에서 필수 태그를 충족하지 못하는 조합은 제작 후 폐기 루프를 막기 위해 탈락시킨다.
        if (hasReqTag && !matchedRequired)
        {
            return null;
        }
        double totalStockCost = 0.0;
        int extraPrice = 0;

        foreach (StockItemSnapshot extra in extras)
        {
            bool extraHelpsReq = hasReqTag && extra.tagIds.Contains(requiredTag);
            double cost = IngredientPolicyEvaluator.computeStockCost(extra.count, extraHelpsReq);
            if (double.IsInfinity(cost))
            {
                return null;
            }

            totalStockCost += cost;
            extraPrice += Math.Max(0, extra.price);
        }

        int estimatedPrice = Math.Max(0, recipe.basePrice) + extraPrice;
        int totalOrderPrice = estimatedPrice + Math.Max(0, reservedBeveragePrice);
        int likeHits = countIntersection(finalTags, likeTags);
        int popLikeHits = countIntersection(finalTags, popLikeTags);
        int popHateHits = countIntersection(finalTags, popHateTags);

        double score = 0.0;
        score += matchedRequired ? 1000.0 : -600.0;
        score += likeHits * 180.0;
        score += popLikeHits * 25.0;
        score -= popHateHits * 40.0;

        bool overBudget = !isFreeOrder && effectiveBudget < int.MaxValue && totalOrderPrice > effectiveBudget;
        if (overBudget)
        {
            score -= 500.0;
        }

        score -= totalStockCost;
        score -= recipe.cookTime * 6.0;
        if (!hasIdleCooker)
        {
            score -= 350.0;
        }

        string budgetTag = overBudget ? "예산초과주의" : "예산적정";
        string reqTag = matchedRequired ? "필수태그충족" : "필수태그미충족";

        return new FoodPlanCandidate
        {
            recipe = recipe,
            extraIngredients = extras,
            finalTagIds = finalTags,
            estimatedPrice = estimatedPrice,
            estimatedCookSeconds = recipe.cookTime,
            score = score,
            matchedRequiredTag = matchedRequired,
            matchedLikeTagCount = likeHits,
            reason = $"{reqTag}, 선호{likeHits}개, {budgetTag}"
        };
    }

    // 일반 손님 대상 레시피 + 선택적 추가 재료 조합을 평가한다.
    private static FoodPlanCandidate? evaluateNormalFoodCandidate(
        RecipeSnapshot recipe,
        List<StockItemSnapshot> extras,
        Dictionary<int, List<int>> tagRules,
        HashSet<int> likeTags,
        HashSet<int> hateTags,
        HashSet<int> popLikeTags,
        HashSet<int> popHateTags,
        int effectiveBudget,
        bool isFreeOrder)
    {
        if (hasBannedExtraTag(recipe, extras))
        {
            return null;
        }

        List<int> finalTags = simulateFinalFoodTags(recipe, extras, tagRules, popLikeTags, popHateTags);
        if (containsAny(finalTags, hateTags))
        {
            return null;
        }

        int extraPrice = 0;
        double stockCost = 0.0;
        foreach (StockItemSnapshot extra in extras)
        {
            extraPrice += Math.Max(0, extra.price);
            stockCost += IngredientPolicyEvaluator.computeStockCost(extra.count, false);
        }

        int estimatedPrice = Math.Max(0, recipe.basePrice) + extraPrice;
        if (!isFreeOrder && effectiveBudget < int.MaxValue && estimatedPrice > effectiveBudget && extras.Count > 0)
        {
            return null;
        }

        int likeHits = countIntersection(finalTags, likeTags);
        double score = 500.0 + likeHits * 60.0 - stockCost;

        return new FoodPlanCandidate
        {
            recipe = recipe,
            extraIngredients = extras,
            finalTagIds = finalTags,
            estimatedPrice = estimatedPrice,
            estimatedCookSeconds = recipe.cookTime,
            score = score,
            matchedRequiredTag = true,
            matchedLikeTagCount = likeHits,
            reason = extras.Count > 0 ? $"선호태그+{likeHits}" : "기본레시피"
        };
    }

    // 피버 충전용 레시피 비교(재료 개수 적음 → 조리시간 짧음 → 최소 재고 많음)
    private static bool isSimplerRecipe(
        RecipeSnapshot candidate,
        int candidateMinStock,
        RecipeSnapshot? currentBest,
        int currentBestMinStock)
    {
        if (currentBest == null)
        {
            return true;
        }

        int ingCountA = candidate.ingredientCount > 0 ? candidate.ingredientCount : candidate.ingredientIds.Count;
        int ingCountB = currentBest.ingredientCount > 0 ? currentBest.ingredientCount : currentBest.ingredientIds.Count;

        if (ingCountA != ingCountB)
        {
            return ingCountA < ingCountB;
        }

        int timeCmp = candidate.cookTime.CompareTo(currentBest.cookTime);
        if (timeCmp != 0)
        {
            return timeCmp < 0;
        }

        return candidateMinStock > currentBestMinStock;
    }

    // 레시피 필수 재료들의 현재 최소 보유 수량을 구한다.
    private static int getRecipeMinIngredientStock(RecipeSnapshot recipe, Dictionary<int, int> stockById)
    {
        if (recipe.ingredientIds.Count == 0)
        {
            return recipe.cookCount;
        }

        int min = int.MaxValue;
        foreach (int ingId in recipe.ingredientIds)
        {
            int count = stockById.TryGetValue(ingId, out int found) ? found : 0;
            if (count < min)
            {
                min = count;
            }
        }

        return min == int.MaxValue ? 0 : min;
    }

    // 두 요리 후보 중 점수가 높은 쪽을 선택한다.
    private static FoodPlanCandidate? pickBetterFoodPlan(FoodPlanCandidate? current, FoodPlanCandidate? candidate)
    {
        if (candidate == null)
        {
            return current;
        }

        if (current == null || candidate.score > current.score)
        {
            return candidate;
        }

        return current;
    }

    // 태그 리스트가 특정 집합과 하나라도 겹치는지 확인한다.
    private static bool containsAny(List<int> tags, HashSet<int> targetSet)
    {
        foreach (int tag in tags)
        {
            if (targetSet.Contains(tag))
            {
                return true;
            }
        }

        return false;
    }

    // 태그 리스트와 특정 집합 간 교집합 개수를 센다.
    private static int countIntersection(List<int> tags, HashSet<int> targetSet)
    {
        int count = 0;
        foreach (int tag in tags)
        {
            if (targetSet.Contains(tag))
            {
                count++;
            }
        }

        return count;
    }
}
