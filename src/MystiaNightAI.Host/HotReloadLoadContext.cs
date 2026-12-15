using System.Reflection;
using System.Runtime.Loader;

namespace MystiaNightAI.Host;

// Core DLL을 메모리에서 수집 가능(collectible)하게 로드하고, 게임·BepInEx 어셈블리는 기본 컨텍스트로 위임하는 ALC
internal sealed class HotReloadLoadContext : AssemblyLoadContext
{
    public HotReloadLoadContext(string name) : base(name, isCollectible: true)
    {
    }

    // 모든 외부 참조(Assembly-CSharp, UnityEngine, BepInEx, 0Harmony 등)는 AssemblyLoadContext.Default에서 해석한다.
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        return null;
    }
}
