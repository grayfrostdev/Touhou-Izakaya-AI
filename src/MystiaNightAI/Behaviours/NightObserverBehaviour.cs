using System;
using System.IO;
using System.Text;
using BepInEx;
using MystiaNightAI.AI;
using MystiaNightAI.Automation;
using MystiaNightAI.Models;
using MystiaNightAI.Services;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MystiaNightAI.Behaviours;

// 게임 루프에 올라가 단축키(Num1/Num2/Num3) 입력을 처리하고 밤 영업 상태와 AI 상위 5개 행동을 오버레이로 표시한다.
public sealed class NightObserverBehaviour
{
    private const float collectIntervalSec = 0.5f;
    private const float specialPassTriggerSec = 3.0f;
    private const float specialPassDumpCooldownSec = 15.0f;

    private readonly NightAutoPlayController autoPlayController = new();
    private bool isAutoPlayEnabled;
    private bool isOverlayVisible = true;
    private float elapsedSec;
    private float updateErrorLogCooldown;
    private float specialPassElapsedSec;
    private float specialPassCooldown;
    private NightStateSnapshot latestSnapshot = new();
    private DayStateSnapshot latestDaySnapshot = new();
    private string cachedOverlayText = "상태 수집 대기 중...";
    private Vector2 scrollPosition = Vector2.zero;

    // 매 프레임 단축키(Num1: 자동영업 토글, Num2: 오버레이 토글, Num3: 전체 상태 파일 덤프)를 감지하고 주기적으로 상태를 갱신한다.
    public void update()
    {
        try
        {
            if (updateErrorLogCooldown > 0f)
            {
                updateErrorLogCooldown -= Time.unscaledDeltaTime;
            }

            handleHotkeys();

            elapsedSec += Time.unscaledDeltaTime;
            if (elapsedSec >= collectIntervalSec)
            {
                elapsedSec = 0f;
                refreshSnapshot();
            }

            tickSpecialGuestWatchdog(Time.unscaledDeltaTime);

            autoPlayController.tick(latestSnapshot, Time.unscaledDeltaTime, refreshSnapshot);
        }
        catch (Exception ex)
        {
            if (updateErrorLogCooldown <= 0f)
            {
                updateErrorLogCooldown = 3.0f;
                Plugin.log?.LogError($"Update 처리 중 오류 상세:\n{ex}");
            }
        }
    }

    // 컴포넌트가 제거되거나 핫 리로드될 때 자동 영업 이동과 상태를 즉시 정지한다.
    public void dispose()
    {
        autoPlayController.setEnabled(false);
    }

