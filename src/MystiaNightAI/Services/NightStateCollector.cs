using System;
using System.Collections.Generic;
using System.Text;
using GameData.Core.Collections;
using GameData.Core.Collections.NightSceneUtility;
using GameData.CoreLanguage;
using GameData.CoreLanguage.Collections;
using GameData.Profile;
using GameData.RunTime.Common;
using GameData.RunTime.NightSceneUtility;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MystiaNightAI.AI;
using MystiaNightAI.Models;
using NightScene.CookingUtility;
using NightScene.EventUtility;
using NightScene.GuestManagementUtility;
using NightScene.Input;
using NightScene.PartnerUtility;
using NightScene.Tiles;
using NightScene.UI;
using NightScene.UI.EventUtility;
using UnityEngine;

namespace MystiaNightAI.Services;

// 밤 영업 씬에서 실시간으로 변하는 동적 상태만 가볍게 수집하고, 정적 캐시(NightSessionCache)와 결합해 AI 행동을 산출한다.
public static class NightStateCollector
{
    private const double decisionCacheTtlSeconds = 0.5;

    private static string lastDecisionSignature = string.Empty;
    private static List<PlannedAction> lastPlannedActions = new();
    private static List<WaitingAction> lastWaitingActions = new();
    private static DateTime lastDecisionUtc = DateTime.MinValue;

    // 외부 워치독 등에서 다음 수집 시 의사결정 캐시를 무시하고 즉시 재계산하도록 강제한다.
    public static void forceNextDecisionRefresh()
    {
        lastDecisionSignature = string.Empty;
        lastDecisionUtc = DateTime.MinValue;
    }

    // 현재 씬이 밤 영업 씬인지 검증한 뒤, 1회 캐싱된 정적 메타와 실시간 동적 상태를 결합해 AI 상위 5개 행동을 계산한다.
    public static NightStateSnapshot collect()
    {
        NightStateSnapshot snapshot = new()
        {
            capturedTimeText = DateTime.Now.ToString("HH:mm:ss")
        };

        // 밤 영업 씬의 핵심 MonoSingleton이 모두 존재하지 않으면 캐시를 비우고 즉시 반환한다.
        if (!NightScene.SceneManager.hasInstance ||
            !GuestsManager.hasInstance ||
            !CookSystemManager.hasInstance ||
            !TileManager.hasInstance)
        {
            NightSessionCache.reset();
            NightDecisionEngine.resetReservations();
            SpecialGuestServeLogger.reset();
            lastDecisionSignature = string.Empty;
            lastPlannedActions.Clear();
            lastWaitingActions.Clear();
            lastDecisionUtc = DateTime.MinValue;
            snapshot.isInNightScene = false;
            return snapshot;
        }

        snapshot.isInNightScene = true;
        List<string> errors = new();

        NightSessionCache.ensureLoaded(errors);
        applyCachedStaticRules(snapshot);

        collectPlayerAndNightMeta(snapshot, errors);
        collectSongAndSpellBuffs(snapshot, errors);
        collectGuestsAndOrders(snapshot, errors);
        collectCookersDynamic(snapshot, errors);
        collectTray(snapshot, errors);
        collectIngredientsDynamic(snapshot, errors);
        collectDailyMenuCountsDynamic(snapshot, errors);

        try
        {
            string signature = buildDecisionSignature(snapshot);
            DateTime nowUtc = DateTime.UtcNow;
            bool ttlExpired = (nowUtc - lastDecisionUtc).TotalSeconds >= decisionCacheTtlSeconds;
            if (ttlExpired ||
                !string.Equals(signature, lastDecisionSignature, StringComparison.Ordinal) ||
                lastPlannedActions.Count == 0)
            {
                lastPlannedActions = NightDecisionEngine.planTopActions(snapshot, 5, NightSessionCache.guideConfig);
                lastWaitingActions = new List<WaitingAction>(NightDecisionEngine.waitingActions);
                lastDecisionSignature = buildDecisionSignature(snapshot);
                lastDecisionUtc = nowUtc;
            }
            snapshot.plannedActions = new List<PlannedAction>(lastPlannedActions);
            snapshot.waitingActions = new List<WaitingAction>(lastWaitingActions);
        }
        catch (Exception ex)
        {
            errors.Add($"AI의사결정오류:{ex.Message}");
        }

        if (errors.Count > 0)
        {
            snapshot.errorMessage = string.Join(" | ", errors);
        }

        return snapshot;
    }

