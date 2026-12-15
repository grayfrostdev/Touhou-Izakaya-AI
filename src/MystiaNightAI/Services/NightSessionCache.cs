using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using GameData.Core.Collections;
using GameData.CoreLanguage;
using GameData.CoreLanguage.Collections;
using GameData.Profile.SchedulerNodeCollection;
using GameData.RunTime.Common;
using GameData.RunTime.NightSceneUtility;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MystiaNightAI.AI;
using MystiaNightAI.Models;
using NightScene.CookingUtility;
using NightScene.Tiles;
using UnityEngine;

namespace MystiaNightAI.Services;

// 밤 영업 중 변하지 않는 정적 데이터(레시피·음료·기구 역할·태그 규칙·유행·퀘스트·재료 메타·공략표)를 세션당 1회만 캐싱한다.
public static class NightSessionCache
{
    // 조리 기구 정적 메타 모델
    public sealed class CookerStaticMeta
    {
        public int gridIndex { get; set; }
        public int gridX { get; set; }
        public int gridY { get; set; }
        public bool isEmptyDesk { get; set; }
        public string cookerName { get; set; } = string.Empty;
        public string cookerTypeName { get; set; } = string.Empty;
        public string cookerSeriesName { get; set; } = string.Empty;
        public bool canTriggerSpecialSkill { get; set; }
        public float cookTimeMultiplier { get; set; } = 1.0f;
        public CookerRole assignedRole { get; set; } = CookerRole.Shared;
    }

    private const string preferredFeverFoodName = "미역 된장국";
    private static IntPtr cachedSessionPtr = IntPtr.Zero;

    public static bool hasActivatedFeverOnce { get; set; }
    public static RecipeSnapshot? preferredFeverRecipe { get; private set; }

    public static List<int> popLikeFoodTagIds { get; } = new();
    public static List<int> popHateFoodTagIds { get; } = new();
    public static List<int> popLikeBevTagIds { get; } = new();
    public static List<int> popHateBevTagIds { get; } = new();
    public static Dictionary<int, List<int>> tagRules { get; } = new();
    public static List<string> activeQuestLabels { get; } = new();
    public static Dictionary<int, RecipeSnapshot> dailyRecipeMetaById { get; } = new();
    public static Dictionary<int, RecipeSnapshot> obtainedRecipeMetaById { get; } = new();
    public static Dictionary<int, BeverageSnapshot> dailyBeverageMetaById { get; } = new();
    public static Dictionary<int, CookerStaticMeta> cookerMetaByIndex { get; } = new();
    public static Dictionary<int, StockItemSnapshot> ingredientMetaById { get; } = new();
    public static Dictionary<int, string> foodNameById { get; } = new();
    public static Dictionary<int, List<int>> foodTagIdsById { get; } = new();
    public static SpecialGuestGuideConfig guideConfig { get; private set; } = new();

    // 현재 밤 영업 씬의 인스턴스 포인터를 기준으로 세션 변경 시 1회 정적 캐시를 로드한다.
    public static void ensureLoaded(List<string> errors)
    {
        IntPtr currentPtr = (NightScene.SceneManager.hasInstance && NightScene.SceneManager.Instance != null)
            ? NightScene.SceneManager.Instance.Pointer
            : IntPtr.Zero;

        if (currentPtr == IntPtr.Zero)
        {
            reset();
            return;
        }

        if (currentPtr == cachedSessionPtr)
        {
            return;
        }

        reset();
        cachedSessionPtr = currentPtr;

        try
        {
            loadGlobalRulesAndQuests();
            loadDailyRecipesMeta();
            loadObtainedRecipesMeta();
            loadDailyBeveragesMeta();
            loadCookerRolesMeta();
            loadPreferredFeverRecipeMeta();
            loadGuideConfig();
        }
        catch (Exception ex)
        {
            errors.Add($"세션캐시초기화오류:{ex.Message}");
        }
    }

