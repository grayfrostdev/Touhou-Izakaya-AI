using System;
using System.Collections.Generic;

namespace MystiaNightAI.Automation;

// 타일맵 격자 좌표를 Unity 의존성 없이 표현하는 불변 정수 좌표 구조체
public readonly struct GridPoint : IEquatable<GridPoint>
{
    public int x { get; }
    public int y { get; }

    // 격자 X, Y 좌표로 GridPoint를 초기화한다.
    public GridPoint(int x, int y)
    {
        this.x = x;
        this.y = y;
    }

    // 다른 GridPoint와 좌표가 같은지 비교한다.
    public bool Equals(GridPoint other)
    {
        return x == other.x && y == other.y;
    }

    // 임의의 객체와 좌표 동등성을 비교한다.
    public override bool Equals(object? obj)
    {
        return obj is GridPoint other && Equals(other);
    }

    // 해시 집합 및 딕셔너리 키용 해시 코드를 계산한다.
    public override int GetHashCode()
    {
        return HashCode.Combine(x, y);
    }

    // 두 GridPoint가 동일한지 비교한다.
    public static bool operator ==(GridPoint left, GridPoint right)
    {
        return left.Equals(right);
    }

    // 두 GridPoint가 다른지 비교한다.
    public static bool operator !=(GridPoint left, GridPoint right)
    {
        return !left.Equals(right);
    }
}

// 대상 오브젝트 인접 대기 셀까지의 최적 경로 탐색 결과를 담는 모델
public sealed class AdjacentPathResult
{
    public bool found { get; set; }
    public GridPoint standCell { get; set; }
    public GridPoint interactTargetCell { get; set; }
    public List<GridPoint> path { get; set; } = new();
    public List<GridPoint> waypoints { get; set; } = new();
}

// 밤 영업 타일맵 상에서 벽 인접과 불필요한 꺾임을 최소화하며 목표 인접 셀까지 최적 경로를 계산하는 순수 C# A* 길찾기 유틸리티
public static class GridPathfinder
{
    private const float baseStepCost = 1.0f;
    private const float cardinalWallPenalty = 0.40f;
    private const float diagonalWallPenalty = 0.12f;
    private const float turnPenalty = 0.25f;

    private static readonly GridPoint[] cardinalDirections =
    {
        new(0, 1),
        new(0, -1),
        new(-1, 0),
        new(1, 0)
    };

    private static readonly GridPoint[] diagonalDirections =
    {
        new(1, 1),
        new(1, -1),
        new(-1, 1),
        new(-1, -1)
    };

    // 방향 상태를 포함한 A* 탐색 노드 키
    private readonly struct SearchNode : IEquatable<SearchNode>
    {
        public GridPoint cell { get; }
        public int dirIndex { get; }

        public SearchNode(GridPoint cell, int dirIndex)
        {
            this.cell = cell;
            this.dirIndex = dirIndex;
        }

        public bool Equals(SearchNode other)
        {
            return cell == other.cell && dirIndex == other.dirIndex;
        }

        public override bool Equals(object? obj)
        {
            return obj is SearchNode other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(cell, dirIndex);
        }
    }

    // 시작 좌표에서 대상 셀들의 4방향 인접 대기 가능 셀 중 비용이 가장 낮은 최적 경로를 A*로 찾는다.
    public static AdjacentPathResult findNearestAdjacentPath(
        GridPoint start,
        IEnumerable<GridPoint> targetCells,
        HashSet<GridPoint> walkable,
        HashSet<GridPoint> blocked,
        IReadOnlyDictionary<GridPoint, float>? extraPenalties = null,
        GridPoint? initialDirection = null)
    {
        Dictionary<GridPoint, GridPoint> standToTarget = new();
        List<GridPoint> goalList = new();
        foreach (GridPoint target in targetCells)
        {
            foreach (GridPoint dir in cardinalDirections)
            {
                GridPoint candidate = new(target.x + dir.x, target.y + dir.y);
                bool isValidStand = (walkable.Contains(candidate) && !blocked.Contains(candidate)) || candidate == start;
                if (isValidStand && !standToTarget.ContainsKey(candidate))
                {
                    standToTarget[candidate] = target;
                    goalList.Add(candidate);
                }
            }
        }

        if (standToTarget.Count == 0)
        {
            return new AdjacentPathResult { found = false };
        }

        // 이미 유효한 인접 대기 셀 위에 서 있으면 이동 없이 즉시 반환한다.
        if (standToTarget.TryGetValue(start, out GridPoint immediateTarget))
        {
            return new AdjacentPathResult
            {
                found = true,
                standCell = start,
                interactTargetCell = immediateTarget,
                path = new List<GridPoint>(),
                waypoints = new List<GridPoint>()
            };
        }

        int startDirIndex = resolveDirectionIndex(initialDirection);
        SearchNode startNode = new(start, startDirIndex);

        PriorityQueue<SearchNode, float> openQueue = new();
        Dictionary<SearchNode, float> bestCost = new() { [startNode] = 0f };
        Dictionary<SearchNode, SearchNode> parentMap = new();

        openQueue.Enqueue(startNode, computeMinHeuristic(start, goalList));

        while (openQueue.TryDequeue(out SearchNode current, out float dequeuedPriority))
        {
            float currentCost = bestCost[current];
            float expectedPriority = currentCost + computeMinHeuristic(current.cell, goalList);
            if (dequeuedPriority > expectedPriority + 0.0001f)
            {
                continue;
            }

            if (standToTarget.TryGetValue(current.cell, out GridPoint targetCell))
            {
                List<GridPoint> fullPath = reconstructPath(startNode, current, parentMap);
                List<GridPoint> simplified = simplifyCardinalPath(start, fullPath);
                return new AdjacentPathResult
                {
                    found = true,
                    standCell = current.cell,
                    interactTargetCell = targetCell,
                    path = fullPath,
                    waypoints = simplified
                };
            }

            for (int dirIdx = 0; dirIdx < cardinalDirections.Length; dirIdx++)
            {
                GridPoint dir = cardinalDirections[dirIdx];
                GridPoint nextCell = new(current.cell.x + dir.x, current.cell.y + dir.y);

                if (!walkable.Contains(nextCell) || blocked.Contains(nextCell))
                {
                    continue;
                }

                bool isGoalCell = standToTarget.ContainsKey(nextCell);
                float stepCost = baseStepCost;

                // 방향이 바뀌면 꺾임 페널티를 부여해 계단식 지그재그 대신 직선 주행을 유도한다.
                if (current.dirIndex >= 0 && current.dirIndex != dirIdx)
                {
                    stepCost += turnPenalty;
                }

                // 최종 대기 셀은 가구에 인접해야 하므로 중간 이동 셀에만 벽 인접 페널티를 적용한다.
                if (!isGoalCell)
                {
                    stepCost += computeWallProximityPenalty(nextCell, walkable, blocked);
                }

                // 런타임 끼임으로 학습된 임시 장애물 페널티를 반영한다.
                if (extraPenalties != null && extraPenalties.TryGetValue(nextCell, out float extraPenalty))
                {
                    stepCost += extraPenalty;
                }

                float nextCost = currentCost + stepCost;
                SearchNode nextNode = new(nextCell, dirIdx);

                if (bestCost.TryGetValue(nextNode, out float existingCost) && existingCost <= nextCost)
                {
                    continue;
                }

                bestCost[nextNode] = nextCost;
                parentMap[nextNode] = current;
                float priority = nextCost + computeMinHeuristic(nextCell, goalList);
                openQueue.Enqueue(nextNode, priority);
            }
        }

        return new AdjacentPathResult { found = false };
    }

