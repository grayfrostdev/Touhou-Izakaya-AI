using BepInEx.Logging;
using MystiaNightAI.Behaviours;
using MystiaNightAI.Services;

namespace MystiaNightAI;

// 핫 리로드 Host에서 동적으로 로드·해제되는 MystiaNightAI 코어 진입점
public static class Plugin
{
    internal static ManualLogSource? log;
    private static NightObserverBehaviour? observer;

    // Host가 Core 어셈블리를 로드한 직후 호출되며, 패치 등록 및 상태 관측 컨트롤러를 초기화한다.
    public static void initialize(ManualLogSource logSource)
    {
        log = logSource;
        SpecialGuestServeLogger.installPatches();
        DayShopVisitTracker.installPatches();
        observer = new NightObserverBehaviour();
        log.LogInfo("MystiaNightAI Core v0.5.0 로드 완료 (Num1:자동영업 토글 / Num2:오버레이 토글 / Num3:전체 상태 덤프 / Num4:핫 리로드)");
    }

    // Host의 MonoBehaviour.Update에서 매 프레임 위임 호출된다.
    public static void update()
    {
        observer?.update();
    }

    // Host의 MonoBehaviour.OnGUI에서 매 프레임 위임 호출된다.
    public static void onGui()
    {
        observer?.onGui();
    }

    // 핫 리로드 직전 또는 게임 종료 시 이동·자동영업 정지 및 Harmony 패치 해제를 수행한다.
    public static void shutdown()
    {
        observer?.dispose();
        observer = null;
        SpecialGuestServeLogger.uninstallPatches();
        DayShopVisitTracker.uninstallPatches();
        log = null;
    }
}