    // 밤 영업을 벗어났을 때 세션 캐시를 초기화한다.
    public static void reset()
    {
        if (cachedSessionPtr == IntPtr.Zero)
        {
            return;
        }

        cachedSessionPtr = IntPtr.Zero;
        hasActivatedFeverOnce = false;
        preferredFeverRecipe = null;
        popLikeFoodTagIds.Clear();
        popHateFoodTagIds.Clear();
        popLikeBevTagIds.Clear();
        popHateBevTagIds.Clear();
        tagRules.Clear();
        activeQuestLabels.Clear();
        dailyRecipeMetaById.Clear();
        obtainedRecipeMetaById.Clear();
        dailyBeverageMetaById.Clear();
        cookerMetaByIndex.Clear();
        ingredientMetaById.Clear();
        foodNameById.Clear();
        foodTagIdsById.Clear();
    }

    // 재료 ID별 정적 메타(이름·가격·등급·희귀 여부·태그)를 최초 1회만 조회해 캐싱한다.
    public static StockItemSnapshot getOrLoadIngredientMeta(int ingredientId)
    {
        if (ingredientMetaById.TryGetValue(ingredientId, out StockItemSnapshot? cached))
        {
            return cached;
        }

        ObjectLanguageBase? lang = safeCall(() => DataBaseLanguage.GetIngredientLang(ingredientId));
        Ingredient? ingData = safeCall(() => DataBaseCore.RefIngredient(ingredientId));
        List<string> tags = ingData != null ? resolveFoodTags(ingData.Tags) : new List<string>();
        int level = ingData != null ? ingData.Level : 1;

        StockItemSnapshot created = new()
        {
            id = ingredientId,
            name = getObjectLangName(lang, $"재료#{ingredientId}"),
            price = ingData != null ? ingData.TrueValue : 0,
            level = level,
            isRare = isRareItem(level, tags),
            tags = tags,
            tagIds = ingData != null ? toIntList(ingData.Tags) : new List<int>()
        };

        ingredientMetaById[ingredientId] = created;
        return created;
    }

    // Sellable 음식 객체에서 이름과 태그 ID를 캐시 기반으로 조회한다.
    public static string getCachedSellableName(Sellable? item)
    {
        if (item == null)
        {
            return string.Empty;
        }

        if (item.Type != Sellable.SellableType.Beverage &&
            foodNameById.TryGetValue(item.Id, out string? cachedName))
        {
            return cachedName;
        }

        string resolved = getObjectLangName(item.Text, $"ID#{item.Id}");
        if (item.Type != Sellable.SellableType.Beverage)
        {
            foodNameById[item.Id] = resolved;
        }
        return resolved;
    }

