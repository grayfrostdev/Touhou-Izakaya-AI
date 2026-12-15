using System;
using System.Collections.Generic;
using System.Linq;
using GameData.Core.Collections.CharacterUtility;
using GameData.Core.Collections.DaySceneUtility;
using GameData.Core.Collections.DaySceneUtility.Collections;
using GameData.Core.Collections.NightSceneUtility;
using GameData.CoreLanguage;
using GameData.CoreLanguage.Collections;
using GameData.Profile;
using GameData.Profile.SchedulerNodeCollection;
using GameData.RunTime.Common;
using GameData.RunTime.DaySceneUtility;
using GameData.RunTime.DaySceneUtility.Collection;
using MystiaNightAI.Models;

namespace MystiaNightAI.Services;

// 낮 씬(DayScene)에서 호감도 5레벨 미만 NPC, 채집 대행 미진행 NPC, 미방문 상점, 수행 가능 퀘스트·이벤트, 채집물 상태를 수집한다.
public static class DayStateCollector
{
    // 오늘 맵에 배치된 NPC 위치 매핑 정보
    private sealed class NpcPresenceInfo
    {
        public string npcKey { get; set; } = string.Empty;
        public string mapLabel { get; set; } = string.Empty;
        public string mapName { get; set; } = string.Empty;
        public bool isPresentNow { get; set; }
        public bool isOpen { get; set; }
    }

    // 현재 낮 씬 여부를 판별하고 낮 시간 체크리스트 스냅샷을 수집해 반환한다.
    public static DayStateSnapshot collect()
    {
        DayStateSnapshot snapshot = new()
        {
            capturedTimeText = DateTime.Now.ToString("HH:mm:ss")
        };

        try
        {
            snapshot.gamePhaseName = RunTimeScheduler.CurrentGamePhase.ToString();
        }
        catch
        {
            snapshot.gamePhaseName = "Unknown";
        }

        if (!DayScene.SceneManager.hasInstance || DayScene.SceneManager.Instance == null)
        {
            snapshot.isInDayScene = false;
            return snapshot;
        }

        snapshot.isInDayScene = true;
        List<string> errors = new();

        collectMeta(snapshot, errors);

        HashSet<string> unlockedMaps = collectUnlockedMaps(errors);
        Dictionary<string, NpcPresenceInfo> presenceByNpcKey = buildNpcPresenceMap(unlockedMaps, snapshot.remainActions, errors);

        collectSpecialNpcsAndCommissions(snapshot, presenceByNpcKey, errors);
        collectUnvisitedShops(snapshot, unlockedMaps, presenceByNpcKey, errors);
        collectQuests(snapshot, presenceByNpcKey, errors);
        collectEventOpportunities(snapshot, unlockedMaps, presenceByNpcKey, errors);

        if (errors.Count > 0)
        {
            snapshot.errorMessage = string.Join(" | ", errors);
        }

        return snapshot;
    }

