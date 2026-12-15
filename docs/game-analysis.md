# 동방야작식당 게임 코드 1차 분석 문서

## 1. 런타임 및 빌드 정보
`LogOutput.log` 및 `ErrorLog.log` 기준으로 확인된 실행 환경은 다음과 같다.
- **Unity 버전**: `2021.3.28f1`
- **BepInEx 버전**: `BepInEx 6.0.0-be.793` (commit `dbc82f05b8ea34833de5b6a723eb60dd8398e0b1`)
- **.NET 런타임**: `.NET 6.0.7` (Windows 64-bit)
- **IL2CPP 메타데이터 버전**: `29` (`Cpp2IL` + `Il2CppInteropGen` 정상 완료, 치명적 오류 없음)
- **주요 게임 어셈블리**: `.refs\interop\Assembly-CSharp.dll` (총 유효 타입 `2,536`개)

---

## 2. `Assembly-CSharp.dll` 네임스페이스 분포 (밤 영업 중심)
- `NightScene` (15), `NightScene.GuestManagementUtility` (47), `NightScene.CookingUtility` (5), `NightScene.Tiles` (9), `NightScene.Input` (4), `NightScene.PartnerUtility` (4), `NightScene.EventUtility` (65)
- `NightScene.UI` (13), `NightScene.UI.HUDUtility` (26), `NightScene.UI.CookingUtility` (13), `NightScene.UI.GuestManagementUtility` (11), `NightScene.UI.EventUtility` (7)
- `Night.UI.HUD.Ordering` (6), `Night.UI.HUD` (5), `Night.CookSystem` (1)
- `GameData.RunTime.NightSceneUtility` (3), `GameData.Core.Collections.NightSceneUtility` (55)
- `Common.UI.QTEUtility` (20)

---

## 3. 밤 영업 핵심 클래스 상세 (1차 `inspect` 결과)

### 3.1 씬·영업 총괄
- **`NightScene.SceneManager`** (`MonoSingleton<NightScene.SceneManager>`)
  - 주요 프로퍼티: `NIGHT_WHOLE_TIME`, `PlayerCharacter` (`WorkScenePlayerInputGenerator`), `MustOpenTileType`, `MustOpenCookerType`, `MustOpenGuestDeskCode`, `isCharacterStuned`
  - 주요 메서드: `InitializeAsGeneralWorkScene`, `ToResult`
- **`NightScene.NightSceneDirector`** (`MonoSingleton<NightScene.NightSceneDirector>`)
  - 주요 프로퍼티: `IsNormalNightOrRogueLike`, `IsInTutorial`, `ChallengeMode`, `DifficultyMode`
- **`NightScene.UI.UIManager`** (`MonoSingleton<NightScene.UI.UIManager>`)
  - 주요 프로퍼티: `clockController`, `passionController`, `comboController`, `m_OrderController`, `SustainedPannel`, `IncomeController`

### 3.2 손님 및 주문 관리
- **`NightScene.GuestManagementUtility.GuestsManager`** (`MonoSingleton<GuestsManager>`)
  - 좌석·손님 조회: `AllGuestsControllersInDesk` (`Dictionary<int, GuestGroupController>`), `AllGuestInDeskCode`, `AllGuestInDeskController`, `AllPresentedGuestGroupController`, `TrueAvailableDesks`, `CurrentOccupiedDeskNum`, `MaxDeskNum`, `isIzakayaClosing`
  - 주요 이벤트/콜백: `OnGuestSpawn`, `onOrderAdd`, `onOrderRemove`, `OnBussinessTimeEnd`, `OnIzakayaClosed`
  - 주요 메서드: `GetInDeskGuest(int deskCode)`, `CheckGuestIsInDesk(int deskCode)`, `CheckCanPlayerRepelGuest(int deskCode)`
- **`NightScene.GuestManagementUtility.GuestGroupController`**
  - 상태 프로퍼티: `_DeskCode_k__BackingField`, `IsOrdering`, `haveLeft`, `queued`, `mood`, `_CurrentPatient_k__BackingField`, `_MaxPatient_k__BackingField`, `_ControllType_k__BackingField` (`GuestType`)
  - 예산/태그: `_BaseFundCarry_k__BackingField`, `_MaxFundCarry_k__BackingField`, `_ExtraFundByBuff_k__BackingField`, `EvaluateLikeFoodTags`, `EvaluateHateFoodTags`
  - 주요 메서드: `PeekOrders()` (최상단 `OrderBase` 조회), `GetAllGuests()`, `Evaluate()`, `GetPayment(...)`
- **`GuestsManager+OrderBase` / `NormalOrder` / `SpecialOrder`**
  - `OrderBase`: `Type` (`OrderType`), `DeskCode`, `IsFullfilled`, `ServFood`, `ServBeverage`, `FreeOrder`, `Price`
  - `NormalOrder`: `Guest` (`GuestBase`), `RequestFood` (`Sellable`), `RequestBeverage` (`Sellable`)
  - `SpecialOrder`: `SpecialGuests` (`SpecialGuest`), `RequestFoodTag` (`int`), `RequestBeverageTag` (`int`)

### 3.3 조리·보관함·트레이
- **`GameData.RunTime.NightSceneUtility.IzakayaConfigure`** (`Singleton<IzakayaConfigure>`)
  - 당일 편성: `IzakayaData`, `CookerConfigure`, `DailyRecipes` (`List<Recipe>`), `DailyBeverages` (`List<Sellable>`), `StoredFoods`, `BatchedStoredFoods`
