# MystiaNightAI

**동방 야작식당 (Touhou Mystia's Izakaya)** 용 BepInEx 6 (Unity IL2CPP) 기반 실시간 상태 관측 오버레이 및 밤 영업 자동화 AI 플러그인입니다.

현재 버전: **v0.5.0** ([패치노트 보기](docs/patchnote.md))

---

## 주요 기능

### 1. 밤 영업 자동화 (Auto-Play)
- **그리드 길찾기 및 이동 제어**: BFS 기반 경로 탐색, 끼임 우회, 타일맵 포커스 이동 자동화
- **QTE 자동 퍼펙트 입력**: 신식(`QTEPannel`)·구식(`WorkSceneLegacyQTEPannel`) 조리 QTE 자동 처리
- **패널 자동 조작**: 조리 선택(레시피·추가 재료·출력 확정), 음료 보관함, 서빙(직접 서빙 및 원거리 던지기 버프), 쓰레기통 패널 자동 제어

### 2. 3단계 의사결정 AI 엔진
- **우선순위 판단**: 희귀 손님(퀘스트 → 스펠카드 → 유대) 및 일반 손님 인내심·남은 영업시간 종합 평가
- **희귀 손님 공략표 엔진**: `config/special_guest_guides.json` 기반 희귀 손님 12명(요괴 짐승길·인간마을·신사) 고정 공략표 우선 매칭 및 동적 레시피 폴백
- **기구·예약 관리**: 다중 조리기구 역할 분리 및 병렬 조리, 기구 → 좌석 → 트레이 예약 소유권 관리
- **고용 동료 연동 범위**: 고용 동료는 **음료 서빙**에 대해서만 상호작용(중복 작업 방지)하며, 동료의 **음식 조리·음식 서빙** 기능과는 함께 사용/검증한 적이 없습니다.
- **피버 및 정리 규칙**: 피버 점화·유지용 초간단 요리(`미역 된장국`) 제작·폐기, 조리 실패물(`암흑물질`) 최우선 폐기, 12시 마감 후 마무리 서빙

### 3. 실시간 오버레이 & 낮 시간 체크리스트
- **밤 영업 오버레이**: 손님·주문·스펠카드/버프·노래/피버·부족/희귀 재료·AI 상위 행동 후보 실시간 표시
- **낮 시간 체크리스트**: 완료/시작 가능 퀘스트, 채집 대행 미진행 NPC, 지역별 미방문 상점, 5레벨 미만 NPC, 진행 중 퀘스트 요약 표시

### 4. 인게임 핫 리로드
- `MystiaNightAI.Host` 고정 플러그인이 `AssemblyLoadContext`로 `MystiaNightAI.dll`(Core)을 메모리 로드/해제
- 게임 재시작 없이 빌드 후 인게임 `Num4` 키로 최신 Core 즉시 반영

---

## 인게임 단축키 (Numpad)

| 단축키 | 기능 |
| :---: | :--- |
| `Num1` | 밤 영업 자동화 ON / OFF 토글 |
| `Num2` | 화면 좌상단 상태 오버레이 표시 / 숨김 토글 |
| `Num3` | 현재 씬(밤/낮) 전체 상태 스냅샷 덤프 (`BepInEx\plugins\MystiaNightAI_snapshot.txt`) |
| `Num4` | Core DLL(`MystiaNightAI.dll`) 인게임 핫 리로드 |

---

## 요구 환경 및 빌드 준비

### 필수 요구 사항
- **동방 야작식당 (Touhou Mystia's Izakaya)**
- **BepInEx 6 (Unity IL2CPP, win-x64)**
- **.NET 6.0 SDK** (플러그인 빌드용) / **.NET 8.0 SDK** (`tools/AssemblyInspector` 사용 시)

### 참조 DLL 배치 (`.refs/`)
저작권 및 용량 문제로 게임·BepInEx 바이너리는 저장소에 포함되어 있지 않습니다. 빌드 전 게임 설치 폴더의 BepInEx 파일들을 아래와 같이 프로젝트 루트 `.refs/`에 복사해야 합니다.

- `.refs/core/` ← `<게임 폴더>\BepInEx\core\` (`BepInEx.Core.dll`, `BepInEx.Unity.IL2CPP.dll`, `0Harmony.dll`, `Il2CppInterop.*.dll` 등)
- `.refs/interop/` ← `<게임 폴더>\BepInEx\interop\` (`Assembly-CSharp.dll`, `UnityEngine.*.dll`, `Il2Cppmscorlib.dll` 등)

---

## 빌드 및 배포

제공된 PowerShell 스크립트(`scripts/hotreload.ps1`)로 빌드와 게임 폴더 배포를 한 번에 수행할 수 있습니다.

### 1. 최초 설치 (Host + Core 함께 배포)
```powershell
.\scripts\hotreload.ps1 -IncludeHost -GameRoot "D:\SteamLibrary\steamapps\common\Touhou Mystia Izakaya"
```
- `BepInEx\plugins\MystiaNightAI.Host.dll`과 `BepInEx\hotreload\MystiaNightAI\MystiaNightAI.dll`이 배포됩니다.
- Host 반영을 위해 최초 1회 게임 실행(또는 재시작)이 필요합니다.

### 2. 개발 중 핫 리로드 (Core만 재빌드·배포)
```powershell
.\scripts\hotreload.ps1 -GameRoot "D:\SteamLibrary\steamapps\common\Touhou Mystia Izakaya"
```
- 배포 완료 후 인게임에서 **`Num4`** 를 누르면 게임 재시작 없이 최신 빌드가 즉시 적용됩니다.

---

## 프로젝트 구조

```text
.
├── config/
│   └── special_guest_guides.json   # 희귀 손님 12명 고정 공략표
├── docs/
│   ├── patchnote.md                # 버전별 변경 이력
│   ├── game-analysis.md            # 게임 내부 클래스·구조 분석 문서
│   └── official-names.md           # 게임 공식 명칭 정리
├── scripts/
│   └── hotreload.ps1               # Core/Host 빌드 및 게임 폴더 자동 배포 스크립트
├── src/
│   ├── MystiaNightAI.Host/         # BepInEx 6 고정 Host 플러그인 (핫 리로드 중계)
│   └── MystiaNightAI/              # 실제 로직을 담당하는 핫 리로드 대상 Core
│       ├── AI/                     # 의사결정 엔진, 기구 할당, 레시피/음료 최적화, 공략표
│       ├── Automation/             # 길찾기, 이동 제어, QTE, 패널 조작, 자동 영업 루프
│       ├── Behaviours/             # 단축키 입력, 오버레이 렌더링, 희귀손님 워치독
│       ├── Models/                 # 밤/낮 상태 스냅샷 및 AI 모델 정의
│       └── Services/               # 게임 상태 수집기, 포매터, 세션 캐시, Harmony 추적기
└── tools/
    └── AssemblyInspector/          # 게임 Interop 어셈블리 리플렉션 분석용 콘솔 도구
```

---

## 참고 문서
- [패치노트 (docs/patchnote.md)](docs/patchnote.md)
- [게임 내부 구조 분석 (docs/game-analysis.md)](docs/game-analysis.md)
- [공식 명칭 목록 (docs/official-names.md)](docs/official-names.md)
