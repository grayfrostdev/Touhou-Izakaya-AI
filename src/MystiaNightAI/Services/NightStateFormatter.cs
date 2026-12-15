using System;
using System.Collections.Generic;
using System.Text;
using MystiaNightAI.Models;

namespace MystiaNightAI.Services;

// NightStateSnapshot 데이터를 화면 오버레이와 Num3 스냅샷 파일 출력 형식(사용자 지정 필터 반영)으로 변환한다.
public static class NightStateFormatter
{
    private const int lowStockThreshold = 50;

    // 화면 좌상단 오버레이에 표시할 간결한 실시간 요약 및 AI 상위 5개 우선순위 행동 텍스트를 생성한다.
    public static string formatOverlayText(
        NightStateSnapshot snapshot,
        bool isAutoPlayEnabled,
        string autoPlayStatusText = "")
    {
        StringBuilder sb = new();
        string autoLabel = isAutoPlayEnabled
            ? (string.IsNullOrWhiteSpace(autoPlayStatusText) ? "ON" : $"ON({autoPlayStatusText})")
            : "OFF";
        sb.AppendLine($"시각: {snapshot.capturedTimeText} | 자동영업: {autoLabel}");

        if (!snapshot.isInNightScene)
        {
            sb.AppendLine("상태: 밤 영업 씬이 아닙니다. (밤 영업 진입 시 실시간 수집 시작)");
            return sb.ToString();
        }

        string closingTag = snapshot.isIzakayaClosing ? " [마감중]" : string.Empty;
        sb.AppendLine($"좌석:{snapshot.occupiedDeskCount}/{snapshot.maxDeskCount}{closingTag} | 남은시간:{snapshot.remainingNightSeconds}s | 콤보:{snapshot.currentCombo}");
        sb.AppendLine();

        // 1. AI 상위 5개 우선순위 행동
        string busyText = snapshot.plannedActions.Count > 0 ? snapshot.plannedActions[0].busyLevelText : "보통";
        sb.AppendLine($"--- [AI 상위 5개 우선순위 행동 (혼잡도:{busyText})] ---");
        if (snapshot.plannedActions.Count == 0)
        {
            sb.AppendLine("  계산된 행동 없음");
        }
        else
        {
            foreach (PlannedAction act in snapshot.plannedActions)
            {
                sb.AppendLine($"  {act.rank}. {act.title}");
                sb.AppendLine($"     사유: {act.reason}");
            }
        }
        if (snapshot.waitingActions.Count > 0)
        {
            sb.AppendLine($"--- [기다려야 하는 작업 대기열] ({snapshot.waitingActions.Count}건) ---");
            int waitLimit = Math.Min(5, snapshot.waitingActions.Count);
            for (int i = 0; i < waitLimit; i++)
            {
                WaitingAction wait = snapshot.waitingActions[i];
                sb.AppendLine($"  - [{wait.waitingReason}] {wait.title} ({wait.detail})");
            }
        }
        sb.AppendLine();

        // 2. 조리 기구 (Idle 제외, 좌표·배율 제거)
        List<CookerSnapshot> activeCookers = filterActiveCookers(snapshot.cookers);
        sb.AppendLine($"--- [작업 중 조리 기구] ({activeCookers.Count}대) ---");
        if (activeCookers.Count == 0)
        {
            sb.AppendLine("  작업 중인 조리 기구 없음");
        }
        else
        {
            foreach (CookerSnapshot cooker in activeCookers)
            {
                string roleTag = toCookerRoleLabel(cooker.assignedRole);
                string detail = string.IsNullOrEmpty(cooker.resultName) ? cooker.chosenRecipeName : cooker.resultName;
                string prog = string.Equals(cooker.phaseName, "Cooking", StringComparison.OrdinalIgnoreCase)
                    ? $" ({cooker.cookingProgress * 100f:0}%)"
                    : string.Empty;
                sb.AppendLine($"  [{cooker.gridIndex}][{roleTag}] {cooker.cookerName}: {cooker.phaseName}{prog} {detail}");
            }
        }
        sb.AppendLine();

        // 3. 희귀 손님 스펠카드(시간 부족한 순) 및 노래/피버 버프 통합 표시
        SongBuffSnapshot song = snapshot.songBuff;
        string feverTxt = song.isFeverActive ? $"ON({song.feverRemainSeconds}s)" : "OFF";
        string sparrowTxt = song.isSparrowTuneActive ? $"ON({song.sparrowTuneRemainSeconds}s)" : "OFF";
        List<ActiveBuffSnapshot> specialSpells = filterSpecialGuestSpells(snapshot.activeBuffs);
        string cutinTxt = snapshot.isSpellCutinPlaying ? " [컷인중]" : string.Empty;
        sb.AppendLine($"--- [희귀 스펠카드 / 노래·피버 버프] (스펠 {specialSpells.Count}건{cutinTxt}) ---");
        if (specialSpells.Count == 0)
        {
            sb.AppendLine("  - [스펠] 발동 중인 희귀 손님 스펠카드 없음");
        }
        else
        {
            foreach (ActiveBuffSnapshot spell in specialSpells)
            {
                string durationTxt = formatBuffDurationShort(spell);
                sb.AppendLine($"  - [스펠] {spell.displayName} ({durationTxt})");
            }
        }
        sb.AppendLine($"  - [노래/피버] 열정:{song.passion} | 단계:{song.currentMusicLevel} | 피버:{feverTxt} | 참새노래:{sparrowTxt}");
        sb.AppendLine();

        // 4. 손님 / 주문 / 인내심 / 기분 / 남은 예산 (좌표 제거)
        sb.AppendLine($"--- [손님 / 주문] ({snapshot.guests.Count}팀) ---");
        if (snapshot.guests.Count == 0)
        {
            sb.AppendLine("  착석 손님 없음");
        }
        else
        {
            foreach (GuestSnapshot guest in snapshot.guests)
            {
                string kind = formatGuestKindShort(guest);
                int budget = computeGuestBudget(guest);
                sb.AppendLine($"  #{guest.deskCode} [{kind}] {guest.guestName} | 인내:{guest.currentPatient}/{guest.maxPatient} | 기분:{guest.mood} | 예산:{budget}");
                if (guest.currentOrder != null)
                {
                    OrderSnapshot ord = guest.currentOrder;
                    string foodReq = string.IsNullOrEmpty(ord.requestFoodText) ? "-" : ord.requestFoodText;
                    string bevReq = string.IsNullOrEmpty(ord.requestBeverageText) ? "-" : ord.requestBeverageText;
                    string servedF = string.IsNullOrEmpty(ord.servedFoodText) ? "미제공" : ord.servedFoodText;
                    string servedB = string.IsNullOrEmpty(ord.servedBeverageText) ? "미제공" : ord.servedBeverageText;
                    sb.AppendLine($"    주문: 음식[{foodReq}->{servedF}] / 음료[{bevReq}->{servedB}]");
                }
                else
                {
                    sb.AppendLine(guest.isOrdering ? "    주문: 고민 중" : "    주문: 없음");
                }
            }
        }
        sb.AppendLine();

        // 5. 희귀 또는 50개 미만 재료·음료 요약 (트레이 및 오늘 레시피는 표시 제외)
        List<StockItemSnapshot> alertIngredients = filterRareOrLowStock(snapshot.ingredients);
        List<BeverageSnapshot> alertDailyBevs = filterRareOrLowBeverages(snapshot.dailyBeverages);
        sb.AppendLine($"--- [희귀 / 50개 미만 재고] ---");
        sb.AppendLine(formatAlertStockLine("재료", alertIngredients));
        sb.AppendLine(formatAlertBeverageLine("오늘음료", alertDailyBevs));

        if (!string.IsNullOrEmpty(snapshot.errorMessage))
        {
            sb.AppendLine();
            sb.AppendLine($"[경고] {snapshot.errorMessage}");
        }

        return sb.ToString();
    }

