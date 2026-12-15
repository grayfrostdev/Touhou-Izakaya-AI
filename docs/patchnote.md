<!--
패치노트 작성 규칙:
- 날짜 기재 금지
- 완성된 문장 금지, 간결한 명사형·키워드 스타일 유지 (예: UI 개선 (스냅샷·오버레이 섹션 재배치 및 가시성 확보))
- 단위테스트 및 단순 검증 통과 내용 제외
- 최신 버전을 상단에 기록
-->

# MystiaNightAI 패치노트

## v0.5.0

- 낮 시간 체크리스트 오버레이·`Num3` 덤프 추가 (`DayStateSnapshot`, `DayStateCollector`, `DayStateFormatter`, `DayShopVisitTracker`): 완료/시작 퀘스트(NPC명), 채집 대행 미진행 NPC, 미방문 상점(지역별 개수·Harmony 패널 오픈 추적), 5레벨 미만 NPC(대화 시 레벨업 가능/일반 분리), 진행중 퀘스트(기타 → 첸 점포확장 자금 → NPC 음식 먹이기 이름만 순), 미해금·미출현 지역 상호작용 제외
- 스펠카드 컷인 연출(`isSpellCutinPlaying`) 시 불필요한 이동 정지 제거 (`NightAutoPlayController`)
- 던지기 버프 OFF 직접 서빙 외출 시 트레이 보유 서빙 가능 음식·음료 전부 서빙 후 복귀 (`isDirectServeRunActive`, `NightDecisionEngine`, `NightAutoPlayController`)
- 12시 마감(`isIzakayaClosing`) 이후 음식 서빙 완료 손님 대상 음료 확보·서빙 허용 (`NightDecisionEngine`)

## v0.4.12

- `AssemblyLoadContext` 기반 인게임 핫 리로드 구조 분리 (`MystiaNightAI.Host` 고정 MonoBehaviour + 메모리 스트림 Core 로드, `Num4` 단축키로 게임 재시작 없이 즉시 반영, `scripts/hotreload.ps1`)
- 핫 리로드 시 `SpecialGuestServeLogger` Harmony 패치 해제(`uninstallPatches`) 및 자동영업 정지 정리 추가
- 기존 `Num4` 공식 명칭 덤프 기능(`OfficialNameDumper`) 제거

## v0.4.11

- 희귀손님 고정 공략표 전체 12명(요괴 짐승길·인간마을·신사) 반영 및 공백 무시·별칭 매칭·레시피 기본 재료 중복 차감·주문 태그 1차/2차 매칭 구현 (`SpecialGuestGuideTable`, `config/special_guest_guides.json`)
- 기구→좌석→트레이 예약 소유권(`cookerDeskReservations`·`trayFoodDeskReservations`) 도입 (조리 대기 중 음료·타 손님 병행, 완료 시 `foodPlan` 변동과 무관하게 수거→서빙 직결)
- 특수전용 기구(`SpecialOnly`) 포함 주인 없는 완성 음식 수거·폐기 정리 및 실제 완성 태그 불일치 실패 레시피 좌석별 차단(`rejectedFoodsByDesk`)·대체 요리 자동 전환 추가 (고깃국 등 반복 조리·기구 교착 해소)
- 병렬 조리 확장 (예약 기구 제외 동일 요리 다중 병렬 투입, 특수 손님 빈 `NormalAndFever` 기구 폴백, 동적 계산 `Idle` 기구 우선 분산)
- 핵심 상태 시그니처(`buildDecisionSignature`) 변화 시에만 의사결정 재계산 적용 (`NightStateCollector`)

## v0.4.10

- 원거리 던지기 서빙 비행 중(`ServedFoodInAir`·`ServedBeverageInAir`) 주문 완료 간주 및 `WorkSceneServePannel` 실제 반영(`willServeFood`/`willServeBeverage`) 검증 추가 (동일 음식 중복 조리·빈 서빙 무한 루프 수정)
- 피버 활성 이후 기구(`Finished`)·트레이에 남은 `미역 된장국` 수거·폐기 정리(`planLeftoverCleanup`) 및 피버용 조리 중 중복 제작 방지 추가
- 수거·QTE 종료 직후 쿨다운 후 스냅샷 갱신(`needsPostCooldownRefresh`) 동기화 보강