    // 의사결정 결과에 영향을 주는 핵심 상태(기구 단계·주문·트레이·피버·예약 버전) 시그니처를 생성한다.
    private static string buildDecisionSignature(NightStateSnapshot snapshot)
    {
        StringBuilder sb = new(256);
        sb.Append(snapshot.isIzakayaClosing ? '1' : '0')
          .Append(snapshot.hasActivatedFeverOnce ? '1' : '0')
          .Append(snapshot.songBuff.isFeverActive ? '1' : '0')
          .Append(snapshot.songBuff.isThrowDeliver ? '1' : '0')
          .Append(snapshot.songBuff.passion >= 100 ? '1' : '0')
          .Append('|').Append(NightDecisionEngine.reservationVersion);

        sb.Append("|C:");
        foreach (CookerSnapshot cooker in snapshot.cookers)
        {
            if (cooker.isEmptyDesk)
            {
                continue;
            }
            sb.Append(cooker.gridIndex).Append(':')
              .Append(cooker.phaseName).Append(':')
              .Append(cooker.chosenRecipeName).Append(':')
              .Append(cooker.resultName).Append(';');
        }

        sb.Append("|T:").Append(snapshot.tray.isTrayFull ? '1' : '0').Append(':');
        foreach (FoodItemSnapshot item in snapshot.tray.items)
        {
            sb.Append(item.id).Append(':').Append(item.name).Append(':').Append(item.sellableTypeName).Append(';');
        }

        sb.Append("|G:");
        foreach (GuestSnapshot guest in snapshot.guests)
        {
            OrderSnapshot? order = guest.currentOrder;
            if (order == null || order.isFullfilled)
            {
                continue;
            }

            bool isUrgent = guest.maxPatient > 0 && guest.currentPatient >= 0 &&
                            ((double)guest.currentPatient / guest.maxPatient) < 0.25;
            sb.Append(guest.deskCode).Append(':')
              .Append(guest.isSpecial ? 'S' : 'N').Append(':')
              .Append(guest.guestName).Append(':')
              .Append(order.needsFood ? '1' : '0')
              .Append(order.needsBeverage ? '1' : '0')
              .Append(order.isFoodOccupiedByPartnerCook ? '1' : '0')
              .Append(order.isFoodOccupiedByPartnerWaitress ? '1' : '0')
              .Append(order.isBeverageOccupiedByPartnerBarmaid ? '1' : '0')
              .Append(isUrgent ? '1' : '0').Append(':')
              .Append(order.requestFoodIdOrTag).Append(':')
              .Append(order.requestBeverageIdOrTag).Append(':')
              .Append(order.servedFoodText).Append(':')
              .Append(order.servedBeverageText).Append(';');
        }

        return sb.ToString();
    }

    // 1회 캐싱된 유행 태그, 태그 충돌 규칙, 활성 퀘스트 라벨을 스냅샷에 연결한다.
    private static void applyCachedStaticRules(NightStateSnapshot snapshot)
    {
        snapshot.popLikeFoodTagIds.AddRange(NightSessionCache.popLikeFoodTagIds);
        snapshot.popHateFoodTagIds.AddRange(NightSessionCache.popHateFoodTagIds);
        snapshot.popLikeBevTagIds.AddRange(NightSessionCache.popLikeBevTagIds);
        snapshot.popHateBevTagIds.AddRange(NightSessionCache.popHateBevTagIds);
        foreach (var pair in NightSessionCache.tagRules)
        {
            snapshot.tagRules[pair.Key] = pair.Value;
        }
        snapshot.activeQuestLabels.AddRange(NightSessionCache.activeQuestLabels);
        snapshot.preferredFeverRecipe = NightSessionCache.preferredFeverRecipe;
    }