    // Num3 전체 덤프 파일에 저장할 정제된 상세 텍스트를 생성한다. (규칙 1~6 반영)
    public static string formatDetailedDump(NightStateSnapshot snapshot)
    {
        StringBuilder sb = new();
        sb.AppendLine($"=== MystiaNightAI 상태 스냅샷 ({snapshot.capturedTimeText}) ===");
        sb.AppendLine($"밤 영업 씬 여부: {snapshot.isInNightScene}");

        if (!snapshot.isInNightScene)
        {
            return sb.ToString();
        }

        sb.AppendLine($"마감 상태: {snapshot.isIzakayaClosing} | 좌석: {snapshot.occupiedDeskCount}/{snapshot.maxDeskCount} | 남은시간: {snapshot.remainingNightSeconds}s | 콤보: {snapshot.currentCombo}");
        appendSectionSeparator(sb);

        // 1. AI 상위 5개 우선순위 행동
        sb.AppendLine($"[AI 상위 5개 우선순위 행동] (총 {snapshot.plannedActions.Count}건)");
        foreach (PlannedAction act in snapshot.plannedActions)
        {
            sb.AppendLine($"- #{act.rank} [{act.actionKind} | 점수={act.priorityScore:F0} | 혼잡도={act.busyLevelText}] {act.title}");
            sb.AppendLine($"  사유: {act.reason}");
            if (act.estimatedCookSeconds > 0 || act.estimatedPrice > 0)
            {
                sb.AppendLine($"  예상조리={act.estimatedCookSeconds:F1}s | 예상가격={act.estimatedPrice} | 추가재료=[{string.Join(", ", act.extraIngredientNames)}]");
            }
        }
        if (snapshot.waitingActions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[기다려야 하는 작업 대기열] (총 {snapshot.waitingActions.Count}건)");
            foreach (WaitingAction wait in snapshot.waitingActions)
            {
                sb.AppendLine($"- [{wait.waitingReason} | 점수={wait.priorityScore:F0}] {wait.title}");
                sb.AppendLine($"  대기사유: {wait.detail}");
            }
        }
        appendSectionSeparator(sb);

        // 2. 조리 기구 (Idle 제외, 좌표·배율 제거)
        List<CookerSnapshot> activeCookers = filterActiveCookers(snapshot.cookers);
        sb.AppendLine($"[작업 중 조리 기구] ({activeCookers.Count}대)");
        if (activeCookers.Count == 0)
        {
            sb.AppendLine("- 작업 중인 조리 기구 없음");
        }
        else
        {
            foreach (CookerSnapshot c in activeCookers)
            {
                string roleTag = toCookerRoleLabel(c.assignedRole);
                sb.AppendLine($"- [{c.gridIndex}] [{roleTag}] {c.cookerName} ({c.cookerTypeName}) | 단계={c.phaseName} | 진행={c.cookingProgress:F2} | 선택레시피='{c.chosenRecipeName}' | 완성='{c.resultName}'");
            }
        }
        appendSectionSeparator(sb);

        // 3. 희귀 손님 스펠카드(시간 부족한 순) 및 노래/피버 버프 통합 표시
        SongBuffSnapshot song = snapshot.songBuff;
        List<ActiveBuffSnapshot> specialSpells = filterSpecialGuestSpells(snapshot.activeBuffs);
        sb.AppendLine($"[희귀 손님 스펠카드 / 노래·피버 버프] (스펠={specialSpells.Count}건, 컷인={snapshot.isSpellCutinPlaying}, 대기열={snapshot.pendingSpellQueueCount})");
        if (specialSpells.Count == 0)
        {
            sb.AppendLine("- [스펠] 발동 중인 희귀 손님 스펠카드 없음");
        }
        else
        {
            foreach (ActiveBuffSnapshot b in specialSpells)
            {
                string durationTxt = b.remainSeconds >= 0
                    ? $"남은시간={b.remainSeconds}s"
                    : b.remainCount >= 0 ? $"남은횟수={b.remainCount}회" : "지속";
                sb.AppendLine($"- [스펠] {b.displayName} ({b.buffTypeName}) | {durationTxt}");
                if (!string.IsNullOrWhiteSpace(b.description))
                {
                    sb.AppendLine($"  설명: {b.description}");
                }
            }
        }
        sb.AppendLine($"- [노래/피버] 열정: {song.passion} | 노래 단계: {song.currentMusicLevel} | 피버 활성: {song.isFeverActive} (남은시간: {song.feverRemainSeconds}s) | 참새노래: {song.isSparrowTuneActive} (남은시간: {song.sparrowTuneRemainSeconds}s)");
        appendSectionSeparator(sb);

        // 4. 손님 / 주문 / 인내심 / 기분 / 남은 예산 (좌표 제거)
        sb.AppendLine($"[손님 / 주문 / 인내심] ({snapshot.guests.Count}팀)");
        foreach (GuestSnapshot guest in snapshot.guests)
        {
            string kind = guest.isSpecial
                ? $"희귀손님(ID={guest.specialGuestId}, 퀘스트={guest.isQuestTarget}, 스펠={guest.canTriggerSpellCard}, 유대Lv={guest.bondLevel})"
                : "일반손님";
            int budget = computeGuestBudget(guest);
            sb.AppendLine($"- 좌석 #{guest.deskCode} [{kind}] {guest.guestName} | 인내심: {guest.currentPatient}/{guest.maxPatient} | 기분: {guest.mood} | 남은예산: {budget}");
            sb.AppendLine($"  음식 선호태그: [{string.Join(", ", guest.likeFoodTags)}] | 음식 기피태그: [{string.Join(", ", guest.hateFoodTags)}]");
            sb.AppendLine($"  음료 선호태그: [{string.Join(", ", guest.likeBevTags)}] | 음료 기피태그: [{string.Join(", ", guest.hateBevTags)}]");
            if (guest.currentOrder != null)
            {
                OrderSnapshot o = guest.currentOrder;
                sb.AppendLine($"  주문({o.orderTypeName}, 무료={o.isFreeOrder}, 완료={o.isFullfilled}): 음식='{o.requestFoodText}'({o.requestFoodIdOrTag}) / 음료='{o.requestBeverageText}'({o.requestBeverageIdOrTag}) | 제공됨(음식='{o.servedFoodText}', 음료='{o.servedBeverageText}')");
            }
            else
            {
                sb.AppendLine($"  주문 없음 (주문중={guest.isOrdering})");
            }
        }
        appendSectionSeparator(sb);

        // 5. 희귀 또는 50개 미만 재료 & 음료
        List<StockItemSnapshot> alertIngredients = filterRareOrLowStock(snapshot.ingredients);
        sb.AppendLine($"[희귀 또는 50개 미만 재료] ({alertIngredients.Count}종)");
        if (alertIngredients.Count == 0)
        {
            sb.AppendLine("- 해당 재료 없음");
        }
        else
        {
            foreach (StockItemSnapshot ing in alertIngredients)
            {
                string statusTag = formatStockAlertTag(ing.isRare, ing.count);
                sb.AppendLine($"- [{ing.id}] [{statusTag}] {ing.name} x{ing.count} (Lv.{ing.level}, 가격={ing.price})");
            }
        }
        sb.AppendLine();

        List<BeverageSnapshot> alertDailyBevs = filterRareOrLowBeverages(snapshot.dailyBeverages);
        sb.AppendLine($"[희귀 또는 50개 미만 오늘 음료] ({alertDailyBevs.Count}종)");
        if (alertDailyBevs.Count == 0)
        {
            sb.AppendLine("- 해당 음료 없음");
        }
        else
        {
            foreach (BeverageSnapshot b in alertDailyBevs)
            {
                string statusTag = formatStockAlertTag(b.isRare, b.stockCount);
                sb.AppendLine($"- [{b.id}] [{statusTag}] {b.name} (재고:{b.stockCount}, Lv.{b.level}, 가격={b.price})");
            }
        }

        if (!string.IsNullOrEmpty(snapshot.errorMessage))
        {
            appendSectionSeparator(sb);
            sb.AppendLine($"[수집 오류 기록] {snapshot.errorMessage}");
        }

        return sb.ToString();
    }

