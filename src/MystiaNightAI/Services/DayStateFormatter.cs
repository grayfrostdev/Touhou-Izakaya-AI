using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MystiaNightAI.Models;

namespace MystiaNightAI.Services;

// DayStateSnapshot 데이터를 간결한 낮 시간 오버레이 및 Num3 상세 덤프 텍스트로 변환한다.
public static class DayStateFormatter
{
    // 화면 좌상단 오버레이에 표시할 간결한 낮 시간 체크리스트 텍스트를 생성한다.
    public static string formatOverlayText(DayStateSnapshot snapshot)
    {
        StringBuilder sb = new();

        if (!snapshot.isInDayScene)
        {
            sb.AppendLine($"시각: {snapshot.capturedTimeText} | 단계: {snapshot.gamePhaseName}");
            sb.AppendLine("상태: 낮/밤 씬이 아닙니다. (낮 또는 밤 영업 진입 시 자동 수집)");
            return sb.ToString();
        }

        sb.AppendLine($"{snapshot.dateText} | {snapshot.currentMapName} | 행동력 {snapshot.remainActions}/{snapshot.totalActions} | 소지금 {snapshot.fund:N0}");
        sb.AppendLine();

        // 1. 완료가능 퀘스트 + 수행시작(이벤트/수주) 퀘스트 — NPC 이름만 간결하게 표시
        List<DayQuestSnapshot> fulfilledQuests = snapshot.quests
            .Where(q => q.isFulfilled && !string.IsNullOrWhiteSpace(q.targetMapName))
            .ToList();
        List<DayQuestSnapshot> ongoingQuests = snapshot.quests
            .Where(q => !q.isFulfilled)
            .ToList();

        sb.AppendLine($"--- [완료 / 시작 퀘스트] (완료 {fulfilledQuests.Count} / 시작 {snapshot.availableEvents.Count}) ---");
        if (fulfilledQuests.Count == 0 && snapshot.availableEvents.Count == 0)
        {
            sb.AppendLine("  없음");
        }
        else
        {
            if (fulfilledQuests.Count > 0)
            {
                IEnumerable<string> doneNpcs = fulfilledQuests.Select(q =>
                {
                    string npc = !string.IsNullOrWhiteSpace(q.receiverName)
                        ? q.receiverName
                        : (!string.IsNullOrWhiteSpace(q.senderName) ? q.senderName : q.title);
                    return $"{npc}({q.targetMapName})";
                });
                sb.AppendLine($"  [완료] {string.Join(", ", doneNpcs)}");
            }

            if (snapshot.availableEvents.Count > 0)
            {
                IEnumerable<string> startTargets = snapshot.availableEvents.Select(ev =>
                    string.Equals(ev.targetName, ev.mapName, StringComparison.Ordinal)
                        ? $"{ev.targetName}"
                        : $"{ev.targetName}({ev.mapName})");
                sb.AppendLine($"  [시작] {string.Join(", ", startTargets)}");
            }
        }
        sb.AppendLine();

        // 2. 채집 대행 미진행 NPC (열린 지역에 오늘 출현 중인 5레벨 NPC)
        sb.AppendLine($"--- [채집 대행] (미진행 {snapshot.pendingCommissionNpcs.Count} / 진행중 {snapshot.activeCommissionCount}) ---");
        if (snapshot.pendingCommissionNpcs.Count == 0)
        {
            sb.AppendLine("  없음");
        }
        else
        {
            IEnumerable<string> commItems = snapshot.pendingCommissionNpcs
                .Select(npc => $"{npc.name}({npc.mapName})");
            sb.AppendLine($"  {string.Join(", ", commItems)}");
        }
        sb.AppendLine();

        // 3. 들리지 않은 상점 — 지역별 남은 상점 개수만 표시 (품목 개수 제거)
        sb.AppendLine($"--- [상점] (미방문 {snapshot.unvisitedShops.Count} / 방문 {snapshot.visitedShopCount}) ---");
        if (snapshot.unvisitedShops.Count == 0)
        {
            sb.AppendLine("  없음");
        }
        else
        {
            IEnumerable<string> shopByMap = snapshot.unvisitedShops
                .GroupBy(s => s.mapName)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key} {g.Count()}");
            sb.AppendLine($"  {string.Join(" | ", shopByMap)}");
        }
        sb.AppendLine();