    // 유행 태그, 태그 충돌 규칙(TagRules), 미완료 퀘스트 라벨을 1회 로드한다.
    private static void loadGlobalRulesAndQuests()
    {
        addIntList(popLikeFoodTagIds, RunTimePlayerData.PopLikeFoodTags);
        addIntList(popHateFoodTagIds, RunTimePlayerData.PopHateFoodTags);
        addIntList(popLikeBevTagIds, RunTimePlayerData.PopLikeBevTags);
        addIntList(popHateBevTagIds, RunTimePlayerData.PopHateBevTags);

        var rulesDict = DataBaseCore.TagRules;
        if (rulesDict != null)
        {
            foreach (var pair in rulesDict)
            {
                List<int> list = new();
                if (pair.Value != null)
                {
                    foreach (int weak in pair.Value)
                    {
                        list.Add(weak);
                    }
                }
                tagRules[pair.Key] = list;
            }
        }

        HashSet<string> questLabelSet = new(StringComparer.OrdinalIgnoreCase);
        var missionsDict = RunTimeScheduler.trackingMissions;
        if (missionsDict != null)
        {
            foreach (var pair in missionsDict)
            {
                var list = pair.Value;
                if (list == null)
                {
                    continue;
                }

                foreach (RunTimeScheduler.TrackedMissionData? tracked in list)
                {
                    if (tracked == null || tracked.HasFulfilled)
                    {
                        continue;
                    }

                    MissionNode? node = safeCall(() => tracked.GetMissionReference());
                    if (node == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(node.sender))
                    {
                        questLabelSet.Add(node.sender);
                    }
                    if (!string.IsNullOrWhiteSpace(node.reciever))
                    {
                        questLabelSet.Add(node.reciever);
                    }

                    var conditions = node.finishCondition;
                    if (conditions != null)
                    {
                        foreach (MissionNode.FinishCondition cond in conditions)
                        {
                            if (cond.conditionType == MissionNode.FinishCondition.ConditionType.ServeInWork ||
                                cond.conditionType == MissionNode.FinishCondition.ConditionType.SellInWork ||
                                cond.conditionType == MissionNode.FinishCondition.ConditionType.ReachTargetCharacterKisunaLevel)
                            {
                                if (!string.IsNullOrWhiteSpace(cond.label))
                                {
                                    questLabelSet.Add(cond.label);
                                }
                                if (cond.labels != null)
                                {
                                    foreach (string lbl in cond.labels)
                                    {
                                        if (!string.IsNullOrWhiteSpace(lbl))
                                        {
                                            questLabelSet.Add(lbl);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        activeQuestLabels.AddRange(questLabelSet);
    }

    // 오늘 편성된 레시피 8종의 정적 메타(이름, 가격, 기구 타입, 조리시간, 태그, 재료)를 1회 캐싱한다.
    private static void loadDailyRecipesMeta()
    {
        IzakayaConfigure config = IzakayaConfigure.Instance;
        if (config == null || config.DailyRecipes == null)
        {
            return;
        }

        foreach (Recipe? recipe in config.DailyRecipes)
        {
            if (recipe == null)
            {
                continue;
            }

            RecipeSnapshot built = buildRecipeSnapshot(recipe, forceMinCookCount: false);
            dailyRecipeMetaById[built.id] = built;
        }
    }

    // 주방 조리 기구에 등록된 모든 보유 레시피(ObtainedRecipes/ShownRecipes)와 오늘 레시피를 통합해 정적 메타를 1회 캐싱한다.
    private static void loadObtainedRecipesMeta()
    {
        foreach (var pair in dailyRecipeMetaById)
        {
            obtainedRecipeMetaById[pair.Key] = pair.Value;
        }

        CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
        if (cookMgr == null || cookMgr.AllCookers == null)
        {
            return;
        }

        foreach (var pair in cookMgr.AllCookers)
        {
            CookController? cooker = pair.Value;
            if (cooker == null || cooker.IsEmptyDesk)
            {
                continue;
            }

            registerObtainedRecipesFromArray(cooker.ObtainedRecipes);
            registerObtainedRecipesFromArray(cooker.ShownRecipes);
        }
    }

    // 조리 기구 레시피 배열의 각 레시피를 중복 없이 obtainedRecipeMetaById에 등록한다.
    private static void registerObtainedRecipesFromArray(Il2CppReferenceArray<Recipe>? recipes)
    {
        if (recipes == null)
        {
            return;
        }

        for (int i = 0; i < recipes.Length; i++)
        {
            Recipe? recipe = recipes[i];
            if (recipe == null || obtainedRecipeMetaById.ContainsKey(recipe.Id))
            {
                continue;
            }

            obtainedRecipeMetaById[recipe.Id] = buildRecipeSnapshot(recipe, forceMinCookCount: true);
        }
    }

    // Recipe 객체를 정적 메타 스냅샷(RecipeSnapshot)으로 변환한다.
    private static RecipeSnapshot buildRecipeSnapshot(Recipe recipe, bool forceMinCookCount)
    {
        List<string> ingNames = new();
        List<int> ingIds = new();
        if (recipe.Ingredients != null)
        {
            foreach (int ingId in recipe.Ingredients)
            {
                ingIds.Add(ingId);
                ingNames.Add(getOrLoadIngredientMeta(ingId).name);
            }
        }

        Sellable? foodObj = recipe.Food;
        string foodName = getCachedSellableName(foodObj);
        List<int> foodTags = foodObj != null ? toIntList(foodObj.Tags) : new List<int>();
        if (foodObj != null)
        {
            foodNameById[foodObj.Id] = foodName;
            foodTagIdsById[foodObj.Id] = foodTags;
        }

        return new RecipeSnapshot
        {
            id = recipe.Id,
            foodId = recipe.FoodID,
            foodName = foodName,
            basePrice = foodObj != null ? foodObj.TrueValue : 0,
            cookerTypeName = recipe.CookerType.ToString(),
            cookTime = recipe.CookTime,
            cookCount = forceMinCookCount ? Math.Max(1, recipe.CookCount) : recipe.CookCount,
            foodTagIds = foodTags,
            foodBanTagIds = foodObj != null ? toIntList(foodObj.BanTags) : new List<int>(),
            ingredientIds = ingIds,
            ingredientCount = ingIds.Count,
            ingredientNames = ingNames
        };
    }

    // 초반 및 유휴 피버 점화용 확정 레시피(미역 된장국)를 오늘 레시피 또는 조리 기구 레시피 목록에서 찾아 캐싱한다.
    private static void loadPreferredFeverRecipeMeta()
    {
        foreach (RecipeSnapshot snap in dailyRecipeMetaById.Values)
        {
            if (isPreferredFeverFoodName(snap.foodName))
            {
                preferredFeverRecipe = snap;
                return;
            }
        }

        CookSystemManager? cookMgr = CookSystemManager.hasInstance ? CookSystemManager.Instance : null;
        if (cookMgr == null || cookMgr.AllCookers == null)
        {
            return;
        }

        foreach (var pair in cookMgr.AllCookers)
        {
            CookController? cooker = pair.Value;
            if (cooker == null || cooker.IsEmptyDesk)
            {
                continue;
            }

            RecipeSnapshot? found = findPreferredRecipeInArray(cooker.ShownRecipes) ??
                                    findPreferredRecipeInArray(cooker.ObtainedRecipes);
            if (found != null)
            {
                preferredFeverRecipe = found;
                return;
            }
        }
    }

    // 조리 기구 레시피 배열에서 미역 된장국 레시피를 탐색한다.
    private static RecipeSnapshot? findPreferredRecipeInArray(Il2CppReferenceArray<Recipe>? recipes)
    {
        if (recipes == null)
        {
            return null;
        }

        for (int i = 0; i < recipes.Length; i++)
        {
            Recipe? recipe = recipes[i];
            if (recipe == null)
            {
                continue;
            }

            string foodName = getCachedSellableName(recipe.Food);
            if (isPreferredFeverFoodName(foodName))
            {
                return buildRecipeSnapshot(recipe, forceMinCookCount: true);
            }
        }

        return null;
    }

    // 음식명이 확정 피버 레시피(미역 된장국)와 일치하는지 공백을 무시해 판별한다.
    private static bool isPreferredFeverFoodName(string? foodName)
    {
        if (string.IsNullOrWhiteSpace(foodName))
        {
            return false;
        }

        string normalized = foodName.Replace(" ", string.Empty);
        return string.Equals(normalized, preferredFeverFoodName.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    // 오늘 편성된 음료 8종의 정적 메타(이름, 가격, 등급, 희귀여부, 태그)를 1회 캐싱한다.
    private static void loadDailyBeveragesMeta()
    {
        IzakayaConfigure config = IzakayaConfigure.Instance;
        if (config == null || config.DailyBeverages == null)
        {
            return;
        }

        foreach (Sellable? bev in config.DailyBeverages)
        {
            if (bev == null)
            {
                continue;
            }

            List<int> bevTagIds = collectSellableTagIds(bev);
            List<string> bevTags = resolveBevTags(bev.Tags);
            int bevLevel = bev.Level;

            dailyBeverageMetaById[bev.Id] = new BeverageSnapshot
            {
                id = bev.Id,
                name = getObjectLangName(bev.Text, $"음료#{bev.Id}"),
                price = bev.TrueValue,
                stockCount = RunTimeStorage.GetBeverageCountById(bev.Id),
                level = bevLevel,
                isRare = isRareItem(bevLevel, bevTags),
                tags = bevTags,
                tagIds = bevTagIds
            };
        }
    }

    // 주방 조리 기구들의 정적 메타를 수집하고 2대 이상 기구 역할 분리(CookerRoleAllocator)를 1회 실행한다.
    private static void loadCookerRolesMeta()
    {
        CookSystemManager cookMgr = CookSystemManager.Instance;
        if (cookMgr == null || cookMgr.AllCookers == null)
        {
            return;
        }

        List<CookerSnapshot> tempSnapshots = new();
        foreach (var pair in cookMgr.AllCookers)
        {
            CookController? cooker = pair.Value;
            if (cooker == null)
            {
                continue;
            }

            Cooker? cookerInfo = cooker.Cooker;
            tempSnapshots.Add(new CookerSnapshot
            {
                gridIndex = cooker.GridIndex,
                gridX = cooker.GridPosition.x,
                gridY = cooker.GridPosition.y,
                isEmptyDesk = cooker.IsEmptyDesk,
                cookerName = cooker.IsEmptyDesk
                    ? "빈조리대"
                    : getObjectLangName(cookerInfo != null ? cookerInfo.Text : null, cookerInfo != null ? cookerInfo.Type.ToString() : "조리기구"),
                cookerTypeName = cookerInfo != null ? cookerInfo.Type.ToString() : "None",
                cookerSeriesName = cookerInfo != null ? cookerInfo.Series.ToString() : "Base",
                canTriggerSpecialSkill = cookerInfo != null && cookerInfo.CanTriggerSpecialCookerSkill,
                cookTimeMultiplier = cookerInfo != null && cookerInfo.CookTimeMultiplier > 0f ? cookerInfo.CookTimeMultiplier : 1.0f
            });
        }

        CookerRoleAllocator.assignRoles(tempSnapshots);

        foreach (CookerSnapshot snap in tempSnapshots)
        {
            cookerMetaByIndex[snap.gridIndex] = new CookerStaticMeta
            {
                gridIndex = snap.gridIndex,
                gridX = snap.gridX,
                gridY = snap.gridY,
                isEmptyDesk = snap.isEmptyDesk,
                cookerName = snap.cookerName,
                cookerTypeName = snap.cookerTypeName,
                cookerSeriesName = snap.cookerSeriesName,
                canTriggerSpecialSkill = snap.canTriggerSpecialSkill,
                cookTimeMultiplier = snap.cookTimeMultiplier,
                assignedRole = snap.assignedRole
            };
        }
    }

    // BepInEx\plugins\special_guest_guides.json에서 희귀 손님 고정 공략표를 1회 로드한다.
    private static void loadGuideConfig()
    {
        string guidePath = Path.Combine(Paths.PluginPath, "special_guest_guides.json");
        guideConfig = SpecialGuestGuideTable.loadFromFile(guidePath);
    }

    // Sellable의 정적 태그(Tags)와 가격 기반 동적 태그(PriceTag)를 중복 없이 합쳐 반환한다.
    internal static List<int> collectSellableTagIds(Sellable? item)
    {
        List<int> merged = new();
        if (item == null)
        {
            return merged;
        }

        HashSet<int> seen = new();
        Il2CppStructArray<int>? baseTags = safeCall(() => item.Tags);
        if (baseTags != null)
        {
            foreach (int tag in baseTags)
            {
                if (seen.Add(tag))
                {
                    merged.Add(tag);
                }
            }
        }

        Il2CppSystem.Collections.Generic.List<int>? priceTags = safeCall(() => item.PriceTag);
        if (priceTags != null)
        {
            for (int i = 0; i < priceTags.Count; i++)
            {
                int tag = priceTags[i];
                if (seen.Add(tag))
                {
                    merged.Add(tag);
                }
            }
        }

        return merged;
    }

    // 아이템 등급(Lv.4 이상) 또는 '전설적'/'고급' 태그를 기준으로 희귀 여부를 판별한다.
    internal static bool isRareItem(int level, List<string> tags)
    {
        if (level >= 4)
        {
            return true;
        }

        foreach (string tag in tags)
        {
            if (string.Equals(tag, "전설적", StringComparison.Ordinal) ||
                string.Equals(tag, "고급", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // 음식 태그 ID 배열을 빈 문자열 없는 태그 이름 리스트로 변환한다.
    internal static List<string> resolveFoodTags(Il2CppStructArray<int>? tagIds)
    {
        List<string> list = new();
        if (tagIds == null)
        {
            return list;
        }

        foreach (int tagId in tagIds)
        {
            string resolved = resolveSingleFoodTag(tagId);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                list.Add(resolved);
            }
        }

        return list;
    }

    // 음료 태그 ID 배열을 빈 문자열 없는 태그 이름 리스트로 변환한다.
    internal static List<string> resolveBevTags(Il2CppStructArray<int>? tagIds)
    {
        List<string> list = new();
        if (tagIds == null)
        {
            return list;
        }

        foreach (int tagId in tagIds)
        {
            string resolved = resolveSingleBevTag(tagId);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                list.Add(resolved);
            }
        }

        return list;
    }

    // 단일 음식 태그 ID(음수 동적 태그 -3 고가/-2 저가/-1 대량 포함)를 현지화 문자열로 변환한다.
    internal static string resolveSingleFoodTag(int tagId)
    {
        if (tagId == int.MinValue)
        {
            return string.Empty;
        }

        string? text = safeCall(() => DataBaseLanguage.GetFoodTag(tagId));
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
    }

    // 단일 음료 태그 ID(음수 동적 태그 -1 무알콜/-2 저렴함/-3 비쌈 포함)를 현지화 문자열로 변환한다.
    internal static string resolveSingleBevTag(int tagId)
    {
        if (tagId == int.MinValue)
        {
            return string.Empty;
        }

        string? text = safeCall(() => DataBaseLanguage.GetBeverageTag(tagId));
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
    }

    // ObjectLanguageBase에서 이름을 읽고 비어 있으면 대체 문자열을 반환한다.
    internal static string getObjectLangName(ObjectLanguageBase? lang, string fallback)
    {
        if (lang == null)
        {
            return fallback;
        }

        string? name = safeCall(() => lang.Name);
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }

    // Il2Cpp 정수 배열을 C# List<int>로 변환한다.
    internal static List<int> toIntList(Il2CppStructArray<int>? arr)
    {
        List<int> list = new();
        if (arr == null)
        {
            return list;
        }

        foreach (int v in arr)
        {
            list.Add(v);
        }

        return list;
    }

    // Il2Cpp List<int>의 요소를 대상 C# List<int>에 추가한다.
    internal static void addIntList(List<int> dest, Il2CppSystem.Collections.Generic.List<int>? src)
    {
        if (src == null)
        {
            return;
        }

        foreach (int v in src)
        {
            dest.Add(v);
        }
    }

    // 예외 가능성이 있는 Il2Cpp 호출을 감싸 기본값을 반환한다.
    internal static T? safeCall<T>(Func<T> getter) where T : class
    {
        try
        {
            return getter();
        }
        catch
        {
            return null;
        }
    }

    // 문자열 반환 Il2Cpp 호출을 감싸 실패 시 대체 문자열을 반환한다.
    internal static string safeText(Func<string> getter, string fallback)
    {
        try
        {
            string value = getter();
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }
}
