using System.Collections.Generic;

namespace MystiaNightAI.Models;

// 희귀 손님 고정 공략표 전체 설정 루트 모델
public sealed class SpecialGuestGuideConfig
{
    public List<SpecialGuestGuideEntry> guides { get; set; } = new();
}

// 개별 희귀 손님(ID 또는 이름 기준)의 고정 공략 요리·추가재료·음료 목록 모델
public sealed class SpecialGuestGuideEntry
{
    public int specialGuestId { get; set; } = -1;
    public string guestName { get; set; } = string.Empty;
    public List<SpecialGuestFoodGuide> foodPlans { get; set; } = new();
    public List<string> beverageNames { get; set; } = new();
}

// 고정 공략에 담긴 요리 1건(단일/복수 요리 후보, 단일/복수 추가 재료 조합, 단일/복수 주문 태그 조건 포함) 모델
public sealed class SpecialGuestFoodGuide
{
    public int foodId { get; set; } = -1;
    public string foodName { get; set; } = string.Empty;
    public List<string>? foodNames { get; set; }
    public List<string> extraIngredientNames { get; set; } = new();
    public List<List<string>>? extraIngredientOptions { get; set; }
    public string requiredFoodTagName { get; set; } = string.Empty;
    public List<string>? requiredFoodTagNames { get; set; }
}
