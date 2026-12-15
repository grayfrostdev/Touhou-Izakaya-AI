using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace MystiaNightAI.Host;

// 게임 실행 중 1회만 고정 로드되어 Core DLL의 핫 리로드를 중계하는 BepInEx 6 Host 플러그인
[BepInPlugin("com.touhouizakaya.nightai", "MystiaNightAI", "0.5.0")]
public sealed class HostPlugin : BasePlugin
{
    internal static ManualLogSource? log;

    // 고정 MonoBehaviour를 등록해 Core 어셈블리의 로드·실행·핫 리로드를 위임한다.
    public override void Load()
    {
        log = Log;
        AddComponent<HotReloadHostBehaviour>();
        log.LogInfo("MystiaNightAI.Host v0.5.0 로드 완료 (Num4: Core 핫 리로드)");
    }
}