- **`GameData.RunTime.NightSceneUtility.IzakayaTray`** (`Singleton<IzakayaTray>`)
  - 보유 음식/음료: `Tray` (`FixedList<Sellable>`), `IsTrayEmpty`, `IsTrayFull`, `TrayMaxNum`
  - 주요 메서드: `Receive(Sellable)`, `Deliver(Sellable)`, `Swap(Sellable, Sellable)`
- **`NightScene.CookingUtility.CookSystemManager`** (`MonoSingleton<CookSystemManager>`)
  - 조리 기구 맵: `AllCookers` (`Dictionary<Vector3Int, CookController>`), `AllCookerControllers`, `IsCookingSelectionPanelOpen`
  - 상호작용 진입: `CallCooker(Vector3Int)`, `CallStorage(SellableType)`, `CallTrash()`, `CouldCookerOpen(Vector3Int)`
- **`NightScene.CookingUtility.CookController`**
  - 상태 프로퍼티: `GridPosition`, `GridIndex`, `Cooker`, `Phase` (`CookPhase`), `CookingProgress`, `ChosenRecipe`, `Result`, `LastResult`, `IsEmptyDesk`, `CouldCookerOpen`
  - 주요 메서드: `SetCook(Sellable, Recipe, bool)`, `StartCookCountDown(float qteScore, bool allowInterrupt)`, `FinishCooking()`, `Extract(...)`

### 3.4 플레이어 이동·맵·UI 패널·QTE
- **`NightScene.Tiles.TileManager`** (`MonoSingleton<TileManager>`)
  - 맵 좌표: `LayoutGrid`, `CookerDesks`, `FoodStorage`, `BeverageStorage`, `GuestTables` (`Dictionary<int, GuestTableData>` — `tablePosition`, `seatPositions`, `tableDisplayer`), `AllAvailableAreas`
  - 유틸리티: `GetCustomerDesk(int deskCode, ref Vector3Int position)`, `GetGuestSeats(Vector3Int deskCord)`, `GetCollider(...)`
- **`NightScene.EventUtility.EventManager`** (`MonoSingleton<EventManager>`)
  - 영업·콤보·노래(열정/피버): `RealTimeCountDown`, `CurrentCombo`, `passion`, `CurrentMusicLevel`, `IsPlayerFever`, `IsPlayerFeverCheck`, `ShouldEvaluateUnderSparrowTune`, `ShouldEvaluateUnderSparrowTuneCheck`, `IsFreeCook`, `ShouldGuestPatientFreeze`, `ShouldPlayerThrowDeliver`
  - 스펠카드·버프/디버프: `registeredTimedBuff` (`Dictionary<BuffType, Dictionary<Guid, ScheduledFunction>>` — `ScheduledFunction.RemainTime`으로 남은 초 조회), `registeredCountedBuff` (`Dictionary<BuffType, CountedBuffData>` — `count`로 남은 횟수 조회), `m_SpellDeclareInstance`, `spellExecutionQueue`
  - 다국어 조회: `DataBaseLanguage.RefBuffLang(BuffType)`
- **`NightScene.UI.EventUtility.BuffModule` / `BuffElement`**
  - UI 상시/표시 버프 보완: `UIManager.Instance.buffModule.registeredBuffElement` (`List<ValueTuple<Guid, BuffElement>>` — `title`, `description`)
- **`NightScene.Input.WorkScenePlayerInputGenerator`**
  - 플레이어 상태: `GridPosition`, `faceDirection`, `focusedTileCoordinate`, `IsStuned`, `ProhibitMovement`, `isReversed`, `isCrazy`
  - 입력 메서드: `ReadInput(...)`, `Interact(...)`, `CancelInput(...)`
- **`NightScene.UI.CookingUtility.WorkSceneCookingSelectionPannel`**
  - `CookerParent`, `m_RecipeInstances`, `m_OutputInstances`, `selectedIngredients`, `OnOutputSelected(...)`
- **`NightScene.UI.GuestManagementUtility.WorkSceneServePannel`**
  - `operatingOrder`, `currentGuestController`, `willServeFood`, `willServeBeverage`, `Send(Sellable)`, `FinishOrderStatus(...)`
- **`Common.UI.QTEUtility.QTEPannel`**
  - `m_Beats`, `m_SleepingNotes`, `m_ActiveNoteTransform`, `ActiveNoteField`, `IsBreak`, `GetAllVisualNotesQueue()`, `GetNoteCount()`

---

## 4. 2단계 구현을 위한 핵심 결론
1. **진입점 확보 완료**: `NightScene.SceneManager`, `GuestsManager`, `CookSystemManager`, `IzakayaTray`, `IzakayaConfigure`, `TileManager`가 모두 싱글톤(`MonoSingleton` / `Singleton`)으로 노출되어 있어, BepInEx 플러그인에서 밤 영업 여부를 즉시 판별하고 전체 상태를 100% 읽어올 수 있다.
2. **다음 분석 필요 항목 (2~3단계 전 상세 조사 예정)**:
   - `GameData.Core.Collections.Recipe`, `Sellable`, `Ingredient`, `Cooker`, `SpecialGuest` 내부 구조 (태그·재료·재고·가격·조리시간 조회)
   - `Common.CharacterUtility.CharacterControllerInputGeneratorComponent` (이동 경로·A* 입력 방식 확인)
   - `Common.UI.QTEUtility.NoteHeadBase` / `QTEPannelBase` (노트 판정 타이밍 및 입력 액션명 확인)
