# 3D 색칠하기 (원주시 직업체험 PC 색칠 앱)

학생이 PC에서 3D 캐릭터를 마우스로 돌려 가며 칠하고, 완료하면 운영 PC 서버로 캐릭터(텍스처 PNG + 별명·장식 JSON)를 보냅니다. Quest 앱은 같은 서버에서 받아 아바타에 입힙니다.

Quest VR 앱은 같은 담당자의 저장소 `PaintWorld`(https://github.com/vml-research/PaintWorld, 코드 네임스페이스는 `JobExperienceWorld`)이며, 두 저장소를 같은 폴더에 나란히 둡니다 (VR 앱이 `Packages/com.wonju.character-shared`를 `file:` 경로로 참조하고, VR 저장소의 서버 컨트롤 창이 `Server/`를 실행).

| 위치 | 내용 |
| --- | --- |
| `Assets/_Project` | 색칠 앱 (씬 `Scenes/PaintApp.unity`) |
| `Packages/com.wonju.character-shared` | Quest 앱과 같이 쓰는 캐릭터, `Wonju/CharacterPaint` 셰이더, 부위 마스크 |
| `Server/` | 운영 PC 업로드 서버 (Python, [사용법](Server/README.md)) — 휴대폰 사진 → 스캔 장식 페이지 `/scan` 포함 |
| `Server/worker/` | 사진 → 3D AI(TRELLIS.2) GPU 작업기, GPU PC WSL에서 따로 실행 ([설치](Server/worker/README.md)) |
| `Art/Icons/` | UI 아이콘 원본과 생성 스크립트 |

## 개발

- Unity 6000.3.23f1 (URP), 에디터에서 `PaintApp` 씬을 열고 Play
- 프로젝트 폴더의 `config.json`(git 제외)을 `config.example.json`에서 복사해 `serverUrl`, `studentId`를 정합니다.
- 서버: `cd Server && uv run main.py`, 테스트: `uv run pytest`

## 배포 (학생용 PC)

1. Unity 메뉴 **Tools > Build > Paint App (Windows)** → `Builds/PaintApp/`
2. 폴더째 각 PC에 복사하고 `config.json`의 `studentId`를 그 PC 번호로 바꿉니다. 자세한 내용은 빌드 폴더의 `사용법.txt`
3. 운영자 단축키: `Ctrl+Shift+R` 회차 초기화, `Ctrl+Shift+Q` 종료
4. 행사 전 부하 확인: 운영 PC에서 서버를 켜고 `cd Server && uv run load_test.py --server http://<운영 PC IP>:8081`
5. **런처(추천, 지시서 042·043):** 학생 PC는 `Launcher/`의 런처 하나로 승인된 색칠 앱·게임을 받고 업데이트합니다. 빌드 `Launcher\build.ps1`, 배포 준비·승인·관리 화면은 `Server/README.md` "학생 PC 런처".

## 내 사진 받기

- 운영자는 [서버 사진 관제](Server/README.md#행사-사진-카드-운영)에서 행사를 발급하고, 학생 PC가 요청한 자리를 대조해 일괄 승인한 뒤 해당 조 촬영을 시작합니다. 종이를 인쇄할 필요는 없습니다.
- 학생은 화면 오른쪽 위 **내 사진 받기**를 누릅니다. 조·번호와 사진 수를 확인하고 휴대폰 카메라로 왼쪽 Wi-Fi QR, 오른쪽 사진 QR을 순서대로 찍습니다. 저장 후 **닫기** 또는 Esc를 누르면 작업 중이던 화면으로 돌아갑니다.
- PC 번호는 `config.json`의 `studentId`를 따릅니다. 확인 번호가 보이면 운영자에게 승인을 요청하세요. QR 창은 5초마다 갱신되며 조가 바뀌면 다시 열어야 합니다. 회차 초기화 시에도 QR을 지웁니다.
- 최초 실행 때 생성한 PC 키는 해당 Windows 사용자의 PlayerPrefs에만 저장됩니다. 등록은 시작 시와 창이 닫힌 동안 20초 간격으로 확인합니다. 서버는 키의 해시를 보관하며 같은 키를 두 자리에 승인할 수 없습니다.

## 장식 조절

- **장식 목록**: 썸네일 3열 격자이며 분류 탭(머리 / 몸·꼬리 / 날개 / 손)으로 나뉩니다. 분류는 `AccessoryDatabase`의 `category`입니다. 꼬리·가방처럼 등 뒤에 다는 장식을 달면 카메라가 뒤쪽으로 돌아가 바로 보입니다.
- **코인** (지시서 026): 위쪽에 남은 코인이 보이고, 장식을 달면 가격만큼 씁니다. 장식을 빼거나 되돌리면 돌려받습니다. 스캔 장식은 모두 50개입니다.
  - 예산 = 기본 100(`CharacterContract.BasePoints`) + 그 PC 번호가 VR 경기장에서 번 코인. 색칠 앱이 서버 `GET /api/points/{id}`에서 5초마다 받고, 늘면 "코인 +n!"을 띄웁니다. 회차 초기화는 번 코인을 지우지 않습니다 (관제의 코인 초기화만).
  - 가격의 정본은 에디터 `AccessoryPrices`입니다. 바꾼 뒤 **Tools > Character > Export Accessory IDs**를 실행하면 DB와 `Contract/item_ids.json`(서버가 같은 값으로 예산 검사)이 바뀝니다. 운영 PC 서버의 `item_ids.json`도 바꿔야 합니다.
  - API·필드 이름은 예전 그대로 `points`입니다 (`/api/points`, `basePoints`). 화면 글자만 코인입니다.
- 같은 장식은 하나만 달 수 있습니다. 목록에서 달고 있는 장식(“착용 중”)을 다시 누르면 그 장식을 뺍니다 (코인이 돌아오고, 되돌리기로 다시 달 수 있음). 코인이 모자란 장식은 가격이 빨갛게 보이고, 누르면 몇 개 모자란지 알려 줍니다.
- 손 장식은 오른손에 먼저 들고, 오른손이 차 있으면 빈 왼손에 듭니다.
- 장식을 달면 그 옆에 "꾹 누른 채 끌면 옮겨져요" 말풍선이 뜹니다. 회차마다 장식을 한 번 옮기면 사라집니다. 마우스를 올린 장식에는 옅은 파란 테두리가 생겨 잡을 수 있다는 것을 보여 줍니다.
- **꾸미기**에서 장식을 선택하면 이동 화살표가 나타납니다. 빨강 X·초록 Y·파랑 Z 축을 끌어 이동합니다. 시선과 나란한 축은 카메라를 돌려 조절합니다.
- **이동 (W) / 회전 (E) / 크기 (R)** 버튼 또는 단축키로 전환합니다. 고리를 끌어 회전하고, 가운데 흰 사각형을 오른쪽·위로 끌면 커집니다. 크기는 처음 달았을 때의 0.5~2배입니다.
- 축은 캐릭터 기준이며, 축 이동은 달린 본을 유지합니다. 다른 본에 달려면 장식 몸체를 캐릭터 표면으로 끈 뒤 축으로 세밀하게 조절합니다.
- **붙일 부위**의 머리·몸통·허리·왼손·오른손으로 따라갈 부위를 직접 지정할 수 있습니다. 현재 부위를 강조하고, 장식이 허용하지 않는 부위는 누를 수 없습니다. 보이는 위치·방향은 유지됩니다. 머리 위로 옮긴 토끼가 팔을 따라가면 **머리**를 선택한 뒤 보내세요.
- 끄는 중 **Esc**는 취소, **Ctrl+Z / Ctrl+Y**는 되돌리기·다시하기입니다. 드래그 한 번은 기록 한 단계이며, 기존 회전·크기·처음 자리 버튼도 사용할 수 있습니다.
- 기즈모를 끄는 동안 카메라는 멈춥니다. 색칠 모드·완료 창·미선택 상태에서는 기즈모가 숨겨집니다.

## 장식 만들기 (Blender)

장식은 `Art/Accessories/accessories.blend`에서 만들고 스크립트로 Unity에 가져옵니다. Blender 5.2 기준이며 `blender`는 설치 경로의 `blender.exe`입니다.

1. 기준 파일 만들기(한 번, 캐릭터가 바뀌면 다시): `blender -b --factory-startup --python Art/Accessories/build_reference.py`
   - `Reference`에 캐릭터(선택 잠금), `AttachPoints`에 붙는 자리(`Attach_Head` 등), 팔레트 재질이 들어갑니다. 장식은 건드리지 않습니다.
2. 장식 만들기: `Accessories` 컬렉션에 메시 오브젝트 하나 = 장식 하나.
   - 오브젝트 이름이 `itemId`(영문 소문자·숫자·`_`), 원점은 캐릭터에 닿는 지점, 크기 1(적용).
   - 사용자 속성: `wonju_name`(목록 이름), `wonju_bones`(붙일 본, 쉼표로), `wonju_category`(head·body·tail·wings·hand).
   - 재질은 팔레트(Red·Cream·Dark·Gold·Blue·Purple·Yellow·Pink·Brown·Orange·Green·White·Cyan·Silver)만. 면 수 예산: 머리 800, 몸·꼬리·손 1200, 날개 2000. 가장 긴 변 0.5 m 이하.
   - 간단한 모양은 초안 스크립트로 만들 수 있습니다: `blender -b Art/Accessories/accessories.blend --python Art/Accessories/drafts.py -- cat_ears_01` (있는 장식은 건너뜀, 다시 만들려면 `--force`)
   - `hat_01`·`glasses_01`·`backpack_01`·`crown_01`·`wand_01`과 지시서 019의 `wings_01`·`water_gun_01`·`sword_01`·`staff_01`은 예전 임시 모델의 원점·회전(`drafts.py`의 `LEGACY`)을 그대로 씁니다. 이미 저장된 캐릭터 파일의 `pos`·`rot`가 그 자리를 기준으로 하므로 바꾸지 마세요 (`AccessoryImportTests`가 검사).
3. 내보내기: `blender -b Art/Accessories/accessories.blend --python Art/Accessories/export_accessories.py` → `Runtime/Accessories/Models/`에 FBX와 `accessories.json`. 규격을 어긴 장식이 있으면 이유를 보여 주고 실패합니다.
4. Unity에서 **Tools > Character > Import Accessories (Blender)**: 축·좌우·면 수·재질을 다시 검사하고 프리팹, DB 항목(처음 자리 포함), 썸네일, `Contract/item_ids.json`을 만듭니다.
5. 새 `itemId`는 `AccessoryPrices`(가격), `Contract/samples/expected.json`의 `knownItems`, `Contract/CONTRACT.md` 표에 추가하고, 테스트(`AccessoryImportTests`)를 돌린 뒤 VR 앱에서 머리·몸에 맞게 붙는지 확인합니다.

썸네일만 다시 만들려면 **Tools > Character > Render Accessory Icons**.

## 실제 베이스 캐릭터로 바꾸기

색칠 앱 코드는 바꾸지 않고 공유 패키지만 바꿉니다.

1. 새 FBX를 `Packages/com.wonju.character-shared/Runtime/Models/character_vr_paint3d.fbx`에 덮어씁니다 (파일 이름이 다르면 `CharacterAssetBaker.ModelPath`를 고칩니다).
2. 메뉴 **Tools > Character > Bake Part Mask and Default Texture** 실행 → 콘솔 보고서 확인
   - `겹침`이 0%에 가까워야 합니다. 겹치면 한 곳을 칠할 때 다른 곳도 칠해지므로 모델의 UV를 고쳐야 합니다.
   - 부위별 면적이 0%인 부위가 있으면 본 이름이 `CharacterParts.FromBoneName` 규칙과 맞는지 확인합니다.
   - `Temp/CharacterBake/uv_overlap.png`에서 UV 배치를 눈으로 확인합니다 (빨강 = 겹침).
3. 메뉴 **Tools > Character > Bake Body Shapes** 실행 → 체형 메시 `Runtime/Models/CharacterBody.asset`을 다시 만들고 프리팹에 연결합니다 (아래 "체형").
4. `Runtime/Prefabs/Character.prefab`을 열어 머티리얼이 `CharacterPaint`인지 확인하고 Play로 칠해 봅니다.
5. 캐릭터가 +Z를 보고 서 있지 않으면 FBX 임포트 설정이나 프리팹 회전을 고칩니다.

## 체형

왼쪽 막대의 **체형** 모드에서 체형 1~5를 고릅니다 (체형 3이 기본, 1로 갈수록 가늘고 5로 갈수록 두툼함). 몸에 대한 평가로 들리지 않도록 번호로만 부릅니다. 보내기 JSON의 `body.build`(-1~1)로 VR 앱에 전달됩니다 ([규약](Contract/CONTRACT.md)).

- 캐릭터 메시에 블렌드셰이프 `Slim`·`Chubby` 두 개를 넣고, 두 앱 모두 `CharacterBody.Apply(renderer, build)`로 적용합니다.
- 셰이프는 관절 위치·UV를 바꾸지 않습니다. 그래서 그림, 부위 마스크, VR 애니메이션은 체형과 상관없이 그대로 맞습니다. 머리도 고정이라 모자·안경이 뜨거나 묻히지 않습니다.
- 몸통(엉덩이·가슴)에 단 장식은 체형을 바꾸면 표면을 따라 옮겨집니다. 체형 5에서는 엉덩이 뒤 표면이 약 5.5 cm 밀려나서, 그대로 두면 꼬리·가방이 몸에 묻히기 때문입니다 (`AccessoryRig.FitToBuild`, 비율은 `ChubbySpread`·`SlimSpread`). 보내는 `pos`는 옮긴 값이라 VR 앱은 바꿀 것이 없습니다. 셰이프를 다시 구우면 `AccessoryBodyFitTests`로 비율이 아직 맞는지 확인하세요.
- 목도리처럼 원점이 몸통 축 위에 있는 장식은 옮겨지지 않으므로 체형 5의 목에 맞게 넉넉히 만듭니다.
- **Bake Body Shapes**는 FBX에 `Slim`·`Chubby` 셰이프가 있으면 그대로 쓰고, 없으면 본 축에서 바깥으로 밀어 계산합니다. 모양을 직접 다듬으려면 Blender에서 같은 이름의 Shape Key를 만들어 FBX로 내보낸 뒤 메뉴를 다시 실행합니다. 계산값의 부위별 세기는 `CharacterBodyBaker.Gain`에서 조절합니다.
- 체형을 바꾸면 칠하기 판정 메시도 다시 구우므로, 바꾼 뒤에도 칠하던 그림은 그대로이고 바로 이어 칠할 수 있습니다.

## 부위 채우기

- 부위는 머리 · 몸통 · 양팔 · **하의** · 양발입니다. 부위는 뼈대로 정하며(`CharacterParts.FromBoneName`), 엉덩이(`Hips` 본)는 몸통이 아니라 하의(`Pelvis`)에 들어갑니다.
- 하의는 엉덩이와 양 다리를 한 번에 채웁니다(`CharacterParts.FillGroupBits`). 따로 채우면 사타구니만 다른 색인 속옷 모양이 생기기 때문입니다. 몸통 채우기는 허리에서 끝납니다.
- 채우기 도구로 하의 위에 마우스를 올리면 함께 칠해질 엉덩이·양 다리가 모두 강조됩니다. 다리를 다른 색으로 칠하려면 붓을 씁니다.
- **경계선이 곧고 매끈한 이유**: 저폴리 메쉬의 스킨 가중치는 정점마다 끊겨 경계가 지그재그가 되므로 쓰지 않습니다. 대신 본마다 살 두께만 한 캡슐을 만들고, 표면의 각 점은 가장 가까운 캡슐의 부위가 됩니다. 부위가 바뀌는 관절은 뼈 방향에 수직인 평면으로 잘라 목·소매·허리선이 곧고, 겨드랑이처럼 비스듬히 만나는 곳은 두 캡슐의 중간을 따라 매끈한 곡선이 됩니다.
- 부위 마스크는 R = 부위, G = 경계 건너편 부위, B = 표면을 따라 경계까지 거리(2cm = 255)입니다. 채우기 셰이더가 이걸로 경계를 텍셀(약 1.6mm)보다 촘촘하게 되살려 계단 없이 칠하고, 이웃 부위와 반 픽셀 겹쳐 칠해 틈이 생기지 않습니다. UV 이음새에서는 텍스처에서만 맞닿은 다른 섬의 값을 무시해 점선이 비치지 않습니다. 기본 색 텍스처도 경계 근처 텍셀은 16점을 평균해 부드럽습니다.
- 붓도 가장자리를 최소 1.5픽셀 폭으로 부드럽게 칠해, 가장 작은 붓으로 그어도 선이 울퉁불퉁하지 않습니다.
- 캐릭터를 바꾸면 **Tools > Character > Bake Part Mask and Default Texture**를 다시 실행합니다. 콘솔에 본별 캡슐 반지름이 나옵니다.

## 손떨림 보정

- 팔레트 오른쪽 **손떨림 보정** 버튼으로 켜고 끕니다. 기본은 켜짐이고, 회차를 초기화하면 켜짐으로 돌아갑니다.
- 켜져 있으면 칠하는 점이 마우스에 보이지 않는 줄(화면 높이의 1.5%, 1080p에서 약 16px)로 끌려갑니다. 줄 길이보다 작은 떨림은 무시되어 선이 매끈해집니다(`BrushStabilizer`). 프레임 속도와 상관없이 같은 선이 나옵니다.
- 획을 긋는 동안 붓 원은 실제로 칠해지는 자리에, 마우스 화살표는 손 위치에 보입니다. 버튼을 놓으면 남은 거리를 곧게 이어 줘서 눈·입처럼 짧은 획도 끝까지 그려집니다.
- 붓과 지우개에 모두 쓰입니다. 줄 길이는 `BrushStabilizer.StringFraction`에서 조절합니다.

## 선 안에만 칠하기, 직선

- 팔레트 오른쪽 **선 안에만** 버튼을 켜면 붓·지우개 획이 처음 누른 부위 밖으로 나가지 않습니다. 기본은 꺼짐이고, 새 회차에 꺼짐으로 돌아갑니다. 범위와 경계선은 부위 채우기와 같습니다(하의는 엉덩이·양 다리가 한 범위, 턱 밑은 머리). 셰이더 `GroupCoverage`를 채우기와 붓이 함께 씁니다.
- **Shift+클릭**: 직전 획이 끝난 곳에서 누른 곳까지 직선을 긋고, 그대로 끌면 이어서 칠합니다. 카메라를 돌려 직전 끝점이 가려졌으면 직선 대신 점을 찍습니다.

## 얼굴 보기

- 오른쪽 아래 **얼굴 보기 (F)** 버튼(또는 F 키)을 누르면 정면에서 머리가 화면 높이의 70%를 차지하도록 다가갑니다. 아래 팔레트에 턱이 가리지 않게 얼굴을 화면 높이의 6%만큼 위로 올립니다(`OrbitCamera.faceFill`, `faceLift`).
- 머리 위치와 크기는 머리 본에 주로 묶인 정점에서 처음 한 번 계산해 본 공간에 저장하므로, 체형을 바꾸거나 캐릭터를 옮겨도 맞습니다.
- 거기서 휠로 더 확대할 수 있습니다. 가장 가까운 거리는 0.25m로, 머리가 화면을 가득 채웁니다(카메라 near clip 0.05m라 잘리지 않음). 휠로 멀어지면 처음 시점 쪽으로 돌아가고, Home은 처음 보기입니다.

## 화면 안내

- **시작 안내**: 처음 실행할 때와 새 회차(`Ctrl+Shift+R`)마다 "왼쪽 = 칠하기, 오른쪽 끌기 = 돌리기, 휠 = 크게 보기" 안내를 띄웁니다. 화면 아무 곳이나 누르거나 아무 키나 누르면 닫힙니다.
- **단계 표시**: 위 가운데 `① 체형 › ② 색칠 › ③ 꾸미기 › ④ 완료`가 지금 단계를 강조합니다. 캐릭터의 큰 모양을 먼저 정하고 칠하도록 체형이 먼저이며, 시작·새 회차는 체형 고르기에서 시작합니다(체형 패널의 [다음: 색칠하기]로 넘어감). 눌러서 그 단계로 갈 수 있고(왼쪽 막대 모드 버튼과 같음), ④는 완료 창을 엽니다.
- **시점 버튼**: 오른쪽 아래 `◀ 앞 옆 뒤 ▶`. 우클릭 드래그를 몰라도 돌려 볼 수 있습니다. 화살표는 45°씩, 앞·옆·뒤는 그 방향으로 바로 갑니다. 거리는 그대로라 얼굴 보기 중에 누르면 머리 옆·뒤를 가까이 봅니다.

## 사용성 시험 체크리스트 (학생 또래 3~5명)

시작 전 1분 시연만 하고, 진행자는 도와주지 않고 관찰합니다.

- [ ] 20분 안에 색칠을 마치고 [완료] → [보내기]까지 갔나요?
- [ ] 캐릭터를 돌리는 방법(우클릭 드래그 또는 시점 버튼)을 스스로 찾았나요?
- [ ] 부위 채우기와 붓의 차이를 이해했나요?
- [ ] 되돌리기를 써야 할 때 찾았나요?
- [ ] 얼굴처럼 작은 부분을 [얼굴 보기]나 휠로 확대해 칠했나요?
- [ ] 막힌 곳, 다시 물어본 것, 잘못 누른 버튼을 기록합니다.