    // 미스티아의 현재 그리드 좌표, 남은 밤 영업 시간, 현재 콤보, 동료 기절 여부를 수집한다.
    private static void collectPlayerAndNightMeta(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            NightScene.SceneManager sceneMgr = NightScene.SceneManager.Instance;
            if (sceneMgr != null)
            {
                WorkScenePlayerInputGenerator? player = sceneMgr.PlayerCharacter;
                if (player != null)
                {
                    Vector3Int pos = player.GridPosition;
                    snapshot.hasPlayerPosition = true;
                    snapshot.playerGridX = pos.x;
                    snapshot.playerGridY = pos.y;
                }
            }

            if (EventManager.hasInstance && EventManager.Instance != null)
            {
                EventManager evtMgr = EventManager.Instance;
                snapshot.remainingNightSeconds = evtMgr.RealTimeCountDown;
                snapshot.currentCombo = evtMgr.CurrentCombo;
            }

            if (PartnerManager.hasInstance && PartnerManager.Instance != null)
            {
                var stunedList = PartnerManager.Instance.stunedPartners;
                if (stunedList != null)
                {
                    foreach (var group in stunedList)
                    {
                        if (group != null && group.Count > 0)
                        {
                            snapshot.hasStunnedPartner = true;
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"플레이어메타수집오류:{ex.Message}");
        }
    }

    // 노래(열정·피버·참새의 노래) 버프 및 시간제·횟수제·UI 상시 스펠카드/버프와 남은 지속시간을 수집한다.
    private static void collectSongAndSpellBuffs(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            HashSet<IntPtr> matchedUiPointers = new();
            BuffModule? buffMod = (UIManager.hasInstance && UIManager.Instance != null)
                ? UIManager.Instance.buffModule
                : null;
            SongBuffSnapshot song = snapshot.songBuff;

            if (EventManager.hasInstance && EventManager.Instance != null)
            {
                EventManager evtMgr = EventManager.Instance;
                song.passion = evtMgr.passion;
                song.currentMusicLevel = evtMgr.CurrentMusicLevel;
                song.isFeverActive = evtMgr.IsPlayerFever;
                if (song.isFeverActive)
                {
                    NightSessionCache.hasActivatedFeverOnce = true;
                }
                snapshot.hasActivatedFeverOnce = NightSessionCache.hasActivatedFeverOnce;
                song.isSparrowTuneActive = evtMgr.ShouldEvaluateUnderSparrowTune;
                song.isFreeCook = evtMgr.IsFreeCook;
                song.isPatientFrozen = evtMgr.ShouldGuestPatientFreeze;
                song.isThrowDeliver = evtMgr.ShouldPlayerThrowDeliver;

                snapshot.isSpellCutinPlaying = evtMgr.m_SpellDeclareInstance != null && evtMgr.m_SpellDeclareInstance.activeInHierarchy;
                snapshot.pendingSpellQueueCount = evtMgr.spellExecutionQueue != null ? evtMgr.spellExecutionQueue.Count : 0;

                HashSet<EventManager.BuffType> feverTypes = buildBuffTypeSet(evtMgr.IsPlayerFeverCheck);
                HashSet<EventManager.BuffType> sparrowTypes = buildBuffTypeSet(evtMgr.ShouldEvaluateUnderSparrowTuneCheck);

                var timedDict = evtMgr.registeredTimedBuff;
                if (timedDict != null)
                {
                    foreach (var outerPair in timedDict)
                    {
                        EventManager.BuffType buffType = outerPair.Key;
                        var guidDict = outerPair.Value;
                        if (guidDict == null)
                        {
                            continue;
                        }

                        bool isFeverType = feverTypes.Contains(buffType);
                        bool isSparrowType = sparrowTypes.Contains(buffType);
                        bool isSong = isFeverType || isSparrowType || buffType == EventManager.BuffType.Fever;

                        ObjectLanguageBase? buffLang = NightSessionCache.safeCall(() => DataBaseLanguage.RefBuffLang(buffType));
                        string displayName = NightSessionCache.getObjectLangName(buffLang, buffType.ToString());
                        string desc = buffLang != null ? NightSessionCache.safeText(() => buffLang.Description, string.Empty) : string.Empty;

                        foreach (var innerPair in guidDict)
                        {
                            EventManager.ScheduledFunction? sched = innerPair.Value;
                            int remainSec = sched != null ? sched.RemainTime : -1;

                            if (isFeverType && remainSec > 0)
                            {
                                song.feverRemainSeconds = Math.Max(song.feverRemainSeconds, remainSec);
                            }

                            if (isSparrowType && remainSec > 0)
                            {
                                song.sparrowTuneRemainSeconds = Math.Max(song.sparrowTuneRemainSeconds, remainSec);
                            }

                            string finalName = displayName;
                            string finalDesc = desc;
                            BuffElement? uiElem = tryFindUiBuffElement(buffMod, innerPair.Key);
                            if (uiElem != null)
                            {
                                matchedUiPointers.Add(uiElem.Pointer);
                                string uiTitle = NightSessionCache.safeText(() => uiElem.title, string.Empty);
                                string uiDesc = NightSessionCache.safeText(() => uiElem.description, string.Empty);
                                if (!string.IsNullOrWhiteSpace(uiTitle))
                                {
                                    finalName = uiTitle;
                                }
                                if (!string.IsNullOrWhiteSpace(uiDesc))
                                {
                                    finalDesc = uiDesc;
                                }
                            }

                            string category = isSong
                                ? "노래/피버"
                                : remainSec >= 0 ? "시간제스펠/버프" : "상시버프";

                            snapshot.activeBuffs.Add(new ActiveBuffSnapshot
                            {
                                buffTypeName = buffType.ToString(),
                                displayName = finalName,
                                category = category,
                                isSongBuff = isSong,
                                isSpecialGuestSpell = !isSong && isSpecialGuestSpellBuff(buffType),
                                remainSeconds = remainSec >= 0 ? remainSec : -1,
                                remainCount = -1,
                                description = finalDesc
                            });
                        }
                    }
                }

                var countedDict = evtMgr.registeredCountedBuff;
                if (countedDict != null)
                {
                    foreach (var pair in countedDict)
                    {
                        EventManager.BuffType buffType = pair.Key;
                        CountedBuffData data = pair.Value;

                        ObjectLanguageBase? buffLang = NightSessionCache.safeCall(() => DataBaseLanguage.RefBuffLang(buffType));
                        string displayName = NightSessionCache.getObjectLangName(buffLang, buffType.ToString());
                        string desc = buffLang != null ? NightSessionCache.safeText(() => buffLang.Description, string.Empty) : string.Empty;

                        BuffElement? uiElem = tryFindUiBuffElement(buffMod, data.guid);
                        if (uiElem != null)
                        {
                            matchedUiPointers.Add(uiElem.Pointer);
                            string uiTitle = NightSessionCache.safeText(() => uiElem.title, string.Empty);
                            string uiDesc = NightSessionCache.safeText(() => uiElem.description, string.Empty);
                            if (!string.IsNullOrWhiteSpace(uiTitle))
                            {
                                displayName = uiTitle;
                            }
                            if (!string.IsNullOrWhiteSpace(uiDesc))
                            {
                                desc = uiDesc;
                            }
                        }

                        snapshot.activeBuffs.Add(new ActiveBuffSnapshot
                        {
                            buffTypeName = buffType.ToString(),
                            displayName = displayName,
                            category = "횟수제스펠/버프",
                            isSongBuff = false,
                            isSpecialGuestSpell = isSpecialGuestSpellBuff(buffType),
                            remainSeconds = -1,
                            remainCount = data.count,
                            description = desc
                        });
                    }
                }
            }

            if (buffMod != null && buffMod.registeredBuffElement != null)
            {
                foreach (var entry in buffMod.registeredBuffElement)
                {
                    BuffElement? elem = entry.Item2;
                    if (elem == null || matchedUiPointers.Contains(elem.Pointer))
                    {
                        continue;
                    }

                    string title = NightSessionCache.safeText(() => elem.title, "UI버프");
                    string desc = NightSessionCache.safeText(() => elem.description, string.Empty);

                    bool mergedIntoExisting = false;
                    foreach (ActiveBuffSnapshot existing in snapshot.activeBuffs)
                    {
                        if (string.Equals(existing.displayName, title, StringComparison.Ordinal) &&
                            existing.description.Contains("$"))
                        {
                            if (!string.IsNullOrWhiteSpace(desc))
                            {
                                existing.description = desc;
                            }
                            mergedIntoExisting = true;
                            break;
                        }
                    }

                    if (mergedIntoExisting)
                    {
                        continue;
                    }

                    snapshot.activeBuffs.Add(new ActiveBuffSnapshot
                    {
                        buffTypeName = "UIElement",
                        displayName = title,
                        category = "상시/UI버프",
                        isSongBuff = false,
                        remainSeconds = -1,
                        remainCount = -1,
                        description = desc
                    });
                }
            }

            snapshot.isAnySpellOrBuffActive = snapshot.activeBuffs.Count > 0 || snapshot.isSpellCutinPlaying;
        }
        catch (Exception ex)
        {
            errors.Add($"버프스펠수집오류:{ex.Message}");
        }
    }

    // 손님·주문·인내심·기분·선호/기피·예산·퀘스트/스펠/유대 및 동료 점유 상태를 수집한다.
    private static void collectGuestsAndOrders(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            GuestsManager guestsMgr = GuestsManager.Instance;
            if (guestsMgr == null)
            {
                return;
            }

            snapshot.isIzakayaClosing = guestsMgr.isIzakayaClosing;
            snapshot.occupiedDeskCount = guestsMgr.CurrentOccupiedDeskNum;
            snapshot.maxDeskCount = guestsMgr.MaxDeskNum;

            var deskDict = guestsMgr.AllGuestsControllersInDesk;
            if (deskDict == null)
            {
                return;
            }

            TileManager? tileMgr = TileManager.hasInstance ? TileManager.Instance : null;
            var guestTables = tileMgr != null ? tileMgr.GuestTables : null;
            HashSet<string> questSet = new(snapshot.activeQuestLabels, StringComparer.OrdinalIgnoreCase);

            foreach (var pair in deskDict)
            {
                GuestGroupController? controller = pair.Value;
                if (controller == null)
                {
                    continue;
                }

                try
                {
                    int deskCode = controller.DeskCode;
                    Il2CppStructArray<int>? likeFoodArr = controller.EvaluateLikeFoodTags;
                    Il2CppStructArray<int>? hateFoodArr = controller.EvaluateHateFoodTags;
                    Il2CppStructArray<int>? likeBevArr = controller.LikeBevTags;
                    Il2CppStructArray<int>? hateBevArr = controller.HateBevTags;

                    GuestSnapshot guest = new()
                    {
                        deskCode = deskCode,
                        guestName = NightSessionCache.safeText(() => controller.OnGetGuestName(), $"좌석#{deskCode}"),
                        isSpecial = controller.ControllType == GuestsManager.GuestType.Special,
                        isOrdering = controller.IsOrdering,
                        mood = controller.Mood,
                        currentPatient = controller.CurrentPatient,
                        maxPatient = controller.MaxPatient,
                        baseFund = controller.BaseFundCarry,
                        maxFund = controller.MaxFundCarry,
                        extraFund = controller.ExtraFundByBuff,
                        enduranceLimit = controller.EnduranceLimit,
                        likeFoodTags = NightSessionCache.resolveFoodTags(likeFoodArr),
                        hateFoodTags = NightSessionCache.resolveFoodTags(hateFoodArr),
                        likeBevTags = NightSessionCache.resolveBevTags(likeBevArr),
                        hateBevTags = NightSessionCache.resolveBevTags(hateBevArr),
                        likeFoodTagIds = NightSessionCache.toIntList(likeFoodArr),
                        hateFoodTagIds = NightSessionCache.toIntList(hateFoodArr),
                        likeBevTagIds = NightSessionCache.toIntList(likeBevArr),
                        hateBevTagIds = NightSessionCache.toIntList(hateBevArr)
                    };

                    if (guest.isSpecial)
                    {
                        SpecialGuestsController? specialCtrl = controller.TryCast<SpecialGuestsController>();
                        if (specialCtrl != null && specialCtrl.SpecialGuest != null)
                        {
                            SpecialGuest spData = specialCtrl.SpecialGuest;
                            guest.specialGuestId = spData.Id;
                            guest.specialGuestStringId = NightSessionCache.safeText(() => spData.stringId, string.Empty);
                            guest.canTriggerSpellCard = specialCtrl.GuestSpellBase != null;

                            var recorded = RunTimeAlbum.RecordedSpecialNPCs;
                            if (recorded != null && recorded.ContainsKey(guest.specialGuestId))
                            {
                                RunTimeAlbum.SpecialGuestRunTimeData albumData = recorded[guest.specialGuestId];
                                if (albumData != null)
                                {
                                    guest.bondLevel = albumData.CurrentBondLevel;
                                    guest.bondExp = albumData.CurrentBondExp;
                                }
                            }

                            if ((!string.IsNullOrWhiteSpace(guest.specialGuestStringId) && questSet.Contains(guest.specialGuestStringId)) ||
                                questSet.Contains(guest.guestName))
                            {
                                guest.isQuestTarget = true;
                                guest.questReason = "진행중 퀘스트 대상";
                            }
                        }
                    }

                    if (guestTables != null && guestTables.ContainsKey(deskCode))
                    {
                        TileManager.GuestTableData tableData = guestTables[deskCode];
                        Vector3Int tablePos = tableData.tablePosition;
                        guest.hasTablePosition = true;
                        guest.tableGridX = tablePos.x;
                        guest.tableGridY = tablePos.y;

                        if (snapshot.hasPlayerPosition)
                        {
                            guest.distanceFromPlayer = Math.Abs(snapshot.playerGridX - tablePos.x) +
                                                       Math.Abs(snapshot.playerGridY - tablePos.y);
                        }
                    }

                    GuestsManager.OrderBase? rawOrder =
                        (controller.AllOrdersCount > 0 && controller.AllOrdersData != null && controller.AllOrdersData.Count > 0)
                            ? NightSessionCache.safeCall(() => controller.PeekOrders())
                            : null;
                    if (rawOrder != null)
                    {
                        guest.currentOrder = buildOrderSnapshot(rawOrder, guest);
                    }

                    snapshot.guests.Add(guest);
                }
                catch (Exception guestEx)
                {
                    errors.Add($"좌석#{pair.Key}손님오류:{guestEx.Message}");
                }
            }

            snapshot.guests.Sort((a, b) => a.deskCode.CompareTo(b.deskCode));
        }
        catch (Exception ex)
        {
            errors.Add($"손님수집오류:{ex.Message}");
        }
    }