    // 스냅샷 파일의 주요 섹션 사이에 구분선과 여백 간격을 추가한다.
    private static void appendSectionSeparator(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine("------------------------------------------------------------");
        sb.AppendLine();
    }

    // 활성 버프 중 희귀 손님 스펠카드 항목만 추려 남은 시간이 부족한 순(시간→횟수→지속)으로 정렬한다.
    private static List<ActiveBuffSnapshot> filterSpecialGuestSpells(List<ActiveBuffSnapshot> allBuffs)
    {
        List<ActiveBuffSnapshot> result = new();
        foreach (ActiveBuffSnapshot buff in allBuffs)
        {
            if (buff.isSpecialGuestSpell)
            {
                result.Add(buff);
            }
        }
        result.Sort((a, b) =>
        {
            int groupA = getSpellDurationGroup(a);
            int groupB = getSpellDurationGroup(b);
            int groupCmp = groupA.CompareTo(groupB);
            if (groupCmp != 0)
            {
                return groupCmp;
            }
            if (groupA == 0)
            {
                int secCmp = a.remainSeconds.CompareTo(b.remainSeconds);
                if (secCmp != 0)
                {
                    return secCmp;
                }
            }
            else if (groupA == 1)
            {
                int cntCmp = a.remainCount.CompareTo(b.remainCount);
                if (cntCmp != 0)
                {
                    return cntCmp;
                }
            }
            return string.Compare(a.displayName, b.displayName, StringComparison.Ordinal);
        });
        return result;
    }

