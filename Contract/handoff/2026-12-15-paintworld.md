# PaintWorld 전달: 장식 29개(Blender 모델), 코인, 체형

2026-12-15 작성. 3D_Paninting 브랜치 `feature/accessory-pipeline`(원격 `main`의 지시서 019·026·021·022 병합 포함)을 `main`에 넣은 뒤 PaintWorld에서 할 일이다.
PaintWorld는 공유 패키지를 `file:../../3D_Paninting/Packages/com.wonju.character-shared`로 바로 참조하므로, 3D_Paninting을 pull하면 아래 "바뀐 것"이 자동으로 들어온다.

## 바뀐 것 (3D_Paninting)

| 항목 | 내용 | PaintWorld 코드 수정 |
| --- | --- | --- |
| 장식 29개 | 모두 Blender 모델로 다시 만듦. 지시서 019의 16개 `itemId`는 그대로, 새로 13개(강아지 귀, 산타 모자, 루돌프, 강아지·여우 꼬리, 목도리, 사탕 지팡이, 풍선, 꽃, 아이스크림, 천사·악마·나비 날개). 표는 `Contract/CONTRACT.md` "기본 장식 ID" | 없음 (`AccessoryDatabase.Sanitize`·`CharacterContract.Apply` 그대로) |
| Daniel Mistage 에셋 | 고양이 귀·악마 뿔·고양이/악마 꼬리·검·마법 지팡이를 Blender 모델로 바꿔, 공유 패키지에서 `Accessory_DanielAtlas.mat`·`Daniel_Atlas.png`를 뺐다. 장식에는 더 이상 쓰지 않음 | 없음 |
| `AccessoryPlaceholderBuilder` 삭제 | 메뉴 Tools > Character > Build Placeholder Accessories가 없어짐. 가격 정본은 에디터 `AccessoryPrices`, `item_ids.json` 내보내기는 `AccessoryIdExporter`(메뉴 이름 Export Accessory IDs는 그대로) | PaintWorld에서 부르는 곳 없음 (확인함) |
| 가격 | 지시서 026 가격 그대로. 새 장식만 추가 (날개 50, 머리 20~25, 몸·꼬리 15, 손 10). 스캔 50, 기본 100 | 없음 |
| 이름 "포인트" → "코인" | 색칠 앱·서버 메시지·문서. API와 필드 이름(`/api/points`, `basePoints`, `earned`, `total`)은 그대로라 `PointsReporter`는 고칠 것이 없음 | **화면 글자만** (아래 2) |
| 체형 `body.build` | 캐릭터 JSON에 `body.build`(-1~1). 공유 `Character.prefab` 메시에 블렌드셰이프 `Slim`·`Chubby` | **필요** (아래 1) |
| 몸통 장식 체형 보정 | 체형을 바꾸면 색칠 앱이 엉덩이·가슴 장식의 `pos`를 표면에 맞게 옮겨 보냄 | 없음 (보낸 `pos`가 이미 옮긴 값) |
| 하체 부위 | 엉덩이·두 다리를 한 부위로 칠하는 마스크 변경 (`PartMask.png`, `CharacterParts`) | 없음 (VR은 마스크를 쓰지 않음) |

## PaintWorld에서 할 일

1. **체형 적용** (`Assets/_Project/Scripts/Character/CharacterAppearance.cs`)
   `AttachAccessories`에서 `Sanitize` 뒤에 체형을 적용한다. 지금은 체형 1~5를 골라도 VR에서는 모두 보통 체형으로 보인다.
   ```csharp
   var sanitized = _accessoryDatabase.Sanitize(data, issues);
   float build = sanitized.body != null ? sanitized.body.build : 0f;
   foreach (var r in _skinRenderers)
       if (r is SkinnedMeshRenderer skinned) CharacterBody.Apply(skinned, build);
   ```
   `ResetToDefault()`에서도 `CharacterBody.Apply(skinned, 0f)`로 되돌린다. `CharacterBody.Apply`는 범위 밖·NaN을 0으로 다룬다. 관절 위치는 그대로라 `AvatarBody` 키 맞춤·히트박스는 바꿀 것이 없다.
2. **"포인트" → "코인" 글자** (화면에 보이는 것만, API 이름은 그대로)
   - `Paint/PaintHud.cs:190` `" · 포인트 +{points}"` → `" · 코인 +{points}"`
   - `Server/ServerConsole.cs:540` 버튼 `"포인트 초기화"` → `"코인 초기화"`, 542행 확인 문구의 "장식 포인트" → "코인"
   - 로그(`PointsReporter.cs:102`, `ServerConsole.cs:545~546`)는 선택
3. 3D_Paninting `main`을 pull한 뒤 Unity에서 다시 가져오기(Reimport)가 끝나면 콘솔에 공유 패키지 오류가 없는지 본다.
4. 다시 빌드·배포
   - Quest APK (릴리스 키) → 모든 Quest 설치
   - 게임 서버(Windows), 학생용 게임 클라이언트
   - 색칠 앱 빌드 (학생 PC 20대)
   - A PC 서버: `3D_Paninting/Server` 코드와 `Contract/item_ids.json`(29개, 가격 포함)을 새 것으로. **바꾸기 전에는 서버가 새 장식 13개를 버린다.**

## Quest에서 확인할 것

- [ ] 장식 29개가 제자리에 붙는다. 특히 등(날개 4종·꼬리 4종·가방·목도리), 손(8종: 요술봉·물총·검·마법 지팡이·사탕 지팡이·풍선·꽃·아이스크림)
- [ ] 날개(최대 너비 약 50 cm)가 다른 사람 시야·물감총 조준을 너무 가리지 않는다
- [ ] 체형 1과 5에서 몸이 가늘고 두툼하게 보이고, 꼬리·가방이 몸에 묻히거나 뜨지 않는다
- [ ] 경기장에서 번 코인이 HUD에 "코인 +n"으로 보이고, 색칠 앱의 코인이 그만큼 늘어난다
- [ ] 관제 [코인 초기화] 뒤 색칠 앱 코인이 100으로 돌아온다

## 알아 둘 것

- 예전 저장 파일: 처음 5개(`hat_01`~`wand_01`)와 `wings_01`·`water_gun_01`·`sword_01`·`staff_01`은 새 모델의 원점·회전을 예전 처음 자리에 맞췄다(`AccessoryImportTests.LegacyItemsKeepTheirPlacement`). 예전 파일을 열어도 같은 자리에 붙는다.
- 그 밖에 지시서 019에서 같은 ID로 있던 7개(고양이·토끼·곰 귀, 천사 링, 악마 뿔, 고양이·악마 꼬리)는 처음 자리가 바뀌었다 (예: 귀 Head `(0, 0.25, 0)` → `(0, 0.287, 0.002)`, 꼬리 Hips `(0, -0.02, -0.12)` → `(0, -0.03, -0.10)`). 지시서 019 상태로 학생 캐릭터를 저장한 적이 있다면 그 장식은 2~4 cm 어긋나 보일 수 있다. 행사에서 저장한 적이 없으면 신경 쓰지 않아도 된다.
- 되돌리기: 문제가 있으면 3D_Paninting을 병합 전 `main`(`bace2e6`)으로 체크아웃하면 지시서 026 상태로 돌아간다 (캐릭터 JSON 형식은 같음, 새 장식 13개만 서버가 버림).