    // OrderBase를 일반 주문 또는 특수 주문으로 캐스팅하고 동료 점유·던지기 비행 중 상태를 연결한다.
    private static OrderSnapshot buildOrderSnapshot(GuestsManager.OrderBase rawOrder, GuestSnapshot guest)
    {
        Sellable? effectiveFood = rawOrder.ServFood ?? rawOrder.ServedFoodInAir;
        Sellable? effectiveBev = rawOrder.ServBeverage ?? rawOrder.ServedBeverageInAir;
        string servedFood = NightSessionCache.getCachedSellableName(effectiveFood);
        string servedBev = NightSessionCache.getCachedSellableName(effectiveBev);

        OrderSnapshot orderSnap = new()
        {
            deskCode = guest.deskCode,
            hasTablePosition = guest.hasTablePosition,
            tableGridX = guest.tableGridX,
            tableGridY = guest.tableGridY,
            orderTypeName = rawOrder.Type.ToString(),
            isSpecialOrder = rawOrder.Type == GuestsManager.OrderBase.OrderType.Special,
            isFreeOrder = rawOrder.FreeOrder,
            isFullfilled = rawOrder.IsFullfilled,
            servedFoodText = servedFood,
            servedBeverageText = servedBev
        };

        if (PartnerManager.hasInstance && PartnerManager.Instance != null)
        {
            PartnerManager partnerMgr = PartnerManager.Instance;
            bool cookOccupied = safeHasPartnerOccupied(partnerMgr, PartnerBase.PartnerType.Cook, rawOrder);
            bool cookFinished = safeContainsOrderCookFinish(partnerMgr, guest.deskCode);
            orderSnap.isFoodOccupiedByPartnerCook = cookOccupied || cookFinished;
            orderSnap.isFoodOccupiedByPartnerWaitress = safeHasPartnerOccupied(partnerMgr, PartnerBase.PartnerType.Waitress, rawOrder);
            orderSnap.isBeverageOccupiedByPartnerBarmaid = safeHasPartnerOccupied(partnerMgr, PartnerBase.PartnerType.Barmaid, rawOrder);
        }

        GuestsManager.NormalOrder? normalOrder = rawOrder.TryCast<GuestsManager.NormalOrder>();
        if (normalOrder != null)
        {
            Sellable? reqFood = normalOrder.RequestFood;
            Sellable? reqBev = normalOrder.RequestBeverage;
            orderSnap.requestFoodIdOrTag = reqFood != null ? reqFood.Id : -1;
            orderSnap.requestFoodText = NightSessionCache.getCachedSellableName(reqFood);
            orderSnap.requestBeverageIdOrTag = reqBev != null ? reqBev.Id : -1;
            orderSnap.requestBeverageText = NightSessionCache.getCachedSellableName(reqBev);
            orderSnap.needsFood = !orderSnap.isFullfilled && orderSnap.requestFoodIdOrTag >= 0 && string.IsNullOrEmpty(servedFood);
            orderSnap.needsBeverage = !orderSnap.isFullfilled && orderSnap.requestBeverageIdOrTag >= 0 && string.IsNullOrEmpty(servedBev);
            return orderSnap;
        }

        GuestsManager.SpecialOrder? specialOrder = rawOrder.TryCast<GuestsManager.SpecialOrder>();
        if (specialOrder != null)
        {
            int foodTag = specialOrder.RequestFoodTag;
            int bevTag = specialOrder.RequestBeverageTag;
            orderSnap.requestFoodIdOrTag = foodTag;
            orderSnap.requestFoodText = NightSessionCache.resolveSingleFoodTag(foodTag);
            orderSnap.requestBeverageIdOrTag = bevTag;
            orderSnap.requestBeverageText = NightSessionCache.resolveSingleBevTag(bevTag);
            bool hasFoodTagRequest = !string.IsNullOrEmpty(orderSnap.requestFoodText) || foodTag >= 0;
            bool hasBevTagRequest = !string.IsNullOrEmpty(orderSnap.requestBeverageText) || bevTag >= 0;
            orderSnap.needsFood = !orderSnap.isFullfilled && hasFoodTagRequest && string.IsNullOrEmpty(servedFood);
            orderSnap.needsBeverage = !orderSnap.isFullfilled && hasBevTagRequest && string.IsNullOrEmpty(servedBev);
        }

        return orderSnap;
    }