    // 4방향 셀 경로에서 진행 방향이 바뀌는 코너 셀과 최종 목적지 셀만 남겨 웨이포인트를 단순화한다.
    public static List<GridPoint> simplifyCardinalPath(GridPoint start, List<GridPoint> fullPath)
    {
        List<GridPoint> result = new();
        if (fullPath.Count == 0)
        {
            return result;
        }

        if (fullPath.Count == 1)
        {
            result.Add(fullPath[0]);
            return result;
        }

        GridPoint prev = start;
        int prevDx = fullPath[0].x - prev.x;
        int prevDy = fullPath[0].y - prev.y;

        for (int i = 1; i < fullPath.Count; i++)
        {
            GridPoint curr = fullPath[i];
            GridPoint before = fullPath[i - 1];
            int dx = curr.x - before.x;
            int dy = curr.y - before.y;

            if (dx != prevDx || dy != prevDy)
            {
                result.Add(before);
                prevDx = dx;
                prevDy = dy;
            }
        }

        result.Add(fullPath[fullPath.Count - 1]);
        return result;
    }

    // 다음 셀 주변의 4방향·대각선 차단 셀 개수에 따라 벽 인접 페널티를 계산한다.
    private static float computeWallProximityPenalty(
        GridPoint cell,
        HashSet<GridPoint> walkable,
        HashSet<GridPoint> blocked)
    {
        float penalty = 0f;

        for (int i = 0; i < cardinalDirections.Length; i++)
        {
            GridPoint neighbor = new(cell.x + cardinalDirections[i].x, cell.y + cardinalDirections[i].y);
            if (!walkable.Contains(neighbor) || blocked.Contains(neighbor))
            {
                penalty += cardinalWallPenalty;
            }
        }

        for (int i = 0; i < diagonalDirections.Length; i++)
        {
            GridPoint neighbor = new(cell.x + diagonalDirections[i].x, cell.y + diagonalDirections[i].y);
            if (!walkable.Contains(neighbor) || blocked.Contains(neighbor))
            {
                penalty += diagonalWallPenalty;
            }
        }

        return penalty;
    }

    // 다중 목표 후보 중 가장 가까운 맨해튼 거리를 A* admissible 휴리스틱으로 계산한다.
    private static float computeMinHeuristic(GridPoint cell, List<GridPoint> goals)
    {
        int minDist = int.MaxValue;
        for (int i = 0; i < goals.Count; i++)
        {
            GridPoint g = goals[i];
            int dist = Math.Abs(cell.x - g.x) + Math.Abs(cell.y - g.y);
            if (dist < minDist)
            {
                minDist = dist;
            }
        }

        return minDist * baseStepCost;
    }

    // 초기 진행 방향 벡터를 4방향 인덱스로 변환한다. 일치하지 않으면 -1을 반환한다.
    private static int resolveDirectionIndex(GridPoint? dir)
    {
        if (!dir.HasValue)
        {
            return -1;
        }

        GridPoint d = dir.Value;
        for (int i = 0; i < cardinalDirections.Length; i++)
        {
            if (cardinalDirections[i] == d)
            {
                return i;
            }
        }

        return -1;
    }

    // A* 부모 맵을 역추적해 시작 셀 다음 칸부터 목적지 대기 셀까지의 경로를 복원한다.
    private static List<GridPoint> reconstructPath(
        SearchNode startNode,
        SearchNode goalNode,
        Dictionary<SearchNode, SearchNode> parentMap)
    {
        List<GridPoint> reversed = new();
        SearchNode cursor = goalNode;
        while (!cursor.Equals(startNode))
        {
            reversed.Add(cursor.cell);
            cursor = parentMap[cursor];
        }

        reversed.Reverse();
        return reversed;
    }
}
