using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MystiaNightAI.Host;

// Il2CppInterop에 1회만 등록되는 고정 MonoBehaviour로, Num4 핫 리로드와 Core 프레임 위임을 담당한다.
public sealed class HotReloadHostBehaviour : MonoBehaviour
{
    private const string coreTypeName = "MystiaNightAI.Plugin";
    private const string coreFileName = "MystiaNightAI.dll";
    private const string corePdbFileName = "MystiaNightAI.pdb";

    private HotReloadLoadContext? loadContext;
    private Action? updateAction;
    private Action? onGuiAction;
    private Action? shutdownAction;

    private bool hasInitialized;
    private int reloadCount;
    private string? lastErrorMessage;
    private float updateErrorLogCooldown;

    // Il2CppInterop 컴포넌트 인스턴스화에 필요한 네이티브 포인터 생성자
    public HotReloadHostBehaviour(IntPtr ptr) : base(ptr)
    {
    }

    // Core DLL이 위치하는 핫 리로드 전용 디렉터리(BepInEx\hotreload\MystiaNightAI) 경로를 반환한다.
    private static string getCoreDirectory()
    {
        return Path.Combine(Paths.BepInExRootPath, "hotreload", "MystiaNightAI");
    }

    // 매 프레임 Num4 핫 리로드 입력을 감지하고, 현재 로드된 Core의 update()를 호출한다.
    private void Update()
    {
        if (updateErrorLogCooldown > 0f)
        {
            updateErrorLogCooldown -= Time.unscaledDeltaTime;
        }

        if (!hasInitialized)
        {
            hasInitialized = true;
            reloadCore();
        }

        Keyboard? keyboard = Keyboard.current;
        if (keyboard?.numpad4Key != null && keyboard.numpad4Key.wasPressedThisFrame)
        {
            reloadCore();
            return;
        }

        if (updateAction == null)
        {
            return;
        }

        try
        {
            updateAction();
        }
        catch (Exception ex)
        {
            if (updateErrorLogCooldown <= 0f)
            {
                updateErrorLogCooldown = 3.0f;
                HostPlugin.log?.LogError($"[핫리로드] Core update 예외:\n{ex}");
            }
        }
    }

    // 현재 로드된 Core의 onGui()를 호출하거나, 로드 실패 시 오류 오버레이를 표시한다.
    private void OnGUI()
    {
        if (onGuiAction != null)
        {
            try
            {
                onGuiAction();
            }
            catch (Exception ex)
            {
                HostPlugin.log?.LogError($"[핫리로드] Core onGui 예외: {ex.Message}");
            }

            return;
        }

        if (!string.IsNullOrEmpty(lastErrorMessage))
        {
            Rect boxRect = new(12f, 12f, 680f, 220f);
            GUI.Box(boxRect, GUIContent.none);
            GUILayout.BeginArea(new Rect(boxRect.x + 8f, boxRect.y + 8f, boxRect.width - 16f, boxRect.height - 16f));
            GUILayout.Label("<b>[MystiaNightAI.Host] Core 로드 실패 — 수정 후 Num4로 재시도</b>");
            GUILayout.Label(lastErrorMessage);
            GUILayout.EndArea();
        }
    }

    // 게임 종료 또는 컴포넌트 파괴 시 Core를 안전하게 언로드한다.
    private void OnDestroy()
    {
        unloadCore();
    }