    // 캐싱된 기구 정적 메타와 실시간 조리 단계·진행도·완성물만 결합한다.
    private static void collectCookersDynamic(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            CookSystemManager cookMgr = CookSystemManager.Instance;
            if (cookMgr == null || cookMgr.AllCookers == null)
            {
                return;
            }

            foreach (var pair in cookMgr.AllCookers)
            {
                CookController? cooker = pair.Value;
                if (cooker == null)
                {
                    continue;
                }

                NightSessionCache.cookerMetaByIndex.TryGetValue(cooker.GridIndex, out NightSessionCache.CookerStaticMeta? meta);
                Recipe? chosenRecipe = cooker.ChosenRecipe;
                Sellable? resultItem = cooker.Result;

                CookerSnapshot item = new()
                {
                    gridIndex = cooker.GridIndex,
                    gridX = meta != null ? meta.gridX : cooker.GridPosition.x,
                    gridY = meta != null ? meta.gridY : cooker.GridPosition.y,
                    isEmptyDesk = meta != null ? meta.isEmptyDesk : cooker.IsEmptyDesk,
                    cookerName = meta != null ? meta.cookerName : "조리기구",
                    cookerTypeName = meta != null ? meta.cookerTypeName : "None",
                    cookerSeriesName = meta != null ? meta.cookerSeriesName : "Base",
                    canTriggerSpecialSkill = meta != null && meta.canTriggerSpecialSkill,
                    canPartnerUse = cooker.CanCookerOpenByPartner,
                    cookTimeMultiplier = meta != null ? meta.cookTimeMultiplier : 1.0f,
                    assignedRole = meta != null ? meta.assignedRole : CookerRole.Shared,
                    phaseName = cooker.Phase.ToString(),
                    cookingProgress = cooker.CookingProgress,
                    chosenRecipeName = chosenRecipe != null ? NightSessionCache.getCachedSellableName(chosenRecipe.Food) : string.Empty,
                    resultName = NightSessionCache.getCachedSellableName(resultItem)
                };

                snapshot.cookers.Add(item);
            }

            snapshot.cookers.Sort((a, b) => a.gridIndex.CompareTo(b.gridIndex));
        }
        catch (Exception ex)
        {
            errors.Add($"조리기구수집오류:{ex.Message}");
        }
    }

    // 미스티아 서빙 트레이 용량 및 슬롯 내 아이템을 수집한다. (AI 연산 및 서빙 판단용)
    private static void collectTray(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            IzakayaTray trayMgr = IzakayaTray.Instance;
            if (trayMgr == null)
            {
                return;
            }

            TraySnapshot traySnap = new()
            {
                trayMaxNum = trayMgr.TrayMaxNum,
                isTrayEmpty = trayMgr.IsTrayEmpty,
                isTrayFull = trayMgr.IsTrayFull
            };

            if (trayMgr.Tray != null && trayMgr.Tray.Elements != null)
            {
                foreach (Sellable? item in trayMgr.Tray.Elements)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    traySnap.items.Add(new FoodItemSnapshot
                    {
                        id = item.Id,
                        name = NightSessionCache.getCachedSellableName(item),
                        sellableTypeName = item.Type.ToString(),
                        tagIds = NightSessionCache.collectSellableTagIds(item)
                    });
                }
            }

            snapshot.tray = traySnap;
        }
        catch (Exception ex)
        {
            errors.Add($"트레이수집오류:{ex.Message}");
        }
    }

    // 보유 재료 ID와 수량만 읽고 정적 메타는 NightSessionCache에서 O(1)로 결합한다.
    private static void collectIngredientsDynamic(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            var ingDict = RunTimeStorage.Ingredients;
            if (ingDict == null)
            {
                return;
            }

            foreach (var pair in ingDict)
            {
                if (pair.Value <= 0)
                {
                    continue;
                }

                StockItemSnapshot meta = NightSessionCache.getOrLoadIngredientMeta(pair.Key);
                snapshot.ingredients.Add(new StockItemSnapshot
                {
                    id = meta.id,
                    name = meta.name,
                    count = pair.Value,
                    price = meta.price,
                    level = meta.level,
                    isRare = meta.isRare,
                    tags = meta.tags,
                    tagIds = meta.tagIds
                });
            }

            snapshot.ingredients.Sort((a, b) => a.count.CompareTo(b.count));
        }
        catch (Exception ex)
        {
            errors.Add($"재료수집오류:{ex.Message}");
        }
    }

    // 오늘 편성된 레시피 8종과 음료 8종의 잔여 수량만 갱신해 캐시 메타와 결합한다. (창고 전체 스캔 없음)
    private static void collectDailyMenuCountsDynamic(NightStateSnapshot snapshot, List<string> errors)
    {
        try
        {
            IzakayaConfigure config = IzakayaConfigure.Instance;
            if (config == null)
            {
                return;
            }

            if (config.DailyRecipes != null)
            {
                foreach (Recipe? recipe in config.DailyRecipes)
                {
                    if (recipe == null)
                    {
                        continue;
                    }

                    if (!NightSessionCache.dailyRecipeMetaById.TryGetValue(recipe.Id, out RecipeSnapshot? meta))
                    {
                        continue;
                    }

                    snapshot.dailyRecipes.Add(new RecipeSnapshot
                    {
                        id = meta.id,
                        foodId = meta.foodId,
                        foodName = meta.foodName,
                        basePrice = meta.basePrice,
                        cookerTypeName = meta.cookerTypeName,
                        cookTime = meta.cookTime,
                        cookCount = recipe.CookCount,
                        foodTagIds = meta.foodTagIds,
                        foodBanTagIds = meta.foodBanTagIds,
                        ingredientIds = meta.ingredientIds,
                        ingredientCount = meta.ingredientCount,
                        ingredientNames = meta.ingredientNames
                    });
                }
            }

            // 특수 손님용 전체 보유 레시피의 현재 재료 기준 조리 가능 수량을 계산해 allRecipes에 채운다.
            Dictionary<int, int> stockById = new(snapshot.ingredients.Count);
            foreach (StockItemSnapshot ing in snapshot.ingredients)
            {
                stockById[ing.id] = ing.count;
            }

            foreach (RecipeSnapshot meta in NightSessionCache.obtainedRecipeMetaById.Values)
            {
                int cookableCount = computeCookableCount(meta, stockById);
                snapshot.allRecipes.Add(new RecipeSnapshot
                {
                    id = meta.id,
                    foodId = meta.foodId,
                    foodName = meta.foodName,
                    basePrice = meta.basePrice,
                    cookerTypeName = meta.cookerTypeName,
                    cookTime = meta.cookTime,
                    cookCount = cookableCount,
                    foodTagIds = meta.foodTagIds,
                    foodBanTagIds = meta.foodBanTagIds,
                    ingredientIds = meta.ingredientIds,
                    ingredientCount = meta.ingredientCount,
                    ingredientNames = meta.ingredientNames
                });
            }

            if (config.DailyBeverages != null)
            {
                foreach (Sellable? bev in config.DailyBeverages)
                {
                    if (bev == null)
                    {
                        continue;
                    }

                    if (!NightSessionCache.dailyBeverageMetaById.TryGetValue(bev.Id, out BeverageSnapshot? meta))
                    {
                        continue;
                    }

                    snapshot.dailyBeverages.Add(new BeverageSnapshot
                    {
                        id = meta.id,
                        name = meta.name,
                        price = meta.price,
                        stockCount = RunTimeStorage.GetBeverageCountById(meta.id),
                        level = meta.level,
                        isRare = meta.isRare,
                        tags = meta.tags,
                        tagIds = meta.tagIds
                    });
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"오늘메뉴수량오류:{ex.Message}");
        }
    }

    // 레시피 기본 재료 목록과 현재 인벤토리 재고를 비교해 최대 조리 가능 횟수를 계산한다.
    private static int computeCookableCount(RecipeSnapshot recipe, Dictionary<int, int> stockById)
    {
        if (recipe.ingredientIds.Count == 0)
        {
            return Math.Max(0, recipe.cookCount);
        }

        Dictionary<int, int> requiredById = new();
        foreach (int ingId in recipe.ingredientIds)
        {
            requiredById[ingId] = requiredById.TryGetValue(ingId, out int prev) ? prev + 1 : 1;
        }

        int minCookable = int.MaxValue;
        foreach (var pair in requiredById)
        {
            int stock = stockById.TryGetValue(pair.Key, out int found) ? found : 0;
            int possible = stock / pair.Value;
            if (possible < minCookable)
            {
                minCookable = possible;
            }
        }

        return minCookable == int.MaxValue ? 0 : minCookable;
    }

    // 희귀 손님 스펠카드(긍정·부정) BuffType인지 판별한다.
    private static bool isSpecialGuestSpellBuff(EventManager.BuffType buffType)
    {
        switch (buffType)
        {
            case EventManager.BuffType.Null:
            case EventManager.BuffType.Fever:
            case EventManager.BuffType.ExtraMood:
            case EventManager.BuffType.BestEvalPercentage:
            case EventManager.BuffType.Tip_Exceptional:
            case EventManager.BuffType.ExtraFeeForever:
            case EventManager.BuffType.ExtraFeeRate:
            case EventManager.BuffType.ExtraOrder:
            case EventManager.BuffType.BaseCostSet:
            case EventManager.BuffType.EatTimeMultiplier:
            case EventManager.BuffType.FreeCookPercentage:
            case EventManager.BuffType.NoBuffTime:
            case EventManager.BuffType.MoveFaster:
            case EventManager.BuffType.AddPasssionPerSec:
            case EventManager.BuffType.NormalGuestSpawnMultiplier:
            case EventManager.BuffType.OrderCycleRate:
            case EventManager.BuffType.SpawnNorm:
            case EventManager.BuffType.UnlockInfo:
                return false;
        }

        string name = buffType.ToString();
        if (name.StartsWith("Partner", StringComparison.Ordinal) ||
            name.StartsWith("RogueLike_", StringComparison.Ordinal) ||
            name.StartsWith("DECORATION_", StringComparison.Ordinal) ||
            name.StartsWith("BOSS_", StringComparison.Ordinal) ||
            name.StartsWith("Boss_", StringComparison.Ordinal) ||
            name.StartsWith("DLC5_BOSSBattle_", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    // EventManager 체크용 BuffType 배열을 조회용 HashSet으로 변환한다.
    private static HashSet<EventManager.BuffType> buildBuffTypeSet(Il2CppStructArray<EventManager.BuffType>? source)
    {
        HashSet<EventManager.BuffType> result = new();
        if (source == null)
        {
            return result;
        }

        foreach (EventManager.BuffType buffType in source)
        {
            result.Add(buffType);
        }

        return result;
    }

    // PartnerManager에서 특정 역할 동료가 해당 주문을 점유 중인지 안전하게 조회한다.
    private static bool safeHasPartnerOccupied(
        PartnerManager partnerMgr,
        PartnerBase.PartnerType partnerType,
        GuestsManager.OrderBase rawOrder)
    {
        try
        {
            return partnerMgr.HasOccupied(partnerType, rawOrder);
        }
        catch
        {
            return false;
        }
    }

    // PartnerManager에서 해당 좌석의 요리를 동료 요리사가 이미 완성했는지 안전하게 조회한다.
    private static bool safeContainsOrderCookFinish(PartnerManager partnerMgr, int deskCode)
    {
        try
        {
            return partnerMgr.allOrdersCookHasFinish != null && partnerMgr.allOrdersCookHasFinish.Contains(deskCode);
        }
        catch
        {
            return false;
        }
    }

    // BuffModule에서 Guid에 대응하는 UI BuffElement를 안전하게 조회한다.
    private static BuffElement? tryFindUiBuffElement(BuffModule? buffMod, Il2CppSystem.Guid guid)
    {
        if (buffMod == null)
        {
            return null;
        }

        try
        {
            return buffMod.TryGetBuffElement(guid, out BuffElement elem) ? elem : null;
        }
        catch
        {
            return null;
        }
    }
}
