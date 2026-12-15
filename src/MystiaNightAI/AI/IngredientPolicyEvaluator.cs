using System;
using MystiaNightAI.Models;

namespace MystiaNightAI.AI;

// 남은 손님 수, 인내심, 남은 영업 시간과 재료 재고를 바탕으로 추가 재료 투입량과 재고 비용을 계산한다.
public static class IngredientPolicyEvaluator
{
    // 현재 매장의 미완료 주문 수, 최소 인내심 비율, 남은 영업 시간을 종합해 혼잡도를 판정한다.
    public static BusyLevel evaluateBusyLevel(NightStateSnapshot snapshot)
    {
        int pendingOrders = 0;
        float minPatienceRatio = 1.0f;

        foreach (GuestSnapshot guest in snapshot.guests)
        {
            if (guest.currentOrder == null || guest.currentOrder.isFullfilled)
            {
                continue;
            }

            pendingOrders++;
            if (guest.maxPatient > 0 && guest.currentPatient >= 0)
            {
                float ratio = (float)guest.currentPatient / guest.maxPatient;
                if (ratio < minPatienceRatio)
                {
                    minPatienceRatio = ratio;
                }
            }
        }

        bool isNearClosing = snapshot.remainingNightSeconds > 0 && snapshot.remainingNightSeconds <= 45;
        if (pendingOrders >= 4 || minPatienceRatio < 0.35f || isNearClosing)
        {
            return BusyLevel.Busy;
        }

        if (pendingOrders <= 1 && minPatienceRatio >= 0.65f)
        {
            return BusyLevel.Relaxed;
        }

        return BusyLevel.Normal;
    }

    // 손님 유형(특수/일반), 퀘스트 여부, 인내심, 매장 혼잡도에 따라 허용할 최대 추가 재료 슬롯 수를 정한다.
    public static int getMaxExtraIngredientSlots(GuestSnapshot guest, BusyLevel busyLevel)
    {
        float patienceRatio = (guest.maxPatient > 0 && guest.currentPatient >= 0)
            ? (float)guest.currentPatient / guest.maxPatient
            : 1.0f;

        if (guest.isSpecial)
        {
            if (guest.isQuestTarget)
            {
                return 2;
            }

            if (busyLevel == BusyLevel.Busy || patienceRatio < 0.35f)
            {
                return 1;
            }

            return 2;
        }

        return busyLevel == BusyLevel.Relaxed ? 1 : 0;
    }

    // 남은 재고 수량에 따라 재료 1회 사용 비용을 산출하며, 극소량(5개 이하)은 필수 태그 외 사용을 차단한다.
    public static double computeStockCost(int stockCount, bool isRequiredForOrder)
    {
        if (stockCount <= 0)
        {
            return double.PositiveInfinity;
        }

        if (stockCount <= 5)
        {
            return isRequiredForOrder ? 80.0 : double.PositiveInfinity;
        }

        if (stockCount < 10)
        {
            return 35.0;
        }

        if (stockCount < 20)
        {
            return 15.0;
        }

        if (stockCount < 50)
        {
            return 6.0;
        }

        if (stockCount < 100)
        {
            return 2.0;
        }

        return 0.5;
    }

    // 일반 또는 부가 용도에서 보호해야 하는 극소량 희귀 재고인지 판별한다.
    public static bool isProtectedStock(int stockCount)
    {
        return stockCount <= 5;
    }

    // 혼잡도 열거형을 화면/로그용 한국어 문자열로 변환한다.
    public static string toKoreanLabel(BusyLevel busyLevel)
    {
        return busyLevel switch
        {
            BusyLevel.Relaxed => "여유",
            BusyLevel.Normal => "보통",
            BusyLevel.Busy => "혼잡",
            _ => "보통"
        };
    }
}