## v0.4.9

- 조리 선택 패널 그룹 포커스 전환(`switchActiveCookingGroup`) 및 `m_ColumnDefinition` 기반 재료 슬롯 직접 스크롤·행/열 선택 보강 (메뉴 외 레시피 `미역 된장국` 조리 시 `출력 조합 없음: 선택재료=1, 출력수=0` 실패 원인 해결)
- 재료 클릭 직후 `selectedIngredients` 실제 반영 ID 검증 및 불일치 시 재료 반환(`TryReturnSelectedIngredients`) 복구 추가
- 출력 조합 재시도 시 `MatchingSelected` 재계산 보강

## v0.4.8

- 오늘 메뉴 외 레시피(`미역 된장국` 등) 조리 시 기본 재료(`baseIngredientIds`) 직접 투입 후 출력 조합 확정 지원
- 서빙·보관함·쓰레기통 정상 완료 닫기(`closePanelNormally` → `ClosePanel()`)와 중단 닫기 분리 (실제 서빙 커밋 및 던지기 발동 누락 수정)
- 서빙·조리 후처리 대기(`0.40s`/`0.70s`) 후 스냅샷 갱신 동기화 (완료된 작업이 우선순위 목록에 남던 현상 수정)
- `KeyValuePair` 스크롤 슬롯 `DelegateSupport` 1차 경고 제거

## v0.4.7

- 서브 패널 닫기 `CloseExternPanel`·`ClosePanel` 적용 (서빙 반복·보관함 이탈 후 이동 잠금 끼임 해결)
- `암흑물질`(조리 실패물) 피버·주문 무관 최우선 수거·폐기 추가 및 QTE 홀드 종료 시각 추적 보강
- 원거리 던지기 서빙 버프(`isThrowDeliver`) 자동화 추가 (`WorkSceneThrowDeliverPanel` 연동)
- 값 형식 스크롤 슬롯 `DelegateSupport` 경고 제거 및 이동 정체·경로 실패 진단 로그 추가

## v0.4.6

- 초반 첫 피버 점화 및 유휴(밀린 주문 없음 + 피버 OFF) 상태 시 `미역 된장국` 확정 제작·폐기 규칙 적용 (`NightSessionCache`, `RecipeAndBeverageOptimizer`, `NightDecisionEngine`)
- 1회 피버 점화 이후 밀린 주문 존재 시 주문 처리 우선 분기 추가 (`hasActivatedFeverOnce` 추적)

## v0.4.5

- 조리 선택 패널 포커스 콜백(`OnRecipeElementSelected` 등) 대신 실제 버튼 확정(`CallSubmitAction`·`SubmitExtern`) 호출로 전환
- 조리 패널 다단계 조작(`CookingPanelSession`: 레시피 선택 → 추가 재료 투입 → 출력 확정) 및 진단 로그 추가

## v0.4.4

- 조리 선택 패널(`WorkSceneCookingSelectionPannel`) 레시피·추가재료·출력 선택 시 실제 `UIElementCluster`/`UIButtonSimple` 참조 추출 및 전달 (`NullReferenceException` 수정)

## v0.4.3

- `WorkScenePlayerInputGenerator.focusedTileCoordinate`(`Il2CppSystem.Nullable<Vector3Int>`) 접근 시 발생하던 `CreateGCHandle` 널 참조 예외 수정 (`GridPosition`·셀 중심 거리 기반 도착 판정)

## v0.4.2

- 쓰레기통 타일맵 스캔 `HasTile`/`GetTile` 안전 조회 전환 (`GetInteractableType` 널 참조 수정)
- `player.Character` 및 `LayoutGrid` 널 가드 보강 (`NightAutoPlayController`, `PlayerMovementController`)
- `Update` 및 `tick` 예외 스로틀링·스택 트레이스 로깅 및 맵 캐시 완료 로그 추가