    // 날짜, 소지금, 레벨, 남은 행동력, 현재 맵 정보를 수집한다.
    private static void collectMeta(DayStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            GameDate date = RunTimePlayerData.GetDay();
            snapshot.actualDay = date.ActuallDay;
            snapshot.dateText = safeText(() => date.DetailedText(), $"Day {date.ActuallDay}");
            DayShopVisitTracker.syncDay(snapshot.actualDay);

            snapshot.fund = RunTimePlayerData.GetFund();
            snapshot.playerLevel = RunTimePlayerData.GetLevel();
            snapshot.remainActions = RunTimeDayScene.RemainActions;
            snapshot.totalActions = RunTimeDayScene.GetTotalActions();

            string mapLabel = DayScene.SceneManager.Instance.CurrentActiveMapLabel ?? string.Empty;
            snapshot.currentMapLabel = mapLabel;
            snapshot.currentMapName = resolveMapName(mapLabel);
        }
        catch (Exception ex)
        {
            errors.Add($"낮메타오류:{ex.Message}");
        }
    }

    // 현재 해금된 모든 낮 씬 맵 라벨 집합을 반환한다.
    private static HashSet<string> collectUnlockedMaps(List<string> errors)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var unlocked = RunTimeDayScene.GetAllUnlockedMap();
            if (unlocked != null)
            {
                foreach (string? mapLabel in unlocked)
                {
                    if (!string.IsNullOrWhiteSpace(mapLabel))
                    {
                        result.Add(mapLabel);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"해금맵조회오류:{ex.Message}");
        }
        return result;
    }

    // RunTimeDayScene.trackedNPCs를 순회해 해금된 맵 기준 NPC별 오늘 출현 여부와 위치를 매핑한다.
    private static Dictionary<string, NpcPresenceInfo> buildNpcPresenceMap(
        HashSet<string> unlockedMaps,
        int remainActions,
        List<string> errors)
    {
        Dictionary<string, NpcPresenceInfo> map = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var trackedByMap = RunTimeDayScene.trackedNPCs;
            if (trackedByMap == null)
            {
                return map;
            }

            foreach (var mapPair in trackedByMap)
            {
                string mapLabel = mapPair.Key ?? string.Empty;
                if (unlockedMaps.Count > 0 && !unlockedMaps.Contains(mapLabel))
                {
                    continue;
                }

                var npcDict = mapPair.Value;
                if (npcDict == null)
                {
                    continue;
                }

                string mapName = resolveMapName(mapLabel);
                foreach (var npcPair in npcDict)
                {
                    string npcKey = npcPair.Key ?? string.Empty;
                    TrackedNPC? tracked = npcPair.Value;
                    if (string.IsNullOrWhiteSpace(npcKey) || tracked == null)
                    {
                        continue;
                    }

                    bool isOpen = tracked.openStatus;
                    bool shouldShown = false;
                    try
                    {
                        shouldShown = isOpen && tracked.ShouldShown(remainActions);
                    }
                    catch
                    {
                        shouldShown = isOpen;
                    }

                    NpcPresenceInfo info = new()
                    {
                        npcKey = npcKey,
                        mapLabel = mapLabel,
                        mapName = mapName,
                        isPresentNow = shouldShown,
                        isOpen = isOpen
                    };

                    // 이미 등록된 키라도 현재 출현 중인 맵 정보가 있으면 우선 덮어쓴다.
                    if (!map.TryGetValue(npcKey, out NpcPresenceInfo? existing) || (!existing.isPresentNow && info.isPresentNow))
                    {
                        map[npcKey] = info;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"NPC출현매핑오류:{ex.Message}");
        }

        return map;
    }

    // 모든 희귀 NPC를 순회해 (1) 인연 5레벨 미만 목록과 (2) 5레벨 채집 대행 미진행 목록을 수집한다.
    private static void collectSpecialNpcsAndCommissions(
        DayStateSnapshot snapshot,
        Dictionary<string, NpcPresenceInfo> presenceByNpcKey,
        List<string> errors)
    {
        try
        {
            var specialGuests = DataBaseCharacter.SpecialGuest;
            if (specialGuests == null)
            {
                return;
            }

            StatusTracker? tracker = safeCall(() => StatusTracker.Instance);
            int totalSpecialCount = 0;
            int activeCommissions = 0;

            foreach (var pair in specialGuests)
            {
                int guestId = pair.Key;
                SpecialGuest? guest = pair.Value;
                if (guest == null || guest.hideInAlbum)
                {
                    continue;
                }

                string npcKey = guest.stringId ?? string.Empty;
                if (string.IsNullOrWhiteSpace(npcKey))
                {
                    continue;
                }

                totalSpecialCount++;

                int maxExp = 0;
                int bondLevel = 0;
                int bondExp = 0;
                try
                {
                    bondExp = RunTimeAlbum.GetCharacterKizuna(guestId, out maxExp, out bondLevel);
                }
                catch
                {
                    try
                    {
                        bondLevel = RunTimeAlbum.GetOrGenerateSpecialNPCKizunaLevel(npcKey);
                    }
                    catch
                    {
                        bondLevel = 0;
                    }
                }

                bool isExpFull = false;
                try
                {
                    isExpFull = RunTimeAlbum.HasSpecialNPCKizunaExpFull(guestId);
                }
                catch
                {
                    isExpFull = maxExp > 0 && bondExp >= maxExp;
                }

                string displayName = resolveSpecialGuestName(guestId, npcKey);
                presenceByNpcKey.TryGetValue(npcKey, out NpcPresenceInfo? presence);
                bool isPresent = presence != null && presence.isPresentNow;
                string mapLabel = presence?.mapLabel ?? string.Empty;
                string mapName = presence?.mapName ?? string.Empty;

                bool hasChatted = tracker != null && safeBool(() => tracker.HasNPCChat(npcKey));
                bool hasInvited = tracker != null && (safeBool(() => tracker.HasNPCInvited(guestId)) || safeBool(() => tracker.HasTemptInvited(npcKey)));
                bool hasIngReq = tracker != null && safeBool(() => tracker.HasIngredientRequested(npcKey));
                bool hasBevReq = tracker != null && safeBool(() => tracker.HasBeverageRequested(npcKey));
                bool hasEventOrMission = safeBool(() => RunTimeScheduler.HasEvent(npcKey)) || safeBool(() => RunTimeScheduler.HasMission(npcKey));

                if (bondLevel < 5)
                {
                    // 해금된 지역에 오늘 출현 중인 NPC만 표시한다.
                    if (!isPresent)
                    {
                        continue;
                    }

                    snapshot.underLevel5Npcs.Add(new DayNpcBondSnapshot
                    {
                        guestId = guestId,
                        npcKey = npcKey,
                        name = displayName,
                        bondLevel = bondLevel,
                        bondExp = bondExp,
                        maxBondExp = maxExp,
                        isExpFull = isExpFull,
                        isPresentToday = isPresent,
                        mapLabel = mapLabel,
                        mapName = mapName,
                        hasChattedToday = hasChatted,
                        hasInvitedToday = hasInvited,
                        hasIngredientRequestedToday = hasIngReq,
                        hasBeverageRequestedToday = hasBevReq,
                        hasEventOrMission = hasEventOrMission
                    });
                }
                else
                {
                    // 인연 5레벨 달성 NPC 중 채집 대행 구역이 있는 경우 오늘 대행 여부를 확인한다.
                    string commAreaLabel = guest.commisionAreaLabel ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(commAreaLabel))
                    {
                        bool hasCommission = tracker != null && safeBool(() => tracker.HasCommission(npcKey));
                        if (hasCommission)
                        {
                            activeCommissions++;
                        }
                        else if (isPresent)
                        {
                            snapshot.pendingCommissionNpcs.Add(new DayCommissionNpcSnapshot
                            {
                                guestId = guestId,
                                npcKey = npcKey,
                                name = displayName,
                                commissionAreaLabel = commAreaLabel,
                                commissionAreaName = resolveMapName(commAreaLabel),
                                isPresentToday = isPresent,
                                mapLabel = mapLabel,
                                mapName = mapName,
                                hasChattedToday = hasChatted
                            });
                        }
                    }
                }
            }

            snapshot.totalSpecialNpcCount = totalSpecialCount;
            snapshot.activeCommissionCount = activeCommissions;

            // 오늘 출현 중인 NPC를 상단에 두고, 경험치 꽉 참 -> 미대화 -> 높은 레벨 순으로 정렬한다.
            snapshot.underLevel5Npcs.Sort((a, b) =>
            {
                int cmp = b.isPresentToday.CompareTo(a.isPresentToday);
                if (cmp != 0) return cmp;
                cmp = b.isExpFull.CompareTo(a.isExpFull);
                if (cmp != 0) return cmp;
                cmp = a.hasChattedToday.CompareTo(b.hasChattedToday);
                if (cmp != 0) return cmp;
                cmp = b.bondLevel.CompareTo(a.bondLevel);
                if (cmp != 0) return cmp;
                return string.Compare(a.name, b.name, StringComparison.Ordinal);
            });

            // 채집 대행 미진행 NPC는 오늘 출현 중인 NPC 우선, 맵 이름/NPC 이름 순으로 정렬한다.
            snapshot.pendingCommissionNpcs.Sort((a, b) =>
            {
                int cmp = b.isPresentToday.CompareTo(a.isPresentToday);
                if (cmp != 0) return cmp;
                cmp = string.Compare(a.mapName, b.mapName, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
                return string.Compare(a.name, b.name, StringComparison.Ordinal);
            });
        }
        catch (Exception ex)
        {
            errors.Add($"희귀NPC수집오류:{ex.Message}");
        }
    }

    // 해금된 맵에 오늘 출현 중인 상점 중 아직 방문하지 않은 상점 목록을 수집한다.
    private static void collectUnvisitedShops(
        DayStateSnapshot snapshot,
        HashSet<string> unlockedMaps,
        Dictionary<string, NpcPresenceInfo> presenceByNpcKey,
        List<string> errors)
    {
        try
        {
            var merchants = RunTimeDayScene.trackedMerchants;
            if (merchants == null)
            {
                return;
            }

            int visitedCount = 0;
            string kourindoId = safeText(() => RunTimeDayScene.KOURINDOU_ID, "Kourindo");

            foreach (var pair in merchants)
            {
                string merchantKey = pair.Key ?? string.Empty;
                TrackedMerchant? merchant = pair.Value;
                if (string.IsNullOrWhiteSpace(merchantKey) || merchant == null)
                {
                    continue;
                }

                // 판매 여부(DoSell)가 false인 상인은 오늘 영업하지 않으므로 제외한다.
                bool sellsToday = safeBool(() => RunTimeDayScene.DoSell(merchantKey), true);
                if (!sellsToday)
                {
                    continue;
                }

                bool hasPresence = presenceByNpcKey.TryGetValue(merchantKey, out NpcPresenceInfo? presence);

                // 해금된 맵에 오늘 출현하지 않는 상인은 모두 제외한다.
                if (!hasPresence || presence == null || !presence.isPresentNow)
                {
                    continue;
                }
                if (unlockedMaps.Count > 0 && !unlockedMaps.Contains(presence.mapLabel))
                {
                    continue;
                }

                if (DayShopVisitTracker.hasVisitedToday(merchantKey))
                {
                    visitedCount++;
                    continue;
                }

                snapshot.unvisitedShops.Add(new DayShopSnapshot
                {
                    merchantKey = merchantKey,
                    displayName = resolveNpcOrMerchantName(merchantKey),
                    mapLabel = presence.mapLabel,
                    mapName = presence.mapName,
                    isPresentToday = true,
                    productCount = 0,
                    priceMultiplier = 1.0f
                });
            }

            snapshot.visitedShopCount = visitedCount;

            snapshot.unvisitedShops.Sort((a, b) =>
            {
                int cmp = string.Compare(a.mapName, b.mapName, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
                return string.Compare(a.displayName, b.displayName, StringComparison.Ordinal);
            });
        }
        catch (Exception ex)
        {
            errors.Add($"상점수집오류:{ex.Message}");
        }
    }

    // 현재 추적 중인 퀘스트(완료 보고 가능 / 진행 중 / 오늘 마감)를 수집한다.
    private static void collectQuests(
        DayStateSnapshot snapshot,
        Dictionary<string, NpcPresenceInfo> presenceByNpcKey,
        List<string> errors)
    {
        try
        {
            HashSet<string> todayDueLabels = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                var dueNodes = RunTimeScheduler.GetTodayTimeLimitMissions();
                if (dueNodes != null)
                {
                    foreach (MissionNode? node in dueNodes)
                    {
                        if (node != null && !string.IsNullOrWhiteSpace(node.label))
                        {
                            todayDueLabels.Add(node.label);
                        }
                    }
                }
            }
            catch
            {
                // 오늘 마감 퀘스트 조회 실패 시 무시한다.
            }

            var missionsDict = RunTimeScheduler.trackingMissions;
            if (missionsDict == null)
            {
                return;
            }

            HashSet<string> seenLabels = new(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in missionsDict)
            {
                var list = pair.Value;
                if (list == null)
                {
                    continue;
                }

                foreach (RunTimeScheduler.TrackedMissionData? tracked in list)
                {
                    if (tracked == null || string.IsNullOrWhiteSpace(tracked.missionLabel))
                    {
                        continue;
                    }

                    if (!seenLabels.Add(tracked.missionLabel))
                    {
                        continue;
                    }

                    MissionNode? node = safeCall(() => tracked.GetMissionReference());
                    bool isFulfilled = tracked.HasFulfilled;
                    string statusName = isFulfilled ? "완료가능" : "진행중";

                    string title = resolveMissionTitle(tracked.missionLabel);
                    string senderKey = node != null && node.hasSender ? (node.sender ?? string.Empty) : string.Empty;
                    string receiverKey = node != null && node.hasReciever && !node.hideReciever ? (node.reciever ?? string.Empty) : string.Empty;

                    string senderName = string.IsNullOrWhiteSpace(senderKey) ? string.Empty : resolveNpcOrMerchantName(senderKey);
                    string receiverName = string.IsNullOrWhiteSpace(receiverKey) ? string.Empty : resolveNpcOrMerchantName(receiverKey);

                    // 보고 대상(완료가능 시 receiver 우선, 진행중 시 sender/receiver)의 오늘 위치 맵을 찾는다.
                    string lookupKey = isFulfilled
                        ? (!string.IsNullOrWhiteSpace(receiverKey) ? receiverKey : senderKey)
                        : (!string.IsNullOrWhiteSpace(senderKey) ? senderKey : receiverKey);

                    string targetMapName = string.Empty;
                    if (!string.IsNullOrWhiteSpace(lookupKey) &&
                        presenceByNpcKey.TryGetValue(lookupKey, out NpcPresenceInfo? targetPresence) &&
                        targetPresence.isPresentNow)
                    {
                        targetMapName = targetPresence.mapName;
                    }

                    List<string> conditionTexts = new();
                    bool hasServeInWork = false;
                    bool hasBillRepayment = false;
                    string serveNpcKey = string.Empty;

                    if (node?.finishCondition != null)
                    {
                        for (int i = 0; i < node.finishCondition.Length; i++)
                        {
                            var cond = node.finishCondition[i];
                            if (cond.conditionType == MissionNode.FinishCondition.ConditionType.ServeInWork)
                            {
                                hasServeInWork = true;
                                if (string.IsNullOrWhiteSpace(serveNpcKey) && !string.IsNullOrWhiteSpace(cond.label))
                                {
                                    serveNpcKey = cond.label;
                                }
                            }
                            else if (cond.conditionType == MissionNode.FinishCondition.ConditionType.BillRepayment)
                            {
                                hasBillRepayment = true;
                            }

                            bool condDone = tracked.conditionFinishStates != null &&
                                            i < tracked.conditionFinishStates.Count &&
                                            tracked.conditionFinishStates[i];
                            string text = safeText(() => cond.GetText(), cond.conditionType.ToString());
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                conditionTexts.Add(condDone ? $"[완료] {text}" : text);
                            }
                        }
                    }

                    DayQuestCategory category = classifyQuestCategory(
                        hasServeInWork,
                        hasBillRepayment,
                        title,
                        senderKey,
                        receiverKey,
                        senderName,
                        receiverName,
                        conditionTexts);

                    string feedNpcName = string.Empty;
                    if (category == DayQuestCategory.FeedNpc)
                    {
                        if (!string.IsNullOrWhiteSpace(serveNpcKey))
                        {
                            feedNpcName = resolveNpcOrMerchantName(serveNpcKey);
                        }
                        if (string.IsNullOrWhiteSpace(feedNpcName))
                        {
                            feedNpcName = !string.IsNullOrWhiteSpace(receiverName)
                                ? receiverName
                                : (!string.IsNullOrWhiteSpace(senderName) ? senderName : title);
                        }
                    }

                    int remainDays = -1;
                    try
                    {
                        int triggerTime = RunTimeScheduler.FindMissionTriggerTime(tracked);
                        if (node != null && node.isTimedMission && triggerTime >= 0)
                        {
                            remainDays = triggerTime;
                        }
                    }
                    catch
                    {
                        remainDays = -1;
                    }

                    snapshot.quests.Add(new DayQuestSnapshot
                    {
                        missionLabel = tracked.missionLabel,
                        title = title,
                        statusName = statusName,
                        isFulfilled = isFulfilled,
                        isDueToday = todayDueLabels.Contains(tracked.missionLabel),
                        remainingDays = remainDays,
                        senderName = senderName,
                        receiverName = receiverName,
                        targetMapName = targetMapName,
                        category = category,
                        feedNpcName = feedNpcName,
                        conditionTexts = conditionTexts
                    });
                }
            }

            // 완료 보고 가능 -> 카테고리(기타 -> 첸 점포확장 자금 -> NPC 음식 먹이기) -> 오늘 마감 -> 제목 순으로 정렬한다.
            snapshot.quests.Sort((a, b) =>
            {
                int cmp = b.isFulfilled.CompareTo(a.isFulfilled);
                if (cmp != 0) return cmp;
                cmp = ((int)a.category).CompareTo((int)b.category);
                if (cmp != 0) return cmp;
                cmp = b.isDueToday.CompareTo(a.isDueToday);
                if (cmp != 0) return cmp;
                return string.Compare(a.title, b.title, StringComparison.Ordinal);
            });
        }
        catch (Exception ex)
        {
            errors.Add($"퀘스트수집오류:{ex.Message}");
        }
    }

    // 진행중 퀘스트를 기타 / 첸 점포확장 자금 / NPC 음식 먹이기 카테고리로 분류한다.
    private static DayQuestCategory classifyQuestCategory(
        bool hasServeInWork,
        bool hasBillRepayment,
        string title,
        string senderKey,
        string receiverKey,
        string senderName,
        string receiverName,
        List<string> conditionTexts)
    {
        if (hasServeInWork)
        {
            return DayQuestCategory.FeedNpc;
        }

        string joinedCond = string.Join(" ", conditionTexts);
        bool mentionsChen =
            senderKey.Contains("Chen", StringComparison.OrdinalIgnoreCase) ||
            receiverKey.Contains("Chen", StringComparison.OrdinalIgnoreCase) ||
            senderName.Contains("첸", StringComparison.OrdinalIgnoreCase) ||
            receiverName.Contains("첸", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("첸", StringComparison.OrdinalIgnoreCase);

        bool mentionsExpandOrFund =
            hasBillRepayment ||
            title.Contains("확장", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("점포", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("자금", StringComparison.OrdinalIgnoreCase) ||
            joinedCond.Contains("확장", StringComparison.OrdinalIgnoreCase) ||
            joinedCond.Contains("자금", StringComparison.OrdinalIgnoreCase) ||
            joinedCond.Contains("상환", StringComparison.OrdinalIgnoreCase);

        if (hasBillRepayment || (mentionsChen && mentionsExpandOrFund))
        {
            return DayQuestCategory.ChenShopExpandFund;
        }

        return DayQuestCategory.Other;
    }

    // 오늘 대화로 수주·진행 가능한 NPC 이벤트와 맵 진입 예정 이벤트를 수집한다.
    private static void collectEventOpportunities(
        DayStateSnapshot snapshot,
        HashSet<string> unlockedMaps,
        Dictionary<string, NpcPresenceInfo> presenceByNpcKey,
        List<string> errors)
    {
        try
        {
            HashSet<string> addedKeys = new(StringComparer.OrdinalIgnoreCase);

            // 1) 오늘 출현 중인 NPC 중 이벤트/수주 가능 퀘스트가 걸려 있는 NPC 확인
            foreach (NpcPresenceInfo presence in presenceByNpcKey.Values)
            {
                if (!presence.isPresentNow)
                {
                    continue;
                }

                bool hasEvent = safeBool(() => RunTimeScheduler.HasEvent(presence.npcKey));
                bool hasInteractMission = safeBool(() => RunTimeScheduler.CheckCharacterInteractMission(presence.npcKey));
                if (!hasEvent && !hasInteractMission)
                {
                    continue;
                }

                string dedupKey = $"NPC:{presence.npcKey}";
                if (!addedKeys.Add(dedupKey))
                {
                    continue;
                }

                string kind = hasInteractMission ? "퀘스트대화" : "NPC이벤트";
                string npcName = resolveNpcOrMerchantName(presence.npcKey);
                snapshot.availableEvents.Add(new DayEventOpportunitySnapshot
                {
                    kind = kind,
                    targetName = npcName,
                    mapName = presence.mapName,
                    detail = hasInteractMission ? "대화 시 퀘스트 진행/수주 가능" : "대화 시 이벤트 발동 가능"
                });
            }

            // 2) 오늘 예정된 이벤트 중 맵 진입(OnEnterDaySceneMap) 트리거 확인
            var todayEvents = safeCall(() => RunTimeScheduler.AllScheduledEventToday());
            if (todayEvents != null)
            {
                foreach (EventNode? ev in todayEvents)
                {
                    if (ev == null)
                    {
                        continue;
                    }

                    var trigger = ev.scheduledEvent.trigger;
                    if (trigger.triggerType == SchedulerNode.Trigger.TriggerType.OnEnterDaySceneMap)
                    {
                        string mapLabel = trigger.triggerId ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(mapLabel))
                        {
                            continue;
                        }
                        if (unlockedMaps.Count > 0 && !unlockedMaps.Contains(mapLabel))
                        {
                            continue;
                        }

                        string dedupKey = $"MAP:{mapLabel}:{ev.label}";
                        if (!addedKeys.Add(dedupKey))
                        {
                            continue;
                        }

                        string mapName = resolveMapName(mapLabel);
                        snapshot.availableEvents.Add(new DayEventOpportunitySnapshot
                        {
                            kind = "맵이벤트",
                            targetName = mapName,
                            mapName = mapName,
                            detail = "맵 진입 시 이벤트 발동"
                        });
                    }
                }
            }

            snapshot.availableEvents.Sort((a, b) =>
            {
                int cmp = string.Compare(a.mapName, b.mapName, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
                return string.Compare(a.targetName, b.targetName, StringComparison.Ordinal);
            });
        }
        catch (Exception ex)
        {
            errors.Add($"이벤트수집오류:{ex.Message}");
        }
    }

    // 맵 라벨을 한글 지역 이름으로 변환한다.
    private static string resolveMapName(string mapLabel)
    {
        if (string.IsNullOrWhiteSpace(mapLabel))
        {
            return string.Empty;
        }

        LanguageBase? lang = safeCall(() => DaySceneLanguage.GetMapLanguageData(mapLabel));
        if (lang != null)
        {
            string name = safeText(() => lang.Name, string.Empty);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return mapLabel;
    }

    // 희귀 손님 ID로 한글 이름을 조회한다.
    private static string resolveSpecialGuestName(int guestId, string fallbackKey)
    {
        LanguageBase? lang = safeCall(() => DataBaseLanguage.GetSpecialGuestLang(guestId));
        if (lang != null)
        {
            string name = safeText(() => lang.Name, string.Empty);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return resolveNpcOrMerchantName(fallbackKey);
    }

    // NPC 키 또는 상인 키를 한글 이름으로 변환한다(희귀 NPC -> 낮 씬 NPC 언어 테이블 -> DataBaseDay.allNPCs 순).
    private static string resolveNpcOrMerchantName(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        try
        {
            int specialId = RunTimeAlbum.RefSpecialNPCId(key);
            if (specialId >= 0)
            {
                LanguageBase? specialLang = safeCall(() => DataBaseLanguage.GetSpecialGuestLang(specialId));
                if (specialLang != null)
                {
                    string name = safeText(() => specialLang.Name, string.Empty);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
        }
        catch
        {
            // 일반 NPC/상인인 경우 다음 조회로 진행한다.
        }

        string dayNpcName = safeText(() => DaySceneLanguage.RefDaySceneName(key), string.Empty);
        if (!string.IsNullOrWhiteSpace(dayNpcName))
        {
            return dayNpcName;
        }

        try
        {
            var allNpcs = DataBaseDay.allNPCs;
            if (allNpcs != null && allNpcs.ContainsKey(key))
            {
                NPC npc = allNpcs[key];
                LanguageBase? lang = safeCall(() => npc.identity.GetLanguageData());
                if (lang != null)
                {
                    string name = safeText(() => lang.Name, string.Empty);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
        }
        catch
        {
            // 조회 실패 시 원본 키를 반환한다.
        }

        return key;
    }

    // 퀘스트 라벨에서 한글 퀘스트 제목을 조회한다.
    private static string resolveMissionTitle(string missionLabel)
    {
        LanguageBase? lang = safeCall(() => DataBaseLanguage.GetMissionLanguage(missionLabel));
        if (lang != null)
        {
            string name = safeText(() => lang.Name, string.Empty);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return missionLabel;
    }

    // 예외 가능성이 있는 Il2Cpp 참조형 호출을 감싼다.
    private static T? safeCall<T>(Func<T> getter) where T : class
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

    // 예외 가능성이 있는 문자열 조회를 감싼다.
    private static string safeText(Func<string> getter, string fallback)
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

    // 예외 가능성이 있는 bool 조회를 감싼다.
    private static bool safeBool(Func<bool> getter, bool fallback = false)
    {
        try
        {
            return getter();
        }
        catch
        {
            return fallback;
        }
    }
}
