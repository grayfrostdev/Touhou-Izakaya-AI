using System;
using System.Collections.Generic;
using MystiaNightAI.Models;

namespace MystiaNightAI.AI;

// 같은 종류(CookerType)의 조리 기구가 2대 이상일 때만 특수 손님용과 일반·피버용으로 역할을 분리한다.
public static class CookerRoleAllocator
{
    private static readonly HashSet<string> specialSeriesNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Suspicious",
        "Tsukimi",
        "StarMagicPot",
        "PureHellFryer",
        "SamadhiFire",
        "PeerlessWindGod",
        "ByakurenCuttingBoard",
        "Trinity"
    };

    // 주방의 모든 조리 기구를 종류별로 검사해 Shared / SpecialOnly / NormalAndFever 역할을 배정한다.
    public static void assignRoles(List<CookerSnapshot> cookers)
    {
        Dictionary<string, List<CookerSnapshot>> byType = new(StringComparer.OrdinalIgnoreCase);

        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk || string.IsNullOrWhiteSpace(cooker.cookerTypeName))
            {
                cooker.assignedRole = CookerRole.Shared;
                continue;
            }

            if (!byType.TryGetValue(cooker.cookerTypeName, out List<CookerSnapshot>? group))
            {
                group = new List<CookerSnapshot>();
                byType[cooker.cookerTypeName] = group;
            }

            group.Add(cooker);
        }

        foreach (List<CookerSnapshot> group in byType.Values)
        {
            // 같은 종류의 기구가 1대뿐이면 특수·일반 공용으로 사용한다.
            if (group.Count <= 1)
            {
                foreach (CookerSnapshot single in group)
                {
                    single.assignedRole = CookerRole.Shared;
                }
                continue;
            }

            int specialCount = 0;
            int normalCount = 0;

            foreach (CookerSnapshot cooker in group)
            {
                if (isSpecialSeriesCooker(cooker))
                {
                    cooker.assignedRole = CookerRole.SpecialOnly;
                    specialCount++;
                }
                else
                {
                    cooker.assignedRole = CookerRole.NormalAndFever;
                    normalCount++;
                }
            }

            // 2대 이상인데 모두 한쪽 역할로만 몰려 있다면, 빠른 기구를 일반·피버용으로 두고 1대를 특수 전용으로 분리한다.
            if (specialCount == 0 || normalCount == 0)
            {
                group.Sort((a, b) =>
                {
                    int speedCmp = a.cookTimeMultiplier.CompareTo(b.cookTimeMultiplier);
                    return speedCmp != 0 ? speedCmp : a.gridIndex.CompareTo(b.gridIndex);
                });

                for (int i = 0; i < group.Count; i++)
                {
                    group[i].assignedRole = i == group.Count - 1
                        ? CookerRole.SpecialOnly
                        : CookerRole.NormalAndFever;
                }
            }
        }
    }

    // 요청 유형(특수 손님 vs 일반·피버)과 역할 규칙에 맞는 유휴(Idle) 조리 기구를 찾아 반환한다.
    // 특수 손님은 SpecialOnly → Shared → (모두 바쁠 때) NormalAndFever 순으로 빈 기구를 활용해 병렬 조리를 허용한다.
    // 일반 손님은 allowSpecialCookerForNormal이 true일 때(주문 4개 이상 밀림) SpecialOnly 기구도 보조로 사용한다.
    public static CookerSnapshot? findIdleCooker(
        List<CookerSnapshot> cookers,
        string cookerTypeName,
        bool forSpecialGuest,
        bool forFeverBoost,
        bool allowSpecialCookerForNormal = false)
    {
        CookerSnapshot? preferred = null;
        CookerSnapshot? sharedFallback = null;
        CookerSnapshot? normalFallbackForSpecial = null;
        CookerSnapshot? specialFallbackForNormal = null;

        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                !string.Equals(cooker.cookerTypeName, cookerTypeName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (forSpecialGuest)
            {
                if (cooker.assignedRole == CookerRole.SpecialOnly)
                {
                    preferred = pickBetterCooker(preferred, cooker);
                }
                else if (cooker.assignedRole == CookerRole.Shared)
                {
                    sharedFallback = pickBetterCooker(sharedFallback, cooker);
                }
                else if (cooker.assignedRole == CookerRole.NormalAndFever)
                {
                    normalFallbackForSpecial = pickBetterCooker(normalFallbackForSpecial, cooker);
                }
            }
            else
            {
                if (cooker.assignedRole == CookerRole.NormalAndFever)
                {
                    preferred = pickBetterCooker(preferred, cooker);
                }
                else if (cooker.assignedRole == CookerRole.Shared && !forFeverBoost)
                {
                    sharedFallback = pickBetterCooker(sharedFallback, cooker);
                }
                else if (cooker.assignedRole == CookerRole.Shared && forFeverBoost)
                {
                    sharedFallback = pickBetterCooker(sharedFallback, cooker);
                }
                else if (cooker.assignedRole == CookerRole.SpecialOnly && allowSpecialCookerForNormal && !forFeverBoost)
                {
                    specialFallbackForNormal = pickBetterCooker(specialFallbackForNormal, cooker);
                }
            }
        }

        return forSpecialGuest
            ? (preferred ?? sharedFallback ?? normalFallbackForSpecial)
            : (preferred ?? sharedFallback ?? specialFallbackForNormal);
    }

    // 특정 유휴 기구가 요청 유형(특수/일반 및 주문 밀림 시 특수 기구 허용)에 사용 가능한지 판별한다.
    public static bool canUseCookerForGuest(
        CookerSnapshot cooker,
        string cookerTypeName,
        bool forSpecialGuest,
        bool allowSpecialCookerForNormal = false)
    {
        if (cooker.isEmptyDesk ||
            !string.Equals(cooker.cookerTypeName, cookerTypeName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(cooker.phaseName, "Idle", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (forSpecialGuest)
        {
            return true;
        }

        return cooker.assignedRole == CookerRole.NormalAndFever ||
               cooker.assignedRole == CookerRole.Shared ||
               (allowSpecialCookerForNormal && cooker.assignedRole == CookerRole.SpecialOnly);
    }

    // 해당 조리 기구 종류가 주방에서 특수 손님 또는 일반·피버 용도로 사용 가능한지 확인한다.
    public static bool hasUsableCookerType(
        List<CookerSnapshot> cookers,
        string cookerTypeName,
        bool forSpecialGuest)
    {
        foreach (CookerSnapshot cooker in cookers)
        {
            if (cooker.isEmptyDesk ||
                !string.Equals(cooker.cookerTypeName, cookerTypeName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (cooker.assignedRole == CookerRole.Shared)
            {
                return true;
            }

            if (forSpecialGuest && cooker.assignedRole == CookerRole.SpecialOnly)
            {
                return true;
            }

            if (!forSpecialGuest && cooker.assignedRole == CookerRole.NormalAndFever)
            {
                return true;
            }
        }

        return false;
    }

    // 기구의 특수 스킬 보유 여부 또는 시리즈명으로 특수 손님용 기구인지 판별한다.
    private static bool isSpecialSeriesCooker(CookerSnapshot cooker)
    {
        return cooker.canTriggerSpecialSkill || specialSeriesNames.Contains(cooker.cookerSeriesName);
    }

    // 동일 역할 후보 중 조리 시간 배율이 가장 빠른 기구를 우선 선택한다.
    private static CookerSnapshot pickBetterCooker(CookerSnapshot? current, CookerSnapshot candidate)
    {
        if (current == null)
        {
            return candidate;
        }

        int speedCmp = candidate.cookTimeMultiplier.CompareTo(current.cookTimeMultiplier);
        if (speedCmp < 0)
        {
            return candidate;
        }

        if (speedCmp == 0 && candidate.gridIndex < current.gridIndex)
        {
            return candidate;
        }

        return current;
    }
}