## v0.4.1

- 밤 영업 씬 미로드 상태에서 `Num1` 활성화·종료 시 `MonoSingleton.Instance` 강제 생성으로 발생하던 `NullReferenceException` 및 `GenericErrorPanel` 수정 (`hasInstance`·`s_Instance` 가드 추가)

## v0.4.0

- 밤 영업 전체 자동 조작 루프 구현 (`NightAutoPlayController`, `Num1` 토글 연동)
- 그리드 BFS 길찾기·끼임 우회 및 타일맵 포커스 이동 제어 추가 (`GridPathfinder`, `PlayerMovementController`)
- 신식(`QTEPannel`)·구식(`WorkSceneLegacyQTEPannel`) 요리 QTE 자동 퍼펙트 입력 추가 (`QteAutoPlayer`)
- 조리 선택·음료 보관함·쓰레기통·서빙 패널 자동 조작 구현 (`PanelInteractionExecutor`, `ActivePanelHelper`)
- 피버 중간 노래 단계 지속 및 트레이 가득 참 시 불필요 음식 폐기 탈출 보완 (`NightDecisionEngine`)

## v0.3.3

- 세션 캐싱 최적화 (`NightSessionCache`, 세션당 1회 캐싱 및 창고 전체 스캔 제거)
- 희귀 손님 고정 공략표 우선 적용 및 동적 폴백 (`SpecialGuestGuideTable`, `special_guest_guides.json`)
- UI 개선 (스냅샷·오버레이 섹션 재배치 및 구분선·여백으로 가시성 확보)
- 스펠카드·버프 섹션 통합 (남은 시간 부족 순 정렬, 하단 `[노래/피버]` 배치)
- 재료·오늘 음료 출력 개선 (태그 제거, `[희귀/부족]`·`[부족]`·`[희귀]` 우선순위 정렬)

## v0.3.2

- 고용 동료 상태 내부 수집 (`PartnerManager`: 점유·조리 완료·기절)
- AI 동료 중복 작업 방지 (`NightDecisionEngine`, 스냅샷·오버레이 미출력)

## v0.3.1

- 수집기(`NightStateCollector`)와 표현기(`NightStateFormatter`) 분리
- 스냅샷·오버레이 출력 정제 (희귀 손님 스펠카드만 표시, 손님 좌표·거리 제거, Idle 기구 및 좌표·배율 제거, 트레이·오늘 레시피 제거, 희귀 또는 50개 미만 재료·음료만 표시)

## v0.3.0

- 3단계 의사결정 AI 엔진 추가 (`CookerRoleAllocator`, `IngredientPolicyEvaluator`, `RecipeAndBeverageOptimizer`, `NightDecisionEngine`)
- 특수 손님 우선순위(`퀘스트 > 스펠카드 > 유대`), 혼잡도·재고 기반 추가 재료 조절
- 2대 이상 기구 역할 분리(1대 기구 공용), 피버 미발동 시 초간단 요리 제작·폐기
- 단축키 변경 (`Num1`: 자동 영업 토글, `Num2`: 오버레이 토글, `Num3`: 스냅샷 덤프)

## v0.2.1

- 주문 없는 손님 `PeekOrders()` 예외 누락 버그 수정
- 상시 버프 5종 중복 표시 및 `$a` 출력 수정 (실제 수치 병합)
- `0번 태그`(`육류`, `도수 낮음` 등) 누락 및 빈 쉼표 수정

## v0.2.0

- 실시간 상태 수집 확장 (`EventManager`, `BuffModule`, `TileManager.GuestTables`)
- 스펠카드/버프 남은 지속시간·횟수, 노래·피버 버프, 좌석 좌표·거리, 남은 영업시간·콤보 수집 추가

## 초기 버전

- BepInEx 6 IL2CPP 플러그인 뼈대 구축 및 밤 영업 핵심 클래스 분석 (`docs/game-analysis.md`)
- 8가지 상태(손님·주문·인내심·조리기구·트레이·재료·음식·음료) 실시간 오버레이 및 `F10` 덤프 추가