    // 스펠카드 지속 유형 우선순위(0: 시간 제한, 1: 횟수 제한, 2: 지속)를 반환한다.
    private static int getSpellDurationGroup(ActiveBuffSnapshot buff)
    {
        if (buff.remainSeconds >= 0)
        {
            return 0;
        }
        if (buff.remainCount >= 0)
        {
            return 1;
        }
        return 2;
    }

    // 조리 기구 중 빈 조리대와 Idle 상태를 제외한 실제 작업 중인 기구만 추린다.
    private static List<CookerSnapshot> filterActiveCookers(List<CookerSnapshot> allCookers)
    {
        List<CookerSnapshot> result = new();
        foreach (CookerSnapshot cooker in allCookers)
        {
            if (cooker.isEmptyDesk || string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            result.Add(cooker);
        }
        return result;
    }

    // 희귀 등급이거나 재고가 50개 미만인 재료 항목을 추려 희귀/부족 > 부족 > 희귀 순으로 정렬한다.
    private static List<StockItemSnapshot> filterRareOrLowStock(List<StockItemSnapshot> items)
    {
        List<StockItemSnapshot> result = new();
        foreach (StockItemSnapshot item in items)
        {
            if (item.isRare || item.count < lowStockThreshold)
            {
                result.Add(item);
            }
        }
        result.Sort((a, b) =>
        {
            int prioCmp = getStockAlertPriority(a.isRare, a.count).CompareTo(getStockAlertPriority(b.isRare, b.count));
            if (prioCmp != 0)
            {
                return prioCmp;
            }
            int countCmp = a.count.CompareTo(b.count);
            return countCmp != 0 ? countCmp : a.id.CompareTo(b.id);
        });
        return result;
    }

    // 오늘 편성 음료 중 희귀 등급이거나 재고가 50개 미만인 항목을 추려 희귀/부족 > 부족 > 희귀 순으로 정렬한다.
    private static List<BeverageSnapshot> filterRareOrLowBeverages(List<BeverageSnapshot> items)
    {
        List<BeverageSnapshot> result = new();
        foreach (BeverageSnapshot item in items)
        {
            if (item.isRare || item.stockCount < lowStockThreshold)
            {
                result.Add(item);
            }
        }
        result.Sort((a, b) =>
        {
            int prioCmp = getStockAlertPriority(a.isRare, a.stockCount).CompareTo(getStockAlertPriority(b.isRare, b.stockCount));
            if (prioCmp != 0)
            {
                return prioCmp;
            }
            int countCmp = a.stockCount.CompareTo(b.stockCount);
            return countCmp != 0 ? countCmp : a.id.CompareTo(b.id);
        });
        return result;
    }

    // 재료·음료 알림 출력 우선순위(0: 희귀+부족, 1: 부족, 2: 희귀)를 반환한다.
    private static int getStockAlertPriority(bool isRare, int count)
    {
        bool isLow = count < lowStockThreshold;
        if (isRare && isLow)
        {
            return 0;
        }
        if (isLow)
        {
            return 1;
        }
        return 2;
    }

    // 재료·음료의 희귀 및 부족 여부에 따른 상태 라벨을 반환한다.
    private static string formatStockAlertTag(bool isRare, int count)
    {
        bool isLow = count < lowStockThreshold;
        if (isRare && isLow)
        {
            return "희귀/부족";
        }
        if (isLow)
        {
            return "부족";
        }
        return "희귀";
    }

    // 오버레이용 희귀/50개 미만 재고 요약 한 줄을 생성한다.
    private static string formatAlertStockLine(string label, List<StockItemSnapshot> items)
    {
        if (items.Count == 0)
        {
            return $"  {label}: 해당 없음";
        }

        List<string> parts = new();
        int limit = Math.Min(6, items.Count);
        for (int i = 0; i < limit; i++)
        {
            parts.Add($"{items[i].name}({items[i].count})");
        }
        string suffix = items.Count > limit ? $" 외 {items.Count - limit}종" : string.Empty;
        return $"  {label}({items.Count}종): {string.Join(", ", parts)}{suffix}";
    }

    // 오버레이용 희귀/50개 미만 음료 요약 한 줄을 생성한다.
    private static string formatAlertBeverageLine(string label, List<BeverageSnapshot> items)
    {
        if (items.Count == 0)
        {
            return $"  {label}: 해당 없음";
        }

        List<string> parts = new();
        int limit = Math.Min(6, items.Count);
        for (int i = 0; i < limit; i++)
        {
            parts.Add($"{items[i].name}({items[i].stockCount})");
        }
        string suffix = items.Count > limit ? $" 외 {items.Count - limit}종" : string.Empty;
        return $"  {label}({items.Count}종): {string.Join(", ", parts)}{suffix}";
    }

    // 손님 남은 예산을 계산한다.
    private static int computeGuestBudget(GuestSnapshot guest)
    {
        return Math.Max(guest.maxFund, guest.baseFund) + Math.Max(0, guest.extraFund);
    }

    // 손님 유형 요약 라벨을 생성한다.
    private static string formatGuestKindShort(GuestSnapshot guest)
    {
        if (!guest.isSpecial)
        {
            return "일반";
        }
        if (guest.isQuestTarget)
        {
            return "희귀:퀘스트";
        }
        if (guest.canTriggerSpellCard)
        {
            return $"희귀:스펠/유대{guest.bondLevel}";
        }
        return $"희귀:유대{guest.bondLevel}";
    }

    // 버프 지속시간·횟수를 짧은 문자열로 포맷한다.
    private static string formatBuffDurationShort(ActiveBuffSnapshot buff)
    {
        if (buff.remainSeconds >= 0)
        {
            return $"{buff.remainSeconds}s";
        }
        if (buff.remainCount >= 0)
        {
            return $"{buff.remainCount}회";
        }
        return "지속";
    }

    // 조리 기구 역할을 한국어 라벨로 변환한다.
    private static string toCookerRoleLabel(CookerRole role)
    {
        return role switch
        {
            CookerRole.SpecialOnly => "특수전용",
            CookerRole.NormalAndFever => "일반/피버용",
            _ => "공용"
        };
    }
}
