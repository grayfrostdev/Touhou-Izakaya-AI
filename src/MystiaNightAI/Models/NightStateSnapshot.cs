using System.Collections.Generic;

namespace MystiaNightAI.Models;

// 밤 영업 한 프레임(또는 스냅샷 시점)에서 수집한 전체 상태 모델
public sealed class NightStateSnapshot
{
    public bool isInNightScene { get; set; }
    public string capturedTimeText { get; set; } = string.Empty;
    public bool isIzakayaClosing { get; set; }
    public int remainingNightSeconds { get; set; }
    public int currentCombo { get; set; }
    public bool hasPlayerPosition { get; set; }
    public int playerGridX { get; set; }
    public int playerGridY { get; set; }
    public int occupiedDeskCount { get; set; }
    public int maxDeskCount { get; set; }
    public List<int> popLikeFoodTagIds { get; set; } = new();
    public List<int> popHateFoodTagIds { get; set; } = new();
    public List<int> popLikeBevTagIds { get; set; } = new();
    public List<int> popHateBevTagIds { get; set; } = new();
    public Dictionary<int, List<int>> tagRules { get; set; } = new();
    public List<string> activeQuestLabels { get; set; } = new();
    public SongBuffSnapshot songBuff { get; set; } = new();
    public bool isAnySpellOrBuffActive { get; set; }
    public bool isSpellCutinPlaying { get; set; }
    public int pendingSpellQueueCount { get; set; }
    public bool hasStunnedPartner { get; set; }
    public List<ActiveBuffSnapshot> activeBuffs { get; set; } = new();
    public List<GuestSnapshot> guests { get; set; } = new();
    public List<CookerSnapshot> cookers { get; set; } = new();
    public TraySnapshot tray { get; set; } = new();
    public List<StockItemSnapshot> ingredients { get; set; } = new();
    public List<RecipeSnapshot> dailyRecipes { get; set; } = new();
    public List<RecipeSnapshot> allRecipes { get; set; } = new();
    public List<BeverageSnapshot> dailyBeverages { get; set; } = new();
    public bool hasActivatedFeverOnce { get; set; }
    public RecipeSnapshot? preferredFeverRecipe { get; set; }
    public List<PlannedAction> plannedActions { get; set; } = new();
    public List<WaitingAction> waitingActions { get; set; } = new();
    public string errorMessage { get; set; } = string.Empty;
}

// 노래·열정·피버·참새의 노래 등 음악 기반 버프 상태 모델
public sealed class SongBuffSnapshot
{
    public int passion { get; set; }
    public int currentMusicLevel { get; set; }
    public bool isFeverActive { get; set; }
    public int feverRemainSeconds { get; set; }
    public bool isSparrowTuneActive { get; set; }
    public int sparrowTuneRemainSeconds { get; set; }
    public bool isFreeCook { get; set; }
    public bool isPatientFrozen { get; set; }
    public bool isThrowDeliver { get; set; }
}

// 현재 활성화된 스펠카드, 노래 버프, 디버프, UI 상시 버프 개별 항목 모델
public sealed class ActiveBuffSnapshot
{
    public string buffTypeName { get; set; } = string.Empty;
    public string displayName { get; set; } = string.Empty;
    public string category { get; set; } = string.Empty;
    public bool isSongBuff { get; set; }
    public bool isSpecialGuestSpell { get; set; }
    public int remainSeconds { get; set; } = -1;
    public int remainCount { get; set; } = -1;
    public string description { get; set; } = string.Empty;
}

// 좌석에 착석한 손님(그룹) 및 인내심·기분·선호/기피·예산·좌석 위치·퀘스트/유대 상태 모델
public sealed class GuestSnapshot
{
    public int deskCode { get; set; }
    public bool hasTablePosition { get; set; }
    public int tableGridX { get; set; }
    public int tableGridY { get; set; }
    public string seatPositionsText { get; set; } = string.Empty;
    public int distanceFromPlayer { get; set; } = -1;
    public string guestName { get; set; } = string.Empty;
    public bool isSpecial { get; set; }
    public int specialGuestId { get; set; } = -1;
    public string specialGuestStringId { get; set; } = string.Empty;
    public bool isQuestTarget { get; set; }
    public string questReason { get; set; } = string.Empty;
    public bool canTriggerSpellCard { get; set; }
    public int bondLevel { get; set; }
    public int bondExp { get; set; }
    public float enduranceLimit { get; set; } = 1.0f;
    public bool isOrdering { get; set; }
    public int mood { get; set; }
    public int currentPatient { get; set; }
    public int maxPatient { get; set; }
    public int baseFund { get; set; }
    public int maxFund { get; set; }
    public int extraFund { get; set; }
    public List<string> likeFoodTags { get; set; } = new();
    public List<string> hateFoodTags { get; set; } = new();
    public List<string> likeBevTags { get; set; } = new();
    public List<string> hateBevTags { get; set; } = new();
    public List<int> likeFoodTagIds { get; set; } = new();
    public List<int> hateFoodTagIds { get; set; } = new();
    public List<int> likeBevTagIds { get; set; } = new();
    public List<int> hateBevTagIds { get; set; } = new();
    public OrderSnapshot? currentOrder { get; set; }
}

