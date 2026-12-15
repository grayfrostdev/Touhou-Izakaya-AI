using System;
using System.Collections.Generic;
using DayScene.UI;
using GameData.RunTime.Common;
using GameData.RunTime.DaySceneUtility;
using GameData.RunTime.DaySceneUtility.Collection;
using HarmonyLib;

namespace MystiaNightAI.Services;

// 낮 시간 중 상점(일반 상점 및 향림당) 패널 오픈을 Harmony로 감지하여 오늘 방문한 상점 키를 추적한다.
public static class DayShopVisitTracker
{
    private const string harmonyId = "com.touhouizakaya.nightai.dayshopvisittracker";

    private static readonly HashSet<string> visitedMerchantKeys = new(StringComparer.OrdinalIgnoreCase);
    private static int trackedActualDay = -1;
    private static Harmony? harmonyInstance;

    // 상점·향림당 패널 오픈 메서드에 Harmony 패치를 1회 등록한다.
    public static void installPatches()
    {
        if (harmonyInstance != null)
        {
            return;
        }

        try
        {
            harmonyInstance = new Harmony(harmonyId);
            harmonyInstance.PatchAll(typeof(DayShopVisitTracker));
            Plugin.log?.LogInfo("[낮상점추적] 상점 방문 추적 패치 등록 완료");
        }
        catch (Exception ex)
        {
            Plugin.log?.LogError($"[낮상점추적] Harmony 패치 등록 실패:\n{ex}");
        }
    }

    // 핫 리로드 또는 종료 시 Harmony 패치를 해제한다.
    public static void uninstallPatches()
    {
        try
        {
            harmonyInstance?.UnpatchSelf();
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[낮상점추적] Harmony 패치 해제 오류: {ex.Message}");
        }
        finally
        {
            harmonyInstance = null;
        }
    }

    // 날짜가 변경되었으면 오늘 방문 기록을 초기화한다.
    public static void syncDay(int currentActualDay)
    {
        if (currentActualDay <= 0)
        {
            return;
        }

        if (trackedActualDay != currentActualDay)
        {
            trackedActualDay = currentActualDay;
            visitedMerchantKeys.Clear();
        }
    }

    // 지정한 상점 키를 오늘 방문했는지 반환한다.
    public static bool hasVisitedToday(string merchantKey)
    {
        if (string.IsNullOrWhiteSpace(merchantKey))
        {
            return false;
        }

        return visitedMerchantKeys.Contains(merchantKey);
    }

    // 오늘 방문 완료한 상점 키 개수를 반환한다.
    public static int getVisitedCount()
    {
        return visitedMerchantKeys.Count;
    }

    // 상점 키를 오늘 방문 목록에 기록한다.
    public static void markVisited(string? merchantKey)
    {
        if (string.IsNullOrWhiteSpace(merchantKey))
        {
            return;
        }

        try
        {
            GameDate date = RunTimePlayerData.GetDay();
            syncDay(date.ActuallDay);
        }
        catch
        {
            // 날짜 조회 실패 시 기존 추적 일자를 유지한다.
        }

        if (visitedMerchantKeys.Add(merchantKey))
        {
            Plugin.log?.LogInfo($"[낮상점추적] 상점 방문 기록: {merchantKey}");
        }
    }

    // 일반 상점 패널이 열릴 때 해당 상인 키를 방문 처리한다.
    [HarmonyPatch(typeof(UIManager), nameof(UIManager.OpenShopPannel))]
    [HarmonyPostfix]
    private static void onOpenShopPanelPostfix(TrackedMerchant? merchantData)
    {
        try
        {
            string? key = merchantData?.key;
            markVisited(key);
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[낮상점추적] OpenShopPannel 후킹 오류: {ex.Message}");
        }
    }

    // 향림당 패널이 열릴 때 향림당 상점 키를 방문 처리한다.
    [HarmonyPatch(typeof(UIManager), nameof(UIManager.OpenKourindouPannel))]
    [HarmonyPostfix]
    private static void onOpenKourindouPanelPostfix(TrackedMerchant? merchantData)
    {
        try
        {
            string? key = merchantData?.key;
            if (string.IsNullOrWhiteSpace(key))
            {
                key = RunTimeDayScene.KOURINDOU_ID;
            }
            markVisited(key);
        }
        catch (Exception ex)
        {
            Plugin.log?.LogWarning($"[낮상점추적] OpenKourindouPannel 후킹 오류: {ex.Message}");
        }
    }
}