    // 기존 Core를 언로드하고 디스크의 최신 Core DLL을 메모리 스트림으로 다시 로드한다.
    private void reloadCore()
    {
        unloadCore();

        string coreDir = getCoreDirectory();
        string dllPath = Path.Combine(coreDir, coreFileName);
        string pdbPath = Path.Combine(coreDir, corePdbFileName);

        if (!File.Exists(dllPath))
        {
            lastErrorMessage = $"Core DLL을 찾을 수 없습니다: {dllPath}";
            HostPlugin.log?.LogError($"[핫리로드] {lastErrorMessage}");
            return;
        }

        try
        {
            byte[] dllBytes = readAllBytesWithRetry(dllPath);
            byte[]? pdbBytes = File.Exists(pdbPath) ? readAllBytesWithRetry(pdbPath) : null;
            DateTime writeTime = File.GetLastWriteTime(dllPath);

            loadCoreFromBytes(dllBytes, pdbBytes, out loadContext, out updateAction, out onGuiAction, out shutdownAction);

            reloadCount++;
            lastErrorMessage = null;
            HostPlugin.log?.LogInfo($"[핫리로드] Core 로드 완료 (#{reloadCount}, 시각={writeTime:HH:mm:ss}, 경로={dllPath})");
        }
        catch (Exception ex)
        {
            unloadCore();
            lastErrorMessage = ex.Message;
            HostPlugin.log?.LogError($"[핫리로드] Core 로드 실패:\n{ex}");
        }
    }

    // Assembly·Type·MethodInfo 로컬 참조가 호출자 스택에 남아 언로드를 방해하지 않도록 별도 비인라인 메서드로 분리한다.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void loadCoreFromBytes(
        byte[] dllBytes,
        byte[]? pdbBytes,
        out HotReloadLoadContext context,
        out Action boundUpdate,
        out Action boundOnGui,
        out Action boundShutdown)
    {
        context = new HotReloadLoadContext($"MystiaNightAI.Core.{DateTime.UtcNow.Ticks}");

        Assembly coreAssembly;
        using (MemoryStream dllStream = new(dllBytes))
        {
            if (pdbBytes != null)
            {
                using MemoryStream pdbStream = new(pdbBytes);
                coreAssembly = context.LoadFromStream(dllStream, pdbStream);
            }
            else
            {
                coreAssembly = context.LoadFromStream(dllStream);
            }
        }

        Type? entryType = coreAssembly.GetType(coreTypeName, throwOnError: false);
        if (entryType == null)
        {
            throw new InvalidOperationException($"진입 타입을 찾지 못했습니다: {coreTypeName}");
        }

        MethodInfo initMethod = getRequiredStaticMethod(entryType, "initialize");
        MethodInfo updateMethod = getRequiredStaticMethod(entryType, "update");
        MethodInfo onGuiMethod = getRequiredStaticMethod(entryType, "onGui");
        MethodInfo shutdownMethod = getRequiredStaticMethod(entryType, "shutdown");

        Action<ManualLogSource> boundInit = initMethod.CreateDelegate<Action<ManualLogSource>>();
        boundUpdate = updateMethod.CreateDelegate<Action>();
        boundOnGui = onGuiMethod.CreateDelegate<Action>();
        boundShutdown = shutdownMethod.CreateDelegate<Action>();

        if (HostPlugin.log != null)
        {
            boundInit(HostPlugin.log);
        }
    }

    // Core 진입 타입에서 필수 public static 메서드를 조회한다.
    private static MethodInfo getRequiredStaticMethod(Type type, string methodName)
    {
        MethodInfo? method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        if (method == null)
        {
            throw new MissingMethodException(type.FullName, methodName);
        }

        return method;
    }

    // 현재 로드된 Core의 shutdown을 호출하고 델리게이트 참조와 ALC를 정리한다.
    private void unloadCore()
    {
        try
        {
            shutdownAction?.Invoke();
        }
        catch (Exception ex)
        {
            HostPlugin.log?.LogWarning($"[핫리로드] Core shutdown 오류: {ex.Message}");
        }

        updateAction = null;
        onGuiAction = null;
        shutdownAction = null;

        if (loadContext != null)
        {
            try
            {
                loadContext.Unload();
            }
            catch (Exception ex)
            {
                HostPlugin.log?.LogWarning($"[핫리로드] ALC Unload 오류: {ex.Message}");
            }

            loadContext = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    // 빌드 복사 직후 순간 파일 잠금을 피하기 위해 짧게 재시도하며 바이트를 읽는다.
    private static byte[] readAllBytesWithRetry(string path)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (IOException) when (attempt < maxAttempts)
            {
                Thread.Sleep(50);
            }
        }

        return File.ReadAllBytes(path);
    }
}