        // 4. 5레벨 아닌 NPC — 대화 시 호감도 레벨업 가능 NPC와 일반 NPC 분리 출력
        List<DayNpcBondSnapshot> levelUpNpcs = snapshot.underLevel5Npcs.Where(n => n.isExpFull).ToList();
        List<DayNpcBondSnapshot> normalUnder5Npcs = snapshot.underLevel5Npcs.Where(n => !n.isExpFull).ToList();

        sb.AppendLine($"--- [5레벨 아닌 NPC] (레벨업가능 {levelUpNpcs.Count} / 일반 {normalUnder5Npcs.Count}) ---");
        if (snapshot.underLevel5Npcs.Count == 0)
        {
            sb.AppendLine("  없음");
        }
        else
        {
            if (levelUpNpcs.Count > 0)
            {
                sb.AppendLine("  [대화 시 레벨업]");
                foreach (DayNpcBondSnapshot npc in levelUpNpcs)
                {
                    sb.AppendLine($"    - Lv.{npc.bondLevel}↑ {npc.name} ({npc.mapName})");
                }
            }

            if (normalUnder5Npcs.Count > 0)
            {
                sb.AppendLine("  [일반]");
                foreach (DayNpcBondSnapshot npc in normalUnder5Npcs)
                {
                    string chatTag = npc.hasChattedToday ? string.Empty : " [미대화]";
                    sb.AppendLine($"    - Lv.{npc.bondLevel} {npc.name} ({npc.mapName}){chatTag}");
                }
            }
        }
        sb.AppendLine();

        // 5. 진행중 퀘스트 (기타 -> 첸 점포확장 자금 -> NPC 음식 먹이기 순)
        List<DayQuestSnapshot> otherQuests = ongoingQuests.Where(q => q.category == DayQuestCategory.Other).ToList();
        List<DayQuestSnapshot> chenFundQuests = ongoingQuests.Where(q => q.category == DayQuestCategory.ChenShopExpandFund).ToList();
        List<DayQuestSnapshot> feedNpcQuests = ongoingQuests.Where(q => q.category == DayQuestCategory.FeedNpc).ToList();

        sb.AppendLine($"--- [진행중 퀘스트] ({ongoingQuests.Count}건) ---");
        if (ongoingQuests.Count == 0)
        {
            sb.AppendLine("  없음");
        }
        else
        {
            foreach (DayQuestSnapshot q in otherQuests)
            {
                appendOngoingQuestLine(sb, q);
            }

            foreach (DayQuestSnapshot q in chenFundQuests)
            {
                appendOngoingQuestLine(sb, q);
            }

            if (feedNpcQuests.Count > 0)
            {
                IEnumerable<string> feedNames = feedNpcQuests
                    .Select(q => string.IsNullOrWhiteSpace(q.feedNpcName) ? q.title : q.feedNpcName)
                    .Distinct(StringComparer.Ordinal);
                sb.AppendLine($"  [음식 먹이기] {string.Join(", ", feedNames)}");
            }
        }

        if (!string.IsNullOrWhiteSpace(snapshot.errorMessage))
        {
            sb.AppendLine();
            sb.AppendLine($"경고: {snapshot.errorMessage}");
        }

        return sb.ToString();
    }

    // 진행중 퀘스트 한 줄(기타·첸 점포확장 자금용)을 포맷해 추가한다.
    private static void appendOngoingQuestLine(StringBuilder sb, DayQuestSnapshot q)
    {
        string dueTag = q.isDueToday ? "[오늘마감] " : string.Empty;
        string npcTag = !string.IsNullOrWhiteSpace(q.receiverName)
            ? $" ({q.receiverName})"
            : (!string.IsNullOrWhiteSpace(q.senderName) ? $" ({q.senderName})" : string.Empty);
        string condTag = q.conditionTexts.Count > 0 ? $" - {string.Join(" / ", q.conditionTexts)}" : string.Empty;
        sb.AppendLine($"  - {dueTag}{q.title}{npcTag}{condTag}");
    }

    // Num3 전체 상태 덤프용 낮 시간 상세 텍스트를 생성한다.
    public static string formatDetailedDump(DayStateSnapshot snapshot)
    {
        StringBuilder sb = new();
        sb.AppendLine("========================================");
        sb.AppendLine($"[MystiaNightAI 낮 시간 전체 상태 덤프] {snapshot.capturedTimeText}");
        sb.AppendLine("========================================");
        sb.Append(formatOverlayText(snapshot));
        return sb.ToString();
    }
}
