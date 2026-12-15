using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MystiaNightAI.Models;

namespace MystiaNightAI.AI;

// 희귀 손님 고정 공략표(JSON)를 읽고, 사전 해시 인덱싱으로 O(1) 조회해 오늘 메뉴·기구·재고 조건에 맞으면 우선 매칭하는 테이블 엔진
public static class SpecialGuestGuideTable
{
    private static readonly JsonSerializerOptions jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // 공략표 인스턴스별 사전 해시 인덱스 캐시(GC 자동 수거, guides 수 변경 시 재구축)
    private static readonly ConditionalWeakTable<SpecialGuestGuideConfig, SpecialGuestGuideIndex> indexCache = new();

    // 지정된 경로에서 JSON 공략표를 읽으며, 파일이 없으면 기본 공략표를 생성한 뒤 반환한다.
    public static SpecialGuestGuideConfig loadFromFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                return loadFromJson(json);
            }

            SpecialGuestGuideConfig defaults = createDefaultConfig();
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(filePath, JsonSerializer.Serialize(defaults, jsonOptions), Encoding.UTF8);
            return defaults;
        }
        catch
        {
            return createDefaultConfig();
        }
    }

    // JSON 문자열을 SpecialGuestGuideConfig 객체로 역직렬화한다.
    public static SpecialGuestGuideConfig loadFromJson(string json)
    {
        try
        {
            SpecialGuestGuideConfig? parsed = JsonSerializer.Deserialize<SpecialGuestGuideConfig>(json, jsonOptions);
            return parsed ?? createDefaultConfig();
        }
        catch
        {
            return createDefaultConfig();
        }
    }

    // 희귀 손님 기본 공략표(12명)를 엔드게임 고보상 1순위 → 미보유 시 대체 레시피 2순위 폴백 구조로 생성한다.
    public static SpecialGuestGuideConfig createDefaultConfig()
    {
        return new SpecialGuestGuideConfig
        {
            guides = new List<SpecialGuestGuideEntry>
            {
                // 1. 리글 나이트버그 — 1순위: 허물 볶음 / 2순위 대체: 돈가스 덮밥
                createEntry("리글 나이트버그",
                    new[] { "치" },
                    createFood("허물 볶음", "단 맛", "매미 허물", "벌꿀"),
                    createFood("허물 볶음", "이상함", "매미 허물", "벌꿀"),
                    createFood("허물 볶음", "육류", "매미 허물", "소고기"),
                    createFood("돈가스 덮밥", "날 것", "돼지고기", "계란"),
                    createFood("돈가스 덮밥", "단 맛", "돼지고기", "벌꿀"),
                    createFood("돈가스 덮밥", "이상함", "돼지고기", "매미 허물"),
                    createFood("돈가스 덮밥", "육류", "돼지고기")),

                // 2. 첸 — 1순위: 돼지고기 송어 구이 / 2순위 대체: 장어 튀김
                createEntry("첸",
                    new[] { "치", "과일 하이볼" },
                    createFood("돼지고기 송어 구이", "육류", "돼지고기", "송어", "벌꿀"),
                    createFood("돼지고기 송어 구이", "단 맛", "돼지고기", "송어", "벌꿀"),
                    createFood("돼지고기 송어 구이", "구이류", "돼지고기", "송어", "벌꿀"),
                    createFood("장어 튀김", "기름짐", "칠성장어", "벌꿀"),
                    createFood("장어 튀김", "단 맛", "칠성장어", "벌꿀")),

                // 3. 루미아 — 1순위: 장어 튀김·돈가스 덮밥 / 2순위 대체: 돈가스 덮밥 추가재료
                createEntry("루미아",
                    new[] { "치" },
                    createFood("장어 튀김", "이상함", "칠성장어", "매미 허물"),
                    createFood("장어 튀김", "시그니처", "칠성장어", "매미 허물"),
                    createFood("돈가스 덮밥", "날 것", "돼지고기", "계란"),
                    createFood("돈가스 덮밥", "육류", "돼지고기", "계란"),
                    createFood("돈가스 덮밥", "배부름", "돼지고기", "계란"),
                    createFood("돈가스 덮밥", "이상함", "돼지고기", "매미 허물"),
                    createFood("돈가스 덮밥", "시그니처", "돼지고기", "칠성장어")),

                // 4. 하쿠레이 레이무 — 1순위: 앵화낙설·곰 발바닥 / 2순위 대체: 주먹밥
                createEntry("하쿠레이 레이무",
                    new[] { "겨울꿀술", "옥로", "참새의 술", "치", "녹차" },
                    // 1순위: 엔드게임 고보상
                    createFood("앵화낙설", "단 맛", "특상급 참치", "벌꿀"),
                    createFood("앵화낙설", "고급", "특상급 참치", "벌꿀"),
                    createFood("곰 발바닥", "불가사의함", "흑돼지 고기", "복어", "죽순", "벌꿀"),
                    // 2순위: 대체 레시피
                    createFood("주먹밥", "저가", "해초", "벌꿀"),
                    createFood("주먹밥", "배부름", "해초", "벌꿀"),
                    createFood("주먹밥", "저가", "해초"),
                    createFood("주먹밥", "배부름", "해초"),
                    createFood("주먹밥", "단 맛", "해초", "벌꿀"),
                    createFood("주먹밥", "고급", "해초", "연어"),
                    createFood("주먹밥", "불가사의함", "해초", "우담바라")),

                // 5. 키리사메 마리사 — 1순위: 백설·우담화 떡·사냥꾼 만찬 / 2순위 대체: 유부·버섯 구이·장어 튀김·주먹밥
                createEntry("키리사메 마리사",
                    new[] { "치" },
                    // 1순위: 엔드게임 고보상
                    createFood("백설", "일식", "해초", "복어", "칠성장어"),
                    createFood("백설", "균류", "해초", "복어", "칠성장어", "버섯"),
                    createFood("우담화 떡", "전설적", "우담바라", "이슬"),
                    createFood("사냥꾼 만찬", "따뜻함", "감자", "호박", "흑돼지 고기"),
                    createFood("사냥꾼 만찬", "기름짐", "감자", "호박", "흑돼지 고기"),
                    // 2순위: 대체 레시피
                    createFood("유부", "일식"),
                    createFood("유부", "기름짐"),
                    createFood("유부", "전설적", "송로버섯"),
                    createFood("버섯 구이", "균류", "버섯"),
                    createFood("버섯 구이", "따뜻함", "버섯"),
                    createFood("장어 튀김", "기름짐", "칠성장어", "버섯"),
                    createFood("주먹밥", "일식", "해초", "버섯"),
                    createFood("버섯 구이", "전설적", "버섯", "송로버섯")),

                // 6. 히에다노 아큐 — 1순위: 백설·은행 조림·두부 된장국 / 2순위 대체: 두부 된장국
                createEntry("히에다노 아큐",
                    new[] { "일월성" },
                    createFood("백설", "일식", "복어", "칠성장어", "해초"),
                    createFood("백설", "고급", "복어", "칠성장어", "해초"),
                    createFood("은행 조림", "단 맛", "은행", "벌꿀"),
                    createFood("은행 조림", "문화적", "은행", "벌꿀"),
                    createFood("두부 된장국", "담백함", "두부"),
                    createFood("두부 된장국", "국류", "두부"),
                    createFood("두부 된장국", "일식", "두부"),
                    createFood("두부 된장국", "고급", "두부", "연어")),

                // 7. 카미시라사와 케이네 — 1순위: 은행 조림·두부 된장국 / 2순위 대체: 두부 된장국
                createEntry("카미시라사와 케이네",
                    new[] { "매실주", "일월성", "신의 보리삭" },
                    createFood("은행 조림", "중식", "은행", "벌꿀"),
                    createFood("은행 조림", "문화적", "은행", "벌꿀"),
                    createFood("은행 조림", "채식", "은행", "벌꿀"),
                    createFood("두부 된장국", "채식", "두부"),
                    createFood("두부 된장국", "일식", "두부"),
                    createFood("두부 된장국", "담백함", "두부"),
                    createFood("두부 된장국", "가정식", "두부")),

                // 8. 이바라키 카센 — 1순위: 백설·두부 된장국 / 2순위 대체: 두부 된장국·은행 조림
                createEntry("이바라키 카센",
                    new[] { "일월성", "겨울꿀술" },
                    createFood("백설", "술과 어울림", "복어", "칠성장어", "해초", "무"),
                    createFood("백설", "일식", "복어", "칠성장어", "해초", "무"),
                    createFood("백설", "문화적", "복어", "칠성장어", "해초", "무"),
                    createFood("두부 된장국", "가정식", "두부"),
                    createFood("두부 된장국", "일식", "두부"),
                    createFood("은행 조림", "술과 어울림", "은행", "무"),
                    createFood("은행 조림", "문화적", "은행")),

                // 9. 모리치카 린노스케 — 1순위: 돈코츠 라멘 / 2순위 대체: 주먹밥
                createEntry("모리치카 린노스케",
                    new[] { "초 ZUN 맥주", "신의 보리삭" },
                    createFood("돈코츠 라멘", "가정식", "돼지고기", "계란", "해초", "양파"),
                    createFood("돈코츠 라멘", "신선함", "돼지고기", "계란", "해초", "양파"),
                    createFood("돈코츠 라멘", "배부름", "돼지고기", "계란", "해초", "양파"),
                    createFood("주먹밥", "가정식", "해초", "양파"),
                    createFood("주먹밥", "신선함", "해초", "양파"),
                    createFood("주먹밥", "배부름", "해초", "양파")),

                // 10. 이나바 테위 — 1순위: 우담화 떡·복숭아꽃 스프 / 2순위 대체: 냉두부
                createEntry("이나바 테위",
                    new[] { "과일 사와", "자몽 주스" },
                    createFood("우담화 떡", "전설적", "우담바라", "이슬"),
                    createFood("우담화 떡", "단 맛", "우담바라", "이슬"),
                    createFood("우담화 떡", "몽환적", "우담바라", "이슬"),
                    createFood("복숭아꽃 스프", "시원함", "복숭아", "이슬", "얼음"),
                    createFood("냉두부", "작음", "벌꿀", "두부", "무"),
                    createFood("냉두부", "시원함", "벌꿀", "두부", "무")),

                // 11. 이부키 스이카 — 1순위: 고깃국·앵화낙설
                createEntry("이부키 스이카",
                    new[] { "텐구오도리" },
                    createFood("고깃국", "힘이 넘침", "멧돼지 고기", "무", "해초"),
                    createFood("고깃국", "육류", "멧돼지 고기", "무", "해초"),
                    createFood("앵화낙설", "술과 어울림", "특상급 참치", "무"),
                    createFood("앵화낙설", "일식", "특상급 참치", "무"),
                    createFood("앵화낙설", "작음", "특상급 참치", "무")),

                // 12. 히나나위 텐시 — 1순위: 우담화 떡·복숭아꽃 스프·야채 샐러드 / 2순위 대체: 순무 조각꽃
                createEntry("히나나위 텐시",
                    new[] { "갓파더" },
                    createFood("우담화 떡", "사진빨을 받음", "우담바라", "이슬"),
                    createFood("우담화 떡", "전설적", "우담바라", "이슬"),
                    createFood("우담화 떡", "고가", "우담바라", "이슬"),
                    createFood("우담화 떡", "단 맛", "우담바라", "이슬"),
                    createFood("복숭아꽃 스프", "과일맛", "복숭아", "얼음", "이슬"),
                    createFood("복숭아꽃 스프", "채식", "복숭아", "얼음", "이슬"),
                    createFood("야채 샐러드", "담백함", "감자", "양파", "호박", "벌꿀"),
                    createFood("순무 조각꽃", "사진빨을 받음"),
                    createFood("순무 조각꽃", "채식"),
                    createFood("순무 조각꽃", "담백함"),
                    createFood("순무 조각꽃", "과일맛", "복숭아"),
                    createFood("순무 조각꽃", "단 맛", "벌꿀"))
            }
        };
    }

    // 희귀 손님 스냅샷(ID 우선, 없으면 정규화 공식 명칭 O(1) 조회)에 해당하는 공략표 엔트리를 찾는다.
    public static SpecialGuestGuideEntry? findGuideForGuest(SpecialGuestGuideConfig config, GuestSnapshot guest)
    {
        if (!guest.isSpecial || config.guides.Count == 0)
        {
            return null;
        }

        SpecialGuestGuideIndex index = getOrBuildIndex(config);

        if (guest.specialGuestId >= 0 && index.byGuestId.TryGetValue(guest.specialGuestId, out SpecialGuestGuideEntry? byId))
        {
            return byId;
        }

        // 정규화 공식 명칭 O(1) 해시 조회
        string guestNorm = normalizeName(guest.guestName);
        if (!string.IsNullOrEmpty(guestNorm) &&
            index.byNormalizedName.TryGetValue(guestNorm, out SpecialGuestGuideEntry? exact))
        {
            return exact;
        }

        return null;
    }

    // 고정 공략표에 등록된 요리가 오늘 메뉴·기구·재고·기피 조건을 만족하면 무조건 해당 조합을 반환한다. (불가 시 null)
    public static FoodPlanCandidate? tryBuildFixedFoodPlan(
        SpecialGuestGuideConfig config,
        NightStateSnapshot snapshot,
        GuestSnapshot guest)
    {
        SpecialGuestGuideEntry? entry = findGuideForGuest(config, guest);
        if (entry == null || entry.foodPlans.Count == 0 || guest.currentOrder == null)
        {
            return null;
        }

        SpecialGuestGuideIndex index = getOrBuildIndex(config);
        EntryPlanIndex planIndex = index.getOrBuildEntryPlanIndex(entry);

        HashSet<int> hateTags = new(guest.hateFoodTagIds);
        HashSet<int> likeTags = new(guest.likeFoodTagIds);
        int requiredTagId = guest.currentOrder.requestFoodIdOrTag;
        string requestFoodText = guest.currentOrder.requestFoodText;
        bool hasReqTag = RecipeAndBeverageOptimizer.hasRequiredFoodTag(requiredTagId, requestFoodText);
        string reqTagNorm = normalizeName(requestFoodText);

        // 1차: O(1) 해시 조회로 주문 태그 전용 공략 우선 평가 → 미매칭 시 와일드카드(공용) 공략 평가
        if (!string.IsNullOrEmpty(reqTagNorm) &&
            planIndex.byTagName.TryGetValue(reqTagNorm, out List<SpecialGuestFoodGuide>? tagPlans))
        {
            FoodPlanCandidate? tagMatch = evaluatePlanList(tagPlans, snapshot, hateTags, likeTags, requiredTagId, hasReqTag);
            if (tagMatch != null)
            {
                return tagMatch;
            }
        }

        if (planIndex.wildcardPlans.Count > 0)
        {
            FoodPlanCandidate? wildcardMatch = evaluatePlanList(planIndex.wildcardPlans, snapshot, hateTags, likeTags, requiredTagId, hasReqTag);
            if (wildcardMatch != null)
            {
                return wildcardMatch;
            }
        }

        // 2차: 공략에 명시되지 않은 선호 태그(예: 수산물·인기 있음)가 요청된 경우, 전체 공략에서 필수 태그를 충족하는 항목으로 폴백
        if (!string.IsNullOrWhiteSpace(requestFoodText))
        {
            return evaluatePlanList(entry.foodPlans, snapshot, hateTags, likeTags, requiredTagId, hasReqTag);
        }

        return null;
    }

    // 고정 공략표에 등록된 음료가 오늘 편성 메뉴에 있고 재고가 남아 있으면 무조건 선택한다. (불가 시 null)
    public static BeverageSnapshot? trySelectFixedBeverage(
        SpecialGuestGuideConfig config,
        NightStateSnapshot snapshot,
        GuestSnapshot guest)
    {
        SpecialGuestGuideEntry? entry = findGuideForGuest(config, guest);
        if (entry == null || entry.beverageNames.Count == 0 || guest.currentOrder == null)
        {
            return null;
        }

        HashSet<int> hateTags = new(guest.hateBevTagIds);
        int reqTagId = guest.currentOrder.requestBeverageIdOrTag;
        bool hasReqTag = RecipeAndBeverageOptimizer.hasRequiredBeverageTag(reqTagId, guest.currentOrder.requestBeverageText);

        foreach (string bevName in entry.beverageNames)
        {
            foreach (BeverageSnapshot bev in snapshot.dailyBeverages)
            {
                if (!isNameMatched(bevName, bev.name) || bev.stockCount <= 0)
                {
                    continue;
                }

                List<int> effectiveTags = RecipeAndBeverageOptimizer.buildEffectiveBeverageTagIds(
                    bev.tagIds,
                    bev.price,
                    snapshot.popLikeBevTagIds,
                    snapshot.popHateBevTagIds);
                if (containsAny(effectiveTags, hateTags))
                {
                    continue;
                }

                if (hasReqTag && !effectiveTags.Contains(reqTagId))
                {
                    continue;
                }

                return bev;
            }
        }

        return null;
    }

    // 공략 요리 목록을 순회하며 복수 요리(foodNames) × 복수 추가 재료(extraIngredientOptions) 조합 중 첫 유효 후보를 생성한다.
    private static FoodPlanCandidate? evaluatePlanList(
        List<SpecialGuestFoodGuide> foodPlans,
        NightStateSnapshot snapshot,
        HashSet<int> hateTags,
        HashSet<int> likeTags,
        int requiredTagId,
        bool hasReqTag)
    {
        foreach (SpecialGuestFoodGuide plan in foodPlans)
        {
            // 요리 후보 순회(오늘의 메뉴 제한 없이 보유 전체 레시피에서 기구·재고 조건을 1회만 검증)
            List<RecipeSnapshot> recipePool = snapshot.allRecipes.Count > 0 ? snapshot.allRecipes : snapshot.dailyRecipes;
            foreach (RecipeSnapshot recipe in enumerateMatchingRecipes(recipePool, plan))
            {
                if (recipe.cookCount <= 0)
                {
                    continue;
                }

                if (!CookerRoleAllocator.hasUsableCookerType(snapshot.cookers, recipe.cookerTypeName, forSpecialGuest: true))
                {
                    continue;
                }

                foreach (List<string> optionIngredients in enumerateIngredientOptions(plan))
                {
                    List<StockItemSnapshot>? extras = resolveExtraIngredients(snapshot.ingredients, recipe, optionIngredients);
                    if (extras == null || RecipeAndBeverageOptimizer.hasBannedExtraTag(recipe, extras))
                    {
                        continue;
                    }

                    List<int> finalTags = RecipeAndBeverageOptimizer.simulateFinalFoodTags(
                        recipe,
                        extras,
                        snapshot.tagRules,
                        snapshot.popLikeFoodTagIds,
                        snapshot.popHateFoodTagIds);
                    if (containsAny(finalTags, hateTags))
                    {
                        continue;
                    }

                    bool matchedReq = !hasReqTag || finalTags.Contains(requiredTagId);
                    if (hasReqTag && !matchedReq)
                    {
                        continue;
                    }

                    int extraPrice = 0;
                    foreach (StockItemSnapshot ex in extras)
                    {
                        extraPrice += Math.Max(0, ex.price);
                    }

                    int likeHits = countIntersection(finalTags, likeTags);

                    return new FoodPlanCandidate
                    {
                        recipe = recipe,
                        extraIngredients = extras,
                        finalTagIds = finalTags,
                        estimatedPrice = Math.Max(0, recipe.basePrice) + extraPrice,
                        estimatedCookSeconds = recipe.cookTime,
                        score = 10000.0,
                        matchedRequiredTag = matchedReq,
                        matchedLikeTagCount = likeHits,
                        reason = "[고정공략] 공략표 우선 적용"
                    };
                }
            }
        }

        return null;
    }

    // 오늘 레시피 목록에서 공략의 foodId·foodNames·foodName 순서대로 일치하는 레시피를 열거한다.
    private static IEnumerable<RecipeSnapshot> enumerateMatchingRecipes(List<RecipeSnapshot> dailyRecipes, SpecialGuestFoodGuide plan)
    {
        if (plan.foodId >= 0)
        {
            foreach (RecipeSnapshot recipe in dailyRecipes)
            {
                if (recipe.foodId == plan.foodId)
                {
                    yield return recipe;
                    yield break;
                }
            }
        }

        if (plan.foodNames != null && plan.foodNames.Count > 0)
        {
            foreach (string candidateName in plan.foodNames)
            {
                RecipeSnapshot? found = findMatchingRecipeByName(dailyRecipes, candidateName);
                if (found != null)
                {
                    yield return found;
                }
            }

            yield break;
        }

        RecipeSnapshot? single = findMatchingRecipeByName(dailyRecipes, plan.foodName);
        if (single != null)
        {
            yield return single;
        }
    }

    // 오늘 레시피 목록에서 정규화 이름·별칭이 일치하는 첫 번째 레시피를 찾는다.
    private static RecipeSnapshot? findMatchingRecipeByName(List<RecipeSnapshot> dailyRecipes, string? targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return null;
        }

        foreach (RecipeSnapshot recipe in dailyRecipes)
        {
            if (isNameMatched(targetName, recipe.foodName))
            {
                return recipe;
            }
        }

        return null;
    }

    // 공략 항목의 추가 재료 옵션 목록을 반환한다. (extraIngredientOptions 우선, 없으면 extraIngredientNames 단일 조합)
    private static IEnumerable<List<string>> enumerateIngredientOptions(SpecialGuestFoodGuide plan)
    {
        if (plan.extraIngredientOptions != null && plan.extraIngredientOptions.Count > 0)
        {
            foreach (List<string> option in plan.extraIngredientOptions)
            {
                yield return option;
            }

            yield break;
        }

        yield return plan.extraIngredientNames;
    }

    // 공략표 인스턴스의 O(1) 해시 인덱스를 조회하거나 최초/변경 시 생성해 캐시한다.
    private static SpecialGuestGuideIndex getOrBuildIndex(SpecialGuestGuideConfig config)
    {
        if (indexCache.TryGetValue(config, out SpecialGuestGuideIndex? cached) &&
            cached.guideCount == config.guides.Count)
        {
            return cached;
        }

        SpecialGuestGuideIndex built = SpecialGuestGuideIndex.build(config);
        indexCache.AddOrUpdate(config, built);
        return built;
    }

    // 공략표 전체의 손님 ID·이름(별칭 포함) 및 엔트리별 태그 인덱스 컨테이너
    private sealed class SpecialGuestGuideIndex
    {
        public int guideCount { get; init; }
        public Dictionary<int, SpecialGuestGuideEntry> byGuestId { get; } = new();
        public Dictionary<string, SpecialGuestGuideEntry> byNormalizedName { get; } = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<SpecialGuestGuideEntry, EntryPlanIndex> entryPlanIndexes = new();

        public static SpecialGuestGuideIndex build(SpecialGuestGuideConfig config)
        {
            SpecialGuestGuideIndex idx = new() { guideCount = config.guides.Count };
            foreach (SpecialGuestGuideEntry entry in config.guides)
            {
                if (entry.specialGuestId >= 0 && !idx.byGuestId.ContainsKey(entry.specialGuestId))
                {
                    idx.byGuestId[entry.specialGuestId] = entry;
                }

                string norm = normalizeName(entry.guestName);
                if (!string.IsNullOrEmpty(norm))
                {
                    idx.byNormalizedName.TryAdd(norm, entry);
                }
            }

            return idx;
        }

        public EntryPlanIndex getOrBuildEntryPlanIndex(SpecialGuestGuideEntry entry)
        {
            if (entryPlanIndexes.TryGetValue(entry, out EntryPlanIndex? cached) &&
                cached.planCount == entry.foodPlans.Count)
            {
                return cached;
            }

            EntryPlanIndex built = EntryPlanIndex.build(entry);
            entryPlanIndexes[entry] = built;
            return built;
        }
    }

    // 개별 희귀 손님 엔트리의 태그명 → 플랜 목록 O(1) 매핑 및 공용(와일드카드) 플랜 목록
    private sealed class EntryPlanIndex
    {
        public int planCount { get; init; }
        public Dictionary<string, List<SpecialGuestFoodGuide>> byTagName { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<SpecialGuestFoodGuide> wildcardPlans { get; } = new();

        public static EntryPlanIndex build(SpecialGuestGuideEntry entry)
        {
            EntryPlanIndex idx = new() { planCount = entry.foodPlans.Count };
            foreach (SpecialGuestFoodGuide plan in entry.foodPlans)
            {
                bool hasSpecificTag = false;
                if (plan.requiredFoodTagNames != null && plan.requiredFoodTagNames.Count > 0)
                {
                    foreach (string tag in plan.requiredFoodTagNames)
                    {
                        if (registerTag(idx.byTagName, tag, plan))
                        {
                            hasSpecificTag = true;
                        }
                    }
                }
                else if (!string.IsNullOrWhiteSpace(plan.requiredFoodTagName))
                {
                    hasSpecificTag = registerTag(idx.byTagName, plan.requiredFoodTagName, plan);
                }

                if (!hasSpecificTag)
                {
                    idx.wildcardPlans.Add(plan);
                }
            }

            return idx;
        }

        // 정규화 공식 태그명을 키로 해당 플랜을 등록한다.
        private static bool registerTag(
            Dictionary<string, List<SpecialGuestFoodGuide>> map,
            string? tagName,
            SpecialGuestFoodGuide plan)
        {
            string norm = normalizeName(tagName);
            if (string.IsNullOrEmpty(norm))
            {
                return false;
            }

            addPlan(map, norm, plan);
            return true;
        }

        private static void addPlan(
            Dictionary<string, List<SpecialGuestFoodGuide>> map,
            string key,
            SpecialGuestFoodGuide plan)
        {
            if (!map.TryGetValue(key, out List<SpecialGuestFoodGuide>? list))
            {
                list = new List<SpecialGuestFoodGuide>();
                map[key] = list;
            }

            if (!list.Contains(plan))
            {
                list.Add(plan);
            }
        }
    }

    // 공략표 재료 목록에서 레시피 기본 재료는 1:1 차감하고, 남은 추가 재료가 모두 재고를 충족하는지 확인해 반환한다.
    private static List<StockItemSnapshot>? resolveExtraIngredients(
        List<StockItemSnapshot> availableIngredients,
        RecipeSnapshot recipe,
        List<string> guideIngredientNames)
    {
        List<string> remainingBaseNames = new(recipe.ingredientNames);
        Dictionary<int, int> usedCountById = new();
        foreach (int baseId in recipe.ingredientIds)
        {
            usedCountById[baseId] = usedCountById.TryGetValue(baseId, out int prev) ? prev + 1 : 1;
        }

        List<StockItemSnapshot> result = new();
        foreach (string reqName in guideIngredientNames)
        {
            // 레시피 기본 재료에 이미 포함된 항목이면 추가 재료 슬롯에 중복 투입하지 않는다.
            int baseIdx = remainingBaseNames.FindIndex(baseName => isNameMatched(reqName, baseName));
            if (baseIdx >= 0)
            {
                remainingBaseNames.RemoveAt(baseIdx);
                continue;
            }

            StockItemSnapshot? found = null;
            foreach (StockItemSnapshot ing in availableIngredients)
            {
                if (!isNameMatched(reqName, ing.name))
                {
                    continue;
                }

                int alreadyUsed = usedCountById.TryGetValue(ing.id, out int used) ? used : 0;
                if (ing.count > alreadyUsed)
                {
                    found = ing;
                    usedCountById[ing.id] = alreadyUsed + 1;
                    break;
                }
            }

            if (found == null)
            {
                return null;
            }

            result.Add(found);
        }

        return result;
    }

    // 두 공식 명칭이 공백 무시 정규화 기준으로 일치하는지 판별한다.
    private static bool isNameMatched(string? guideName, string? actualName)
    {
        string a = normalizeName(guideName);
        string b = normalizeName(actualName);
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }

        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    // 공백을 제거해 이름 비교용 정규화 문자열을 만든다.
    private static string normalizeName(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Replace(" ", string.Empty).Trim();
    }

    // 기본 공략표 엔트리 생성 헬퍼
    private static SpecialGuestGuideEntry createEntry(
        string guestName,
        string[] beverageNames,
        params SpecialGuestFoodGuide[] foodPlans)
    {
        return new SpecialGuestGuideEntry
        {
            specialGuestId = -1,
            guestName = guestName,
            foodPlans = new List<SpecialGuestFoodGuide>(foodPlans),
            beverageNames = new List<string>(beverageNames)
        };
    }

    // 기본 공략표 요리 항목 생성 헬퍼
    private static SpecialGuestFoodGuide createFood(
        string foodName,
        string requiredFoodTagName,
        params string[] ingredientNames)
    {
        return new SpecialGuestFoodGuide
        {
            foodId = -1,
            foodName = foodName,
            requiredFoodTagName = requiredFoodTagName,
            extraIngredientNames = new List<string>(ingredientNames)
        };
    }

    // 태그 리스트가 금지 태그 집합과 겹치는지 확인한다.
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

    // 태그 리스트와 선호 태그 집합의 교집합 개수를 센다.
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