// 손님의 최상단 주문(일반 손님 구체 메뉴 또는 희귀 손님 태그 요구) 및 좌석 위치 상태 모델
public sealed class OrderSnapshot
{
    public int deskCode { get; set; }
    public bool hasTablePosition { get; set; }
    public int tableGridX { get; set; }
    public int tableGridY { get; set; }
    public string orderTypeName { get; set; } = string.Empty;
    public bool isSpecialOrder { get; set; }
    public bool isFreeOrder { get; set; }
    public bool isFullfilled { get; set; }
    public bool needsFood { get; set; }
    public bool needsBeverage { get; set; }
    public bool isFoodOccupiedByPartnerCook { get; set; }
    public bool isFoodOccupiedByPartnerWaitress { get; set; }
    public bool isBeverageOccupiedByPartnerBarmaid { get; set; }
    public string requestFoodText { get; set; } = string.Empty;
    public int requestFoodIdOrTag { get; set; }
    public string requestBeverageText { get; set; } = string.Empty;
    public int requestBeverageIdOrTag { get; set; }
    public string servedFoodText { get; set; } = string.Empty;
    public string servedBeverageText { get; set; } = string.Empty;
}

// 주방에 배치된 개별 조리 기구의 단계, 진행도, 현재 레시피, 역할 구분 및 완성물 상태 모델
public sealed class CookerSnapshot
{
    public int gridIndex { get; set; }
    public int gridX { get; set; }
    public int gridY { get; set; }
    public bool isEmptyDesk { get; set; }
    public string cookerName { get; set; } = string.Empty;
    public string cookerTypeName { get; set; } = string.Empty;
    public string cookerSeriesName { get; set; } = string.Empty;
    public bool canTriggerSpecialSkill { get; set; }
    public bool canPartnerUse { get; set; }
    public float cookTimeMultiplier { get; set; } = 1.0f;
    public CookerRole assignedRole { get; set; } = CookerRole.Shared;
    public string phaseName { get; set; } = string.Empty;
    public float cookingProgress { get; set; }
    public string chosenRecipeName { get; set; } = string.Empty;
    public string resultName { get; set; } = string.Empty;
}

// 미스티아가 들고 있는 서빙 트레이의 슬롯 용량 및 보유 아이템 상태 모델
public sealed class TraySnapshot
{
    public int trayMaxNum { get; set; }
    public bool isTrayEmpty { get; set; }
    public bool isTrayFull { get; set; }
    public List<FoodItemSnapshot> items { get; set; } = new();
}

// 완성된 음식/음료(Sellable) 단건 상태 모델
public sealed class FoodItemSnapshot
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public string sellableTypeName { get; set; } = string.Empty;
    public List<string> tags { get; set; } = new();
    public List<int> tagIds { get; set; } = new();
}

// 오늘 영업 메뉴에 편성된 레시피와 필요 재료 목록 모델
public sealed class RecipeSnapshot
{
    public int id { get; set; }
    public int foodId { get; set; }
    public string foodName { get; set; } = string.Empty;
    public int basePrice { get; set; }
    public string cookerTypeName { get; set; } = string.Empty;
    public float cookTime { get; set; }
    public int cookCount { get; set; }
    public List<int> foodTagIds { get; set; } = new();
    public List<int> foodBanTagIds { get; set; } = new();
    public List<int> ingredientIds { get; set; } = new();
    public int ingredientCount { get; set; }
    public List<string> ingredientNames { get; set; } = new();
}

// 오늘 영업 메뉴에 편성된 음료, 잔여 재고, 가격 및 태그 모델
public sealed class BeverageSnapshot
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public int price { get; set; }
    public int stockCount { get; set; }
    public int level { get; set; }
    public bool isRare { get; set; }
    public List<string> tags { get; set; } = new();
    public List<int> tagIds { get; set; } = new();
}

// 인벤토리(재료·보유 음식·보유 음료)의 ID, 이름, 수량, 가격, 등급 및 태그 모델
public sealed class StockItemSnapshot
{
    public int id { get; set; }
    public string name { get; set; } = string.Empty;
    public int count { get; set; }
    public int price { get; set; }
    public int level { get; set; }
    public bool isRare { get; set; }
    public List<string> tags { get; set; } = new();
    public List<int> tagIds { get; set; } = new();
}

// 지금 당장 실행할 수 없어 조건 충족을 기다려야 하는 작업의 대기 사유
public enum WaitingReason
{
    WaitingFeverAutoTrigger,
    WaitingCookingFinish,
    WaitingIdleCooker,
    WaitingTraySpace,
    WaitingThrowBuff,
    WaitingPartner
}

// 즉시 실행 큐에서 분리되어 조건 충족(조리 완료·기구 비움·트레이 여유·버프 등)을 기다리는 대기열 항목 모델
public sealed class WaitingAction
{
    public WaitingReason waitingReason { get; set; }
    public double priorityScore { get; set; }
    public int targetDeskCode { get; set; } = -1;
    public int targetCookerIndex { get; set; } = -1;
    public string title { get; set; } = string.Empty;
    public string detail { get; set; } = string.Empty;
    public float progress { get; set; } = -1f;
}
