using System.Collections.Generic;

namespace MystiaNightAI.Models;

// AI가 결정할 수 있는 밤 영업 행동 유형 열거형
public enum ActionKind
{
    ActivateFever = 0,
    FeverCookSimple = 1,
    FeverDiscardFood = 2,
    ExtractCookedFood = 3,
    ServeOrder = 4,
    CookOrder = 5,
    FetchBeverage = 6,
    Idle = 7,
    ReturnBeverage = 8
}

// 주방 조리 기구에 배정된 역할 구분 열거형
public enum CookerRole
{
    Shared = 0,
    SpecialOnly = 1,
    NormalAndFever = 2
}

// 현재 매장 혼잡도 및 시간 여유 수준 열거형
public enum BusyLevel
{
    Relaxed = 0,
    Normal = 1,
    Busy = 2
}

// AI가 산출한 단일 우선순위 행동 계획 모델
public sealed class PlannedAction
{
    public int rank { get; set; }
    public double priorityScore { get; set; }
    public ActionKind actionKind { get; set; }
    public string title { get; set; } = string.Empty;
    public string reason { get; set; } = string.Empty;
    public int targetDeskCode { get; set; } = -1;
    public string targetGuestName { get; set; } = string.Empty;
    public int targetCookerIndex { get; set; } = -1;
    public string targetCookerName { get; set; } = string.Empty;
    public int recipeId { get; set; } = -1;
    public string recipeName { get; set; } = string.Empty;
    public List<int> baseIngredientIds { get; set; } = new();
    public List<int> extraIngredientIds { get; set; } = new();
    public List<string> extraIngredientNames { get; set; } = new();
    public int beverageId { get; set; } = -1;
    public string beverageName { get; set; } = string.Empty;
    public int estimatedPrice { get; set; }
    public float estimatedCookSeconds { get; set; }
    public int expectedTagMatches { get; set; }
    public string busyLevelText { get; set; } = string.Empty;
}

// 레시피와 추가 재료 조합 평가 결과 모델
public sealed class FoodPlanCandidate
{
    public RecipeSnapshot recipe { get; set; } = new();
    public List<StockItemSnapshot> extraIngredients { get; set; } = new();
    public List<int> finalTagIds { get; set; } = new();
    public int estimatedPrice { get; set; }
    public float estimatedCookSeconds { get; set; }
    public double score { get; set; }
    public bool matchedRequiredTag { get; set; }
    public int matchedLikeTagCount { get; set; }
    public string reason { get; set; } = string.Empty;
}
