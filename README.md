# 3D 색칠하기 (원주시 직업체험 PC 색칠 앱)

학생이 PC에서 3D 캐릭터를 마우스로 돌려 가며 칠하고, 완료하면 운영 PC 서버로 캐릭터(텍스처 PNG + 별명·장식 JSON)를 보냅니다. Quest 앱은 같은 서버에서 받아 아바타에 입힙니다.

Quest VR 앱은 같은 담당자의 저장소 `JobExperienceWorld`이며, 두 저장소를 같은 폴더에 나란히 둡니다 (VR 앱이 `Packages/com.wonju.character-shared`를 `file:` 경로로 참조하고, VR 저장소의 서버 컨트롤 창이 `Server/`를 실행).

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

## 장식 조절

- **꾸미기**에서 장식을 선택하면 이동 화살표가 나타납니다. 빨강 X·초록 Y·파랑 Z 축을 끌어 이동합니다. 시선과 나란한 축은 카메라를 돌려 조절합니다.
- **이동 (W) / 회전 (E) / 크기 (R)** 버튼 또는 단축키로 전환합니다. 고리를 끌어 회전하고, 가운데 흰 사각형을 오른쪽·위로 끌면 커집니다. 크기는 처음 달았을 때의 0.5~2배입니다.
- 축은 캐릭터 기준이며, 축 이동은 달린 본을 유지합니다. 다른 본에 달려면 장식 몸체를 캐릭터 표면으로 끈 뒤 축으로 세밀하게 조절합니다.
- **붙일 부위**의 머리·몸통·허리·왼손·오른손으로 따라갈 부위를 직접 지정할 수 있습니다. 현재 부위를 강조하고, 장식이 허용하지 않는 부위는 누를 수 없습니다. 보이는 위치·방향은 유지됩니다. 머리 위로 옮긴 토끼가 팔을 따라가면 **머리**를 선택한 뒤 보내세요.
- 끄는 중 **Esc**는 취소, **Ctrl+Z / Ctrl+Y**는 되돌리기·다시하기입니다. 드래그 한 번은 기록 한 단계이며, 기존 회전·크기·처음 자리 버튼도 사용할 수 있습니다.
- 기즈모를 끄는 동안 카메라는 멈춥니다. 색칠 모드·완료 창·미선택 상태에서는 기즈모가 숨겨집니다.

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
- 셰이프는 관절 위치·UV를 바꾸지 않습니다. 그래서 그림, 부위 마스크, 장식 자리, VR 애니메이션은 체형과 상관없이 그대로 맞습니다. 머리도 고정이라 모자·안경이 뜨거나 묻히지 않습니다.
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

## 사용성 시험 체크리스트 (학생 또래 3~5명)

시작 전 1분 시연만 하고, 진행자는 도와주지 않고 관찰합니다.

- [ ] 20분 안에 색칠을 마치고 [완료] → [보내기]까지 갔나요?
- [ ] 캐릭터를 돌리는 방법(우클릭 또는 배경 드래그)을 스스로 찾았나요?
- [ ] 부위 채우기와 붓의 차이를 이해했나요?
- [ ] 되돌리기를 써야 할 때 찾았나요?
- [ ] 얼굴처럼 작은 부분을 휠로 확대해 칠했나요?
- [ ] 막힌 곳, 다시 물어본 것, 잘못 누른 버튼을 기록합니다.