    // 화면 좌상단에 밤 영업 8가지 상태 요약 오버레이를 그린다.
    public void onGui()
    {
        if (!isOverlayVisible)
        {
            return;
        }

        try
        {
            Rect boxRect = new(12f, 12f, 640f, 720f);
            GUI.Box(boxRect, GUIContent.none);

            GUILayout.BeginArea(new Rect(boxRect.x + 8f, boxRect.y + 8f, boxRect.width - 16f, boxRect.height - 16f));
            string autoTitle = isAutoPlayEnabled ? "ON" : "OFF";
            GUILayout.Label($"<b>[MystiaNightAI v0.5.0] Num1:자동영업({autoTitle}) | Num2:창숨김 | Num3:전체덤프 | Num4:핫리로드</b>");
            scrollPosition = GUILayout.BeginScrollView(scrollPosition);
            GUILayout.Label(cachedOverlayText);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
        catch (Exception ex)
        {
            Plugin.log?.LogError($"OnGUI 렌더링 오류: {ex.Message}");
        }
    }

    // 키보드 입력(Numpad 1/2/3)을 확인해 각 기능을 실행한다.
    private void handleHotkeys()
    {
        Keyboard? keyboard = Keyboard.current;
        if (keyboard == null)
        {
            return;
        }

        if (keyboard.numpad1Key != null && keyboard.numpad1Key.wasPressedThisFrame)
        {
            isAutoPlayEnabled = !isAutoPlayEnabled;
            autoPlayController.setEnabled(isAutoPlayEnabled);
            Plugin.log?.LogInfo($"[단축키 Num1] 자동 영업: {(isAutoPlayEnabled ? "ON" : "OFF")}");
            cachedOverlayText = buildCurrentOverlayText();
        }

        if (keyboard.numpad2Key != null && keyboard.numpad2Key.wasPressedThisFrame)
        {
            isOverlayVisible = !isOverlayVisible;
            Plugin.log?.LogInfo($"[단축키 Num2] 상태 오버레이 표시: {isOverlayVisible}");
        }

        if (keyboard.numpad3Key != null && keyboard.numpad3Key.wasPressedThisFrame)
        {
            dumpFullSnapshotToFile();
        }
    }

    // 최신 스냅샷을 수집하고 화면 오버레이 문자열을 갱신한다.
    private void refreshSnapshot()
    {
        latestSnapshot = NightStateCollector.collect();
        if (!latestSnapshot.isInNightScene)
        {
            latestDaySnapshot = DayStateCollector.collect();
        }
        cachedOverlayText = buildCurrentOverlayText();
    }

    // 현재 씬(밤 영업 / 낮 시간 / 기타)에 맞는 오버레이 표시 문자열을 생성한다.
    private string buildCurrentOverlayText()
    {
        if (latestSnapshot.isInNightScene)
        {
            return NightStateFormatter.formatOverlayText(latestSnapshot, isAutoPlayEnabled, autoPlayController.statusText);
        }

        if (latestDaySnapshot.isInDayScene)
        {
            return DayStateFormatter.formatOverlayText(latestDaySnapshot);
        }

        return NightStateFormatter.formatOverlayText(latestSnapshot, isAutoPlayEnabled, autoPlayController.statusText);
    }

    // Num3 입력 시 즉시 전체 상태와 AI 우선순위를 BepInEx\plugins\MystiaNightAI_snapshot.txt에 저장하고 로그에도 기록한다.
    private void dumpFullSnapshotToFile()
    {
        refreshSnapshot();
        string dumpText = (!latestSnapshot.isInNightScene && latestDaySnapshot.isInDayScene)
            ? DayStateFormatter.formatDetailedDump(latestDaySnapshot)
            : NightStateFormatter.formatDetailedDump(latestSnapshot);
        string dumpPath = Path.Combine(Paths.PluginPath, "MystiaNightAI_snapshot.txt");
        File.WriteAllText(dumpPath, dumpText, Encoding.UTF8);

        Plugin.log?.LogInfo($"[단축키 Num3] 전체 상태 스냅샷 저장 완료: {dumpPath}");
        Plugin.log?.LogInfo(dumpText);
    }

    // 희귀 손님이 주문 대기 중임에도 행동 후보에서 일정 시간 연속 누락되면 강제 재계산 및 진단 스냅샷을 자동 덤프한다.
    private void tickSpecialGuestWatchdog(float deltaTime)
    {
        if (specialPassCooldown > 0f)
        {
            specialPassCooldown -= deltaTime;
        }

        if (!latestSnapshot.isInNightScene || !NightDecisionEngine.hasSkippedSpecialGuest)
        {
            specialPassElapsedSec = 0f;
            return;
        }

        specialPassElapsedSec += deltaTime;
        if (specialPassElapsedSec < specialPassTriggerSec || specialPassCooldown > 0f)
        {
            return;
        }

        // 캐시 고착 가능성을 배제하기 위해 의사결정 캐시를 초기화하고 즉시 1회 재계산한다.
        NightStateCollector.forceNextDecisionRefresh();
        refreshSnapshot();

        if (!NightDecisionEngine.hasSkippedSpecialGuest)
        {
            specialPassElapsedSec = 0f;
            return;
        }

        specialPassElapsedSec = 0f;
        specialPassCooldown = specialPassDumpCooldownSec;

        string diagSummary = string.Join(" | ", NightDecisionEngine.skippedSpecialDiagnostics);
        Plugin.log?.LogWarning($"[희귀손님워치독] 패싱 감지 — {diagSummary}");

        try
        {
            string dumpText = $"[희귀손님 패싱 진단] {diagSummary}\n\n" + NightStateFormatter.formatDetailedDump(latestSnapshot);
            string dumpPath = Path.Combine(Paths.PluginPath, "MystiaNightAI_special_pass_snapshot.txt");
            File.WriteAllText(dumpPath, dumpText, Encoding.UTF8);
            Plugin.log?.LogWarning($"[희귀손님워치독] 자동 진단 스냅샷 저장 완료: {dumpPath}");
        }
        catch (Exception ex)
        {
            Plugin.log?.LogError($"[희귀손님워치독] 진단 스냅샷 저장 실패: {ex.Message}");
        }
    }
}
