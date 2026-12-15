using System.Collections.Generic;

namespace MystiaNightAI.Models;

// 낮 시간(DayScene)에서 화면 오버레이 및 스냅샷 덤프에 표시할 종합 상태 모델
public sealed class DayStateSnapshot
{
    public string capturedTimeText { get; set; } = string.Empty;
    public bool isInDayScene { get; set; }
    public string gamePhaseName { get; set; } = string.Empty;
    public string dateText { get; set; } = string.Empty;
    public int actualDay { get; set; }
    public long fund { get; set; }
    public int playerLevel { get; set; }
    public int remainActions { get; set; }
    public int totalActions { get; set; }
    public string currentMapLabel { get; set; } = string.Empty;
    public string currentMapName { get; set; } = string.Empty;

    // 1. 인연(호감도) 5레벨 미만 NPC 목록
    public List<DayNpcBondSnapshot> underLevel5Npcs { get; set; } = new();
    public int totalSpecialNpcCount { get; set; }

    // 2. 채집 대행(5레벨 해금) 미진행 NPC 목록
    public List<DayCommissionNpcSnapshot> pendingCommissionNpcs { get; set; } = new();
    public int activeCommissionCount { get; set; }

    // 3. 오늘 아직 들리지 않은 상점 목록
    public List<DayShopSnapshot> unvisitedShops { get; set; } = new();
    public int visitedShopCount { get; set; }

    // 4. 수행 가능한 퀘스트(완료 보고 가능 / 진행 중) 목록
    public List<DayQuestSnapshot> quests { get; set; } = new();

    // 5. 오늘 대화·진입으로 진행 가능한 이벤트/인연 레벨업 목록
    public List<DayEventOpportunitySnapshot> availableEvents { get; set; } = new();

    public string errorMessage { get; set; } = string.Empty;
}

// 인연 5레벨 미만 희귀 NPC 상태 모델
public sealed class DayNpcBondSnapshot
{
    public int guestId { get; set; }
    public string npcKey { get; set; } = string.Empty;
    public string name { get; set; } = string.Empty;
    public int bondLevel { get; set; }
    public int bondExp { get; set; }
    public int maxBondExp { get; set; }
    public bool isExpFull { get; set; }
    public bool isPresentToday { get; set; }
    public string mapLabel { get; set; } = string.Empty;
    public string mapName { get; set; } = string.Empty;
    public bool hasChattedToday { get; set; }
    public bool hasInvitedToday { get; set; }
    public bool hasIngredientRequestedToday { get; set; }
    public bool hasBeverageRequestedToday { get; set; }
    public bool hasEventOrMission { get; set; }
}

// 채집 대행 미진행(5레벨 달성 & 채집 구역 보유) NPC 상태 모델
public sealed class DayCommissionNpcSnapshot
{
    public int guestId { get; set; }
    public string npcKey { get; set; } = string.Empty;
    public string name { get; set; } = string.Empty;
    public string commissionAreaLabel { get; set; } = string.Empty;
    public string commissionAreaName { get; set; } = string.Empty;
    public bool isPresentToday { get; set; }
    public string mapLabel { get; set; } = string.Empty;
    public string mapName { get; set; } = string.Empty;
    public bool hasChattedToday { get; set; }
}

// 오늘 미방문 상점 상태 모델
public sealed class DayShopSnapshot
{
    public string merchantKey { get; set; } = string.Empty;
    public string displayName { get; set; } = string.Empty;
    public string mapLabel { get; set; } = string.Empty;
    public string mapName { get; set; } = string.Empty;
    public bool isPresentToday { get; set; }
    public int productCount { get; set; }
    public float priceMultiplier { get; set; } = 1.0f;
}

// 진행중 퀘스트 표시 카테고리 (기타 -> 첸 점포확장 자금 -> NPC 음식 먹이기 순)
public enum DayQuestCategory
{
    Other = 0,
    ChenShopExpandFund = 1,
    FeedNpc = 2
}

// 진행 중이거나 완료 보고 가능한 퀘스트 상태 모델
public sealed class DayQuestSnapshot
{
    public string missionLabel { get; set; } = string.Empty;
    public string title { get; set; } = string.Empty;
    public string statusName { get; set; } = string.Empty;
    public bool isFulfilled { get; set; }
    public bool isDueToday { get; set; }
    public int remainingDays { get; set; } = -1;
    public string senderName { get; set; } = string.Empty;
    public string receiverName { get; set; } = string.Empty;
    public string targetMapName { get; set; } = string.Empty;
    public DayQuestCategory category { get; set; } = DayQuestCategory.Other;
    public string feedNpcName { get; set; } = string.Empty;
    public List<string> conditionTexts { get; set; } = new();
}

// 오늘 대화 또는 맵 진입으로 발동 가능한 이벤트·인연 레벨업 기회 모델
public sealed class DayEventOpportunitySnapshot
{
    public string kind { get; set; } = string.Empty;
    public string targetName { get; set; } = string.Empty;
    public string mapName { get; set; } = string.Empty;
    public string detail { get; set; } = string.Empty;
}
