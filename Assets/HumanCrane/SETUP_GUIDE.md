# Human Crane — Prototype Setup Guide

This guide explains how to turn the scripts in `Assets/HumanCrane/Scripts` into a playable,
**host-authoritative 2–4 player online co-op** prototype of the GDD. You do all the Unity work;
every value you need is listed here.

> **Expect red compile errors until Step 1 is finished.** The scripts use Netcode for GameObjects,
> which is not installed yet. If Unity offers **Safe Mode** on startup, you can enter it (Package Manager still
> works there) or click **Ignore**. The errors disappear once the package is installed.

---

## 0. How the prototype works (one minute read)

| GDD topic | How it is implemented |
|---|---|
| Multiplayer (GDD 10) | Netcode for GameObjects + Unity Transport. The **host** simulates everything (players, ropes, loads, score). Clients only send their *movement intent* and *interaction requests*; the host validates them (distance, free socket, rope budget). |
| Joining (room codes) | **Unity Relay** (package `com.unity.services.multiplayer`). *Host a game* creates a room and shows a 6-character **room code**; friends type it and *Join*. Works between any networks/cities with no IP addresses, port forwarding or firewall changes. Traffic goes through Unity's relay server in the lowest-ping region. A **same-PC test** mode (no internet) remains for Multiplayer Play Mode. |
| Rope model (5.1) | Each rope is a one-sided distance constraint ("path length ≤ rope length") between two attach points, optionally routed over a pulley, solved on the host with sequential impulses. Ropes **bend over walls, edges and posts** instead of passing through them: the host puts a bend point on any static edge the rope touches, slides it along the edge, and lets go when the rope straightens away (loads and players never bend a rope). The rope's tension in **Newtons** drives the Slack / Taut / Overloaded states and the snap after a 1.5 s warning. Only endpoints, bend points + state are networked; every machine draws the sagging line itself. |
| Players (5.2) | Physics bodies with a *force-limited* walk: a player pushes with up to **900 N**, braces with **1900 N**, and **hauls a taut rope by walking away from it with up to 1500 N** (a human winch). Hauling is power-limited: the heavier the rope pulls back, the slower you walk (lifting the 120 kg crate over a pulley alone ≈ 1.3 m/s; two workers are much faster). Strong pulls drag players around. |
| Loads (5.3) | `Load` = Rigidbody + damage from impacts/hazards + checkpoint resets. Three archetypes: crate, long beam, fragile. **Damage shows on the load itself** (no HUD bar): the crate is rebuilt at runtime as a wooden crate whose boards dent, crack and fall off where it gets hit. **At 100% every load bursts into pieces**, its ropes drop and the challenge fails ("The load was destroyed"); Retry brings it back whole. A challenge can switch that to fragile loads only (**Only Fragile Loads Break**, on in the Balcony Job). |
| Pulleys & anchors (5.4) | `RopePulley` = rope path point. `RopeAttachPoint` = anchor/socket. `RopeWinch` = the operable pulley (reel in / pay out). |
| Challenges & scoring (6, 7) | `Challenge` (one per room) + `ChallengeManager` (timer, fail states, delivery, resets, teamwork, score and grade). |
| UI (8) | IMGUI HUD and menus. **No Canvas setup needed.** |
| Audio (9) | Synthesized at runtime (rope creak follows tension, snap, impact, success…). No audio assets needed. Game sounds sit well under voice chat: a **Game sounds** slider (default 60%) in the Esc menu, and they dip automatically while a teammate talks. |
| Player names | Typed on the main menu (required, max 16 characters, remembered on that PC). Sent to the host with the connection request; the host makes duplicates unique ("Sam", "Sam 2") and everyone sees the names on name tags, the player list, walkie-talkie and rope panels, and pings. |
| Respawn | A player who falls below the challenge's **Kill Height** (`-5` here) is put back by the host where they stood about a second before falling (static ground only, never at an edge or on the crate). If that spot is blocked, or they fell right after spawning, they go to their spawn point. Any rope in their hands is dropped. Everyone gets a toast; no time penalty. |
| Character | Kevin Iglesias *Human Basic Motions* model (HumanM / HumanF), animated on every machine from data that is already networked (no NetworkAnimator): idle / walk / run in 8 directions, jump, fall, land. **Walk** by default, **hold Left Shift to run**. Rope IK: both hands grip the rope in front of the chest and the rope ends in the hand (a short tail hangs out behind); hauling = facing the load and walking backward while the hips lean against the pull; winding = hand over hand; slack rope = carried in one hand; winch = both hands on the crank; bracing = crouch; the walkie-talkie comes up to the mouth in the left hand. Section 3.1. |
| Hand winding | **Hold Right Mouse** with a rope in hand, then **W** winds it in / **S** pays it out (hand over hand). Slack comes in fast (3 m/s); a loaded rope is hauled slowly (0.8 m/s) and stalls above **900 N** (arms only, so one worker can't lift the crate this way; walking away with the rope can). |
| Voice chat | Proximity voice + walkie-talkies over the existing Netcode connection (no extra packages or accounts). Mic → 16 kHz → voice activation / push-to-talk → ADPCM (~64 kbit/s, only while talking) → the host relays each packet **only to players who can hear it**. Created automatically; settings in the Esc menu. |

Decisions taken for GDD section 15 ("lock before production"):
visual rope + gameplay constraint (no joint chains); players attach ropes only to their own harness point;
2–4 ropes per challenge (the challenge's *Rope Budget*); host authority with NetworkTransform interpolation;
all damage/score thresholds are inspector values.

### Script list

| Folder | Script | Goes on |
|---|---|---|
| Core | `NetworkSessionManager` | NetworkManager GameObject |
| Core | `LocalInput`, `GameTypes`, `VisualUtil`, `PlayerProfile`, `GameAudio` | nothing (created/used automatically) |
| Player | `PlayerController`, `PlayerInteraction`, `PlayerVisuals` | Player prefab root |
| Player | `WorkerAnimator` | the character model under `Visual` (same GameObject as its Animator) |
| Editor | `WorkerAnimatorBuilder` | nothing (menu **Human Crane → Character → Build Worker Animator Controllers**) |
| Rope | `RiggingProp` | winches / pulleys (added by **Human Crane → Art → Use Low Poly Rigging Props**) |
| Editor | `LowPolyPropsInstaller` | nothing (menu **Human Crane → Art → Use / Remove Low Poly Rigging Props**) |
| Editor | `ToonShaderInstaller` | nothing (menu **Human Crane → Art → Use / Remove Toon Shader**, section 6.13) |
| Core | `ToonStyle`, `ToonStyleSettings` | nothing (the settings asset is made by **Use Toon Shader**) |
| Rig | `CraneRig` | the crane's root (built by **Human Crane → Balcony Job → Build Graybox Scene**, section 6.14) |
| Rig | `RigHook` | the crane's hook block (built by the same menu) |
| Rig | `RigAttachPoint` | a child of a load, where the crane hook takes hold (the orange ring) |
| Rig | `CraneRigSolver`, `RigVisuals`, `RigHUD`, `RigAudio`, `RigTypes` | nothing (added to the crane automatically / data types) |
| Level | `ProtectedObject` | something the loads must not hit, e.g. the parked car (added by the Balcony Job builder) |
| Editor | `BalconyJobBuilder` | nothing (menu **Human Crane → Balcony Job**) |
| Player | `PlayerInputState` | nothing (data struct) |
| Camera | `ThirdPersonCamera` | Main Camera |
| Rope | `Rope` | Rope prefab root |
| Rope | `RopeWrapping` | nothing (rope bending, run by RopeSystem) |
| Rope | `RopeSystem` | GameSystems |
| Rope | `RopeAttachPoint` | load sockets, anchors, player harness |
| Rope | `RopePulley`, `RopeWinch` | pulleys, winch |
| Load | `Load` | crate / beam / fragile object root |
| Load | `LoadDamageVisuals` | nothing (added to every Load automatically). *Optional:* add it to a load yourself to change its colors, board width or how fast it breaks. |
| Level | `Challenge`, `DeliveryZone`, `LoadCheckpoint`, `HazardVolume` | room root, volumes |
| Level | `BoxVolume` | nothing (helper) |
| Game | `ChallengeManager` | GameSystems |
| UI | `NetworkMenuUI`, `GameHUD` | UI GameObject |
| UI | `FeedbackFX`, `PingSystem` | nothing (created automatically) |
| Voice | `VoiceChat` | nothing (created automatically). *Optional:* add it to the NetworkManager GameObject to tweak its inspector values. |
| Voice | `VoiceSpeaker`, `VoiceOutput`, `VoiceCodec`, `PlayerWalkieTalkie` | nothing (added at runtime by VoiceChat) |

---

## 1. Install packages

1. **Window → Package Manager**.
2. Click **+** (top-left) → **Install package by name…**
   - Name: `com.unity.netcode.gameobjects`  Version: `2.13.3` → **Install**.
     (2.13.3 is the newest version for Unity 6000.6. NGO 3.x needs Unity 6000.7.
     Unity Transport is installed automatically as a dependency.)
3. Again **+ → Install package by name…**
   - Name: `com.unity.multiplayer.playmode`  Version: `2.0.2` → **Install**.
     (Multiplayer Play Mode lets you run up to 4 players inside the editor for testing.)
4. Wait for compilation. The Console should now show **no errors**.

The project already uses the **Input System** (new) and **URP**, so nothing else is needed.

---

## 2. Create folders, materials and a physics material

Create these folders: `Assets/HumanCrane/Prefabs`, `Assets/HumanCrane/Materials`.

In `Assets/HumanCrane/Materials` (**Right-click → Create → Material**):

| Material | Shader | Settings |
|---|---|---|
| `M_Rope` | Universal Render Pipeline/**Unlit** | Base Map color white. **Required** (otherwise ropes render pink). |
| `M_Socket` | Universal Render Pipeline/**Unlit** | Yellow. Used on every socket/anchor marker (scripts recolor it). |
| `M_Ghost` | Universal Render Pipeline/Lit | **Surface Type: Transparent**, Base color green with alpha ≈ 70/255. Delivery zone. |
| `M_Player` | Universal Render Pipeline/Lit | White (scripts tint it with the player color). |
| `M_Crate` | Universal Render Pipeline/Lit | Orange/brown. |
| `M_Steel` | Universal Render Pipeline/Lit | Dark grey (gantry, posts). |
| `M_Concrete` | Universal Render Pipeline/Lit | Light grey (ground, platform). |

**Physics material for players:** **Right-click → Create → Physics Material**, name `PM_Player`:
Dynamic Friction **0**, Static Friction **0**, Bounciness **0**, Friction Combine **Minimum**, Bounce Combine **Minimum**.
(The player script provides all grip; zero friction stops players sticking to walls.)

---

## 3. Player prefab

1. **Hierarchy → Create Empty**, name it `Player`, Position `(0, 0, 0)`.
2. On `Player` add components (in this order):
   1. **Network Object** (defaults).
   2. **Network Rigidbody**. This also adds **Rigidbody** and **Network Transform**.
   3. **Capsule Collider**
   4. **Player Controller**, **Player Interaction**, **Player Visuals**.
3. Configure:
   - **Rigidbody**: Mass `70`, Linear Damping `0`, Angular Damping `0.05`, Use Gravity ✔,
     Interpolate **Interpolate**, Collision Detection **Continuous Dynamic**.
     (Freeze Rotation is set by the script automatically.)
   - **Capsule Collider**: Center `(0, 0.9, 0)`, Radius `0.35`, Height `1.8`, Material `PM_Player`.
   - **Network Transform**: **Authority Mode = Server**. Under syncing:
     Position X ✔ Y ✔ Z ✔, Rotation **only Y** ✔ (X ☐, Z ☐), Scale X ☐ Y ☐ Z ☐. Interpolate ✔.
   - **Network Rigidbody**: defaults (Use Rigid Body For Motion ☐, Auto Update Kinematic State ✔).
   - Player Controller / Interaction / Visuals: defaults are tuned. Leave them.
4. Children of `Player`:
   - **Create Empty** child `Visual`, Position `(0, 0, 0)`.
     - Child of `Visual`: **3D Object → Capsule**, name `Body`, Position `(0, 0.9, 0)`, Scale `(0.7, 0.9, 0.7)`,
       material `M_Player`. **Remove its Capsule Collider** (⋮ → Remove Component).
     - Child of `Visual`: **3D Object → Cube**, name `Nose`, Position `(0, 1.45, 0.32)`, Scale `(0.25, 0.12, 0.25)`,
       material `M_Steel`. **Remove its Box Collider**. (Shows which way the worker faces.)
   - **Create Empty** child `Harness` (directly under `Player`, NOT under Visual), Position `(0, 1.1, 0.2)`.
     Add **Rope Attach Point**. (It detects that it is a player harness automatically.)
5. *Optional:* on **Player Visuals → Tint Renderers**, assign only `Body`, so the nose keeps its color.
6. Drag `Player` from the Hierarchy into `Assets/HumanCrane/Prefabs`. Then **delete it from the scene**.

> Only the root may have colliders. Child colliders would move with the "lean" animation.

### 3.1 The animated worker (Kevin Iglesias character)

This replaces the capsule worker with the Kevin Iglesias *Human Basic Motions* character. The physics body (the
`Player` root, its capsule collider and the `Harness`) stays exactly as it is; only the look changes.

1. Menu **Human Crane → Character → Build Worker Animator Controllers**. It creates
   `Assets/HumanCrane/Animation/WorkerMale.controller` and `WorkerFemale.controller` from the pack's clips and shows
   the measured walk/run speeds. (Running it again rebuilds them in place; nothing else in the project is changed.)
2. Open the **Player** prefab (double-click it in `Assets/HumanCrane/Prefabs`).
3. Under `Visual`, **delete `Body` and `Nose`**.
4. Drag `Assets/Kevin Iglesias/Human Animations/Models/HumanM_Model.fbx` onto `Visual` (it becomes a child).
   Set its Transform to Position `(0, 0, 0)`, Rotation `(0, 0, 0)`, Scale `(1, 1, 1)`.
   - The head should reach the top of the capsule gizmo (1.8 m). If the model is clearly bigger/smaller, change its
     Scale (all three axes alike).
   - If the character faces the wrong way in Play (walks backward when you go forward), set Rotation Y to `180`.
   - It may look grey or pink in the editor: it gets a material in the player's color when the game runs.
5. Select `HumanM_Model` and set its **Animator**:
   - **Controller**: `Assets/HumanCrane/Animation/WorkerMale`
   - **Avatar**: `HumanM_ModelAvatar` (already filled in)
   - **Apply Root Motion** ☐, **Update Mode** Normal, **Culling Mode** Always Animate
6. On the same `HumanM_Model` object: **Add Component → Worker Animator** (defaults are tuned).
7. Select the `Player` root. On **Player Visuals → Tint Renderers**, set the size to `0` (it used to point at `Body`).
8. **Save** the prefab (Ctrl+S) and leave prefab mode.

Female worker: use `HumanF_Model.fbx` and the `WorkerFemale` controller instead.

> Leave the `Harness` where it is (`0, 1.1, 0.2` under `Player`). The physics pulls there; the rope is only *drawn*
> into the character's hand.

---

## 4. Rope prefab

1. **Create Empty** `Rope`, Position `(0,0,0)`.
2. Add **Network Object**, then **Rope**. Rope adds a **Line Renderer** automatically.
3. **Line Renderer → Materials → Element 0** = `M_Rope`. Leave everything else default; the script sets
   width, colors and points.
4. Drag `Rope` into `Assets/HumanCrane/Prefabs` and **delete it from the scene**.

---

## 5. Scene: core objects

Use `Assets/Scenes/SampleScene.unity` (it is already in the build list). You can rename it, e.g. to `Prototype`.
It already has a Main Camera, a Directional Light and a Global Volume.

### 5.1 NetworkManager
1. **Create Empty** `NetworkManager` (at the scene root, not under anything else).
2. Add **Network Manager**. In its inspector:
   - **Network Transport**: choose **UnityTransport** in the "Select transport…" dropdown.
   - **Player Prefab**: `Player` prefab.
   - **Network Prefabs Lists**: a `DefaultNetworkPrefabs` list should already be assigned.
     Click it and make sure **Player** and **Rope** are both in it (use **+** to add any that are missing).
   - **Connection Approval** ✔.
   - **Tick Rate**: `50` (optional; lower input latency for clients).
3. Add **Network Session Manager** (max players `4`; local test port `7777` is only for the same-PC test).

> Always start sessions with the in-game **HOST A GAME / JOIN** buttons, not the NetworkManager inspector buttons.
> The in-game menu also sets up the transport and spawn points.

### 5.2 GameSystems
1. **Create Empty** `GameSystems` (scene root).
2. Add **Network Object**, **Challenge Manager**, **Rope System**.
3. **Rope System → Rope Prefab** = `Rope` prefab. You fill **Challenge Manager → Challenges** in step 6.10.

### 5.3 UI
**Create Empty** `UI` → add **Network Menu UI** and **Game HUD**.

### 5.4 Camera
Select **Main Camera** → add **Third Person Camera**. Keep the tag `MainCamera`.
It is an over-the-shoulder TPS camera: 3.4 m behind the worker's head, 0.55 m to the right (the worker stands left of
the crosshair), mouse turns it freely, the wheel zooms 1.6–7 m, and walls push it in. The defaults are tuned; if you
added the camera before this version, nothing needs resetting (the old fields were replaced).

---

## 6. Build Challenge 1: "Lift the Crate" (the tutorial and stress-test room)

Layout idea: the crate sits on the ground in front of a 2.5 m platform. A gantry with two pulleys stands at the
platform edge. Players route ropes over the pulleys and walk away to lift the crate (it weighs 120 kg: **one
player hauling alone lifts it slowly; two lift it quickly**). Then someone on the platform pulls it over onto the green zone.
A winch offers a slower one-person alternative. The ramp is too narrow for the crate, so lifting is the way.

All positions below are **world** positions. The room root sits at the origin, so world = local.
**Tip for any "child at a world position":** create it at the scene root, set Position, then drag it onto its
parent. Unity keeps the world position.

### 6.1 Room root
**Create Empty** `Challenge_01_LiftTheCrate` at `(0, 0, 0)` → add **Challenge**. (You fill it in at 6.9.)
Put everything below under this root.

### 6.2 Static geometry (plain cubes, keep their colliders)
| Name | Object | Position | Rotation | Scale | Material |
|---|---|---|---|---|---|
| `Ground` | Cube | `(0, -0.5, 0)` | `(0,0,0)` | `(30, 1, 30)` | M_Concrete |
| `Platform` | Cube | `(0, 1.25, 9)` | `(0,0,0)` | `(10, 2.5, 6)` | M_Concrete |
| `Ramp` | Cube | `(-7.9, 1.1, 9)` | `(0, 0, 23)` | `(6.6, 0.3, 1.1)` | M_Steel |
| `Gantry_PostL` | Cube | `(-2.2, 2.75, 5.2)` | `(0,0,0)` | `(0.3, 5.5, 0.3)` | M_Steel |
| `Gantry_PostR` | Cube | `(2.2, 2.75, 5.2)` | `(0,0,0)` | `(0.3, 5.5, 0.3)` | M_Steel |
| `Gantry_Beam` | Cube | `(0, 5.6, 5.2)` | `(0,0,0)` | `(4.7, 0.3, 0.3)` | M_Steel |

The ramp is 1.1 m wide: players can walk up it, but the 1.4 m crate can't be dragged up it.

### 6.3 Pulleys (two)
For **each** pulley:
1. **Create Empty** `Pulley_L` at `(-1, 5.3, 5.2)` (second one: `Pulley_R` at `(1, 5.3, 5.2)`).
2. Add **Network Object**, then **Rope Pulley**.
3. Child **3D Object → Sphere** named `Wheel`, local Position `(0,0,0)`, Scale `(0.45, 0.45, 0.45)`,
   material `M_Socket`. **Remove its Sphere Collider.**
4. **Create Empty** `Pulley_L_Use` at `(-2.2, 1.0, 4.4)` (for the right one: `Pulley_R_Use` at `(2.2, 1.0, 4.4)`).
   This is where players stand to use the pulley (the post's base). Put it under the room root.
5. **Rope Pulley** fields: **Wheel** = leave empty (the pulley's own position is the wheel),
   **Interact Point** = `Pulley_L_Use`, **Indicator** = the `Wheel` sphere's Mesh Renderer, Max Ropes `2`.

### 6.4 Winch (the operable pulley)
1. **3D Object → Cylinder** `Winch` at `(3.6, 0.5, 3.0)`, Scale `(0.8, 0.5, 0.8)`, material `M_Socket`. Keep its collider.
2. Add **Network Object**, then **Rope Winch**. **Rope Attach Point** is added automatically.
   Defaults: Reel Speed 1.2 m/s, Max Reel Force 2600 N.

### 6.5 Anchors (tie-off points)
For each row: **3D Object → Cylinder**, material `M_Socket`, keep the collider, add **Network Object** then
**Rope Attach Point**.

| Name | Position | Scale |
|---|---|---|
| `Anchor_Ground_L` | `(-4, 0.45, 3.0)` | `(0.4, 0.45, 0.4)` |
| `Anchor_Ground_Back` | `(-4, 0.45, -1.5)` | `(0.4, 0.45, 0.4)` |
| `Anchor_Platform` | `(3.5, 2.95, 10)` | `(0.4, 0.45, 0.4)` |

> ⚠ Every anchor, pulley and winch needs **its own Network Object**. Unity will *not* always remind you
> (NGO only checks the whole room hierarchy). An anchor without one silently does nothing.

### 6.6 The crate (Load)
1. **Create Empty** `Crate` at `(0, 0.7, 3.5)`.
2. Add in this order: **Network Object**, **Network Rigidbody** (also adds Rigidbody + Network Transform),
   **Box Collider**, **Load**.
3. Configure:
   - **Rigidbody**: Mass `120`, Interpolate **Interpolate**, Collision Detection **Continuous Dynamic**.
   - **Box Collider**: Center `(0,0,0)`, Size `(1.4, 1.4, 1.4)`.
   - **Network Transform**: **Authority Mode = Server**, Position XYZ ✔, Rotation XYZ ✔, Scale ☐☐☐,
     **Use Quaternion Synchronization ✔**, Interpolate ✔.
   - **Load**: Display Name `Crate`, Archetype **Balanced Crate**.
     Then click the component's **⋮** menu → **Apply Archetype Defaults** (sets the damage values, mass 120).
4. Child **3D Object → Cube** `Mesh`, local Position `(0,0,0)`, Scale `(1.4, 1.4, 1.4)`, material `M_Crate`.
   **Remove its Box Collider.**
5. Sockets: for each row create a **3D Object → Sphere** as a child of `Crate`, Scale `(0.25, 0.25, 0.25)`,
   material `M_Socket`, **remove its Sphere Collider**, add **Rope Attach Point**.
   Do **not** add a Network Object to sockets; they use the crate's.

| Socket | Local position | Purpose |
|---|---|---|
| `Socket_TopL` | `(-0.55, 0.75, 0)` | balanced two-rope lift |
| `Socket_TopR` | `(0.55, 0.75, 0)` | balanced two-rope lift |
| `Socket_Front` | `(0, 0.2, 0.75)` | pull toward the platform |
| `Socket_Back` | `(0, 0.2, -0.75)` | drag / steady |
| `Socket_Left` | `(-0.75, 0.2, 0)` | drag / steady |
| `Socket_Right` | `(0.75, 0.2, 0)` | drag / steady |

### 6.7 Delivery zone
1. **3D Object → Cube** `DeliveryZone` at `(0, 3.5, 9.5)`, Scale `(3.5, 2, 3.5)`, material `M_Ghost`.
2. On its **Box Collider** tick **Is Trigger**.
3. Add **Delivery Zone** (defaults: hold 3 s, the cube itself is the "destination ghost").

### 6.8 Spawn points
Create 4 empties under the room root (Rotation `(0,0,0)` means they face the crate):
`Spawn_1 (-3, 0, -4)`, `Spawn_2 (-1, 0, -4)`, `Spawn_3 (1, 0, -4)`, `Spawn_4 (3, 0, -4)`.

### 6.9 Fill in the Challenge component (on `Challenge_01_LiftTheCrate`)
| Field | Value |
|---|---|
| Challenge Name | `Lift the Crate` |
| Objective | `Route ropes over the pulleys, lift the crate together and pull it onto the green zone.` |
| Load | `Crate` |
| Delivery Zone | `DeliveryZone` |
| Spawn Points | size 4 → `Spawn_1` … `Spawn_4` |
| Rope Budget | `3` |
| Rope Length | `12` |
| Par Time | `150` |
| Time Limit | `420` |
| Reset Time Penalty | `15` |
| Kill Height | `-5` |
| Show Tutorial Hints | ✔ |

### 6.10 Hook up and save
1. **GameSystems → Challenge Manager → Challenges**: size 1 → `Challenge_01_LiftTheCrate`.
   Auto Start On Host ✔ (default).
2. **Save the scene** (Ctrl+S). Netcode gives each in-scene Network Object its ID when the scene is saved.
3. **File → Build Profiles → Scene List**: make sure this scene is listed and ticked.

### 6.11 Extended course: stages 3–6 (about 10–15 min with two players)
Stages 1–2 are the room built above. The rest is generated by an editor tool, so nothing is placed by hand:

1. Open the Prototype scene (and exit Play Mode).
2. Menu **Human Crane → Level 1 → Build Extended Course** → **Build and save**.
   It adds everything under `Challenge_01_LiftTheCrate/Course_Stages3to6`, moves the **DeliveryZone** onto the new
   tower, sets the rules (**Rope Budget 4, Rope Length 16, Par 900 s, Time Limit 1800 s**), saves the scene and assigns
   Netcode IDs to the new anchors, pulleys and winches. The Console should say *"Extended Level 1 built and saved"*.
3. Running it again rebuilds the course from scratch. **Human Crane → Level 1 → Remove Extended Course** restores the
   original short challenge.

Fences keep the crate on the route (players can use the narrow 0.9 m gates: one in the north fence at x = 9, one in
the west fence onto the far side). Light-blue posts mark where to stand to use each new pulley; light-blue floor
arrows show the route. Every stage has a checkpoint, so a reset (hold Backspace) never sends the crate far back.

| # | Stage | Two players | One player |
|---|---|---|---|
| 1 | **Lift onto the Platform** *(existing)* | Both ropes over the two pulleys, walk away together. | Rope over a pulley → tie to the winch → reel in. |
| 2 | **Lift onto the upper tier** *(existing)* | Same with the second gantry. | Second winch. |
| 3 | **Lower Away**: off the tier's north edge into the North Yard | Rope from a top socket → route at the light-blue post on the tier's north edge → tie to the tier winch. One reels in (the crate is dragged off the edge and swings out under the pulley), then pays out (S) to lower it; the other steadies it with a second rope from the yard. | Same, winch only. |
| 4 | **The Corridor**: L-shaped corridor, then south | One pulls, one pushes. At the bend, route the pull rope over the **corner pulley** (light-blue post in leg 2) to drag it into the corner, take the rope off the pulley (E again), pull south. Steer around the red **spike strips** (damage). | Same, alone (the crate slides with one player; brace + W to haul). |
| 5 | **Over the Trench**: 3.5 m trench (the crate resets if it falls in) | Rope over the trench gantry pulley → tie to the trench winch. Player A reels the crate up to about head height. Player B crosses the **zig-zag footbridge**, ties a second rope to the hanging crate and pulls it over the far side while A pays out to set it down. | Do A's part, leave the winch, cross, attach the tag rope, pull the crate over the far side, **tie it to the far-side anchor**, go back and pay out. |
| 6 | **The Tower**: 4.5 m tower, finish in the green zone on top | Rope from the crate at the tower's east foot → walk it up the **ramp + plank** → route at the light-blue post → tie to the tower winch. A reels it up until it clears the top; B pulls it onto the tower with a second rope while A pays out. Drag it into the green zone and keep it still for 3 s. | Lift with the winch, pull the tag rope toward the **tower anchor** and tie it there, pay out, then drag it into the zone. |

Tuning: every position is a constant in `Scripts/Editor/Level1CourseBuilder.cs`; change it and rebuild.
Rebuilding the course recreates its pulleys and winches as placeholders: run **Use Low Poly Rigging Props** (6.12) again.

### 6.12 Low-poly rigging props (Assets/lowpoly_rigging_assets)
With the Prototype scene open (not in Play Mode): menu **Human Crane → Art → Use Low Poly Rigging Props**, then
**save the scene** (Ctrl+S). It replaces the placeholder props in the open scene:

| Placeholder | Becomes | Details |
|---|---|---|
| Winch cylinders | `SM_Winch` | Stands on the ground, cable turned toward the nearest pulley. The drum and motor gear turn as cable is reeled in or paid out. Ropes come out of the fairlead, where a small yellow rope socket now highlights. |
| Pulley spheres | `SM_Pulley_Double` (2-rope pulleys) / `SM_Pulley_Single` | Sheave axle on the rope's path point. Each sheave turns as its rope runs over it, and the block turns to line up with the rope. The old yellow ball only appears, pulsing, while you aim at the pulley. |
| Crate cube | `SM_Crate` | Scaled to the crate's collider (1.4 m), lifting sling hidden. Hits crack boards, harder hits knock boards out (they fly off and leave a dark gap); at 100% it bursts into boards, frame, braces and corner caps. |
| Rope ends | `SM_Hook` on **both ends** of every rope | On a crate socket the rope's hook goes through the socket's eye, crossed like two chain links (or over a plain sphere socket). In a worker's hands it dangles from the loose end behind the hands. On an anchor it catches round the post. None at a winch. |

**Socket models.** A crate socket can use any mesh instead of the yellow sphere. Example: put `SM_Hook` on its Mesh
Filter, so the socket's origin is the hook's eye, where ropes attach. A model socket keeps its own material colour and
only pulses toward white while you aim at it. Sphere/cube/cylinder sockets still change colour (yellow = free, rope
colour = in use).

Placeholders are only switched off; colliders, Network Objects and all gameplay components stay as they are, so
the physics and networking don't change. **Ctrl+Z** undoes it, and **Human Crane → Art → Remove Low Poly Rigging
Props** brings the placeholders back. Walls, ground, gantries and anchors stay as they are (the pack has no models
for them). `SM_HookBlock` and the plain `SM_Hook` are not used in the game yet.

### 6.13 Toon look (Unity Toon Shader)
Needs the **Unity Toon Shader** package (`com.unity.toonshader`). With the Prototype scene open (not in Play Mode):
menu **Human Crane → Art → Use Toon Shader**. A dialog lists what changed. If it says slots were switched, save the
scene (Ctrl+S).

| What | Becomes |
|---|---|
| Lit materials in `Assets/HumanCrane/Materials` used by the scene or the Player / Rope prefabs (concrete, steel, sockets, hazards, crate…) | Toon, converted in place: flat lit colour, a cool shadow tone and a darker deep-shadow tone with hard edges, and a thin rim light on the sunny side. Colours and textures are kept. The original files are copied to `Assets/HumanCrane/Materials/ToonBackup~` first (hidden in the Project window). |
| The low-poly props' palette (inside the FBX files) | A toon copy in `Assets/HumanCrane/Materials/Toon`. The FBX files are remapped to it, so props placed later (e.g. after rebuilding the course) are toon too. |
| Worker, crate boards and pieces, walkie-talkie (made at runtime) | Toon when the game starts. The worker gets an ink outline. |
| Guides (`M_Guide`), ghost zones (`M_Ghost`), ropes, text | Unchanged (unlit, see-through or lines). |

**Outlines** only go on things that are scaled about evenly (workers, props, sockets). Walls, floors and beams are
stretched cubes. The toon shader pushes its outline out in the object's own units, so on them it would be thick on
the long sides and thin on the short ones. They get the cel shading without an outline.

**Tints still work.** Player colours, crate damage and socket highlights change both the lit colour and the
shadow colours.

**Tuning.** **Human Crane → Art → Toon Style Settings** selects `Assets/HumanCrane/Resources/ToonStyleSettings`.
There you can change the shadow tints, where the shadow starts, edge softness, the rim light, and the outline colour and
thickness. Then run **Use Toon Shader** again. Scene materials update right away; runtime materials update on the next Play.
The look is strongest with one Directional Light that casts shadows.

**Undo.** **Human Crane → Art → Remove Toon Shader** restores the original material files, un-remaps the FBX files
and switches runtime materials back to URP Lit. Your settings are kept for next time. **Ctrl+Z does not undo Use Toon
Shader.** Rebuilding the course (6.11) keeps the toon look, because it reuses the existing `M_*.mat` files.

### 6.14 The Balcony Job: the human crane (new GDD, phases 1–3; reworked 12-03)
The new GDD (`Assets/Human_Crane_Complete_GDD.pdf`) turns the players into the crane. This is its first playable
in graybox: one street, two loads, and the rig with all four parts. It lives in its own scene, so the Prototype
scene and its rope course keep working. This section covers the rig and the parts; tip-overs, swapping parts and
the whole job are in 6.15, and what changed after the client's playtest is in 6.16.

**Build it (once, and again after changing the layout or updating the scripts):**
1. **Human Crane → Balcony Job → Build Graybox Scene**. It creates `Assets/Scenes/BalconyJob.unity` from the
   Prototype scene's NetworkManager, UI, camera, light and GameSystem. It then adds the street, the crane, the hook
   block, and the crate from the old course, with an orange hook ring on top. The scene is saved and opened.
2. **Human Crane → Character → Build Worker Animator Controllers** (adds the *Hang* state for the Hook).
3. Using the toon look? Run **Human Crane → Art → Use Toon Shader** again, for the new graybox materials.
4. Multiplayer Play Mode plays the scene that is open in the editor. To use it in a build, add `BalconyJob` to
   **File → Build Profiles → Scene List**.

**The crane** (the client's concept: "your friends ARE the crane"). Everything a crew could knock together in a
front garden:
- a **short wooden post** in a patch of dug-up lawn, wedged with stones;
- a **wooden beam** rocking on a pin on top: **3.6 m up, 4.4 m out front, 3 m back**, with a plank nailed on the
  back half to stand on and two sandbags tied under the back end;
- **climbing pegs** up the back of the post, rope grips on its left side, a **hand winch drum** on its right side;
- **one rope** from the drum, along the beam, over a small pulley at the tip, down to a small hook block.

There is no steel tower, ladder, yellow turntable or robot arm any more. It starts pointing at the road, with the
hook block lying on the lawn.

**The street:** a house with a **raised front balcony**: a deck 0.8 m up, 7.2 m wide, behind a 0.4 m railing, with
steps in the middle and two big green delivery zones. A flatbed truck (bed 0.8 m up) with the crate and the glass
cabinet on it, about 4 m from the post. A parked car in the swing path the short way round, a garden fence the
long way round.

**Why the balcony is low.** The Hook player hangs between the rope and the load, and that uses up about 1.5–2 m of
the lift (harness to feet, then the load below the hands). With a beam about 3 m up, as the client asked, a load
can't get over a second-floor railing; that would need a beam about 8 m up, which is the tower the client didn't
want. So the balcony is a raised deck at porch height. With the beam level and the rope reeled fully in, the
crate clears the railing by about 0.3 m but the car's roof only just; leaning the beam back (the Counterweight
walks back) lifts the tip, about 0.9 m at half a gauge back heavy. The tall cabinet needs that lean.

**The parts.** Walk up to a part and press **E** to take it. Hold **R**, or press **E** again, to get off.

| Part | Where you take it | Controls |
|---|---|---|
| **Counterweight** | the climbing pegs at the back of the post | **W / S** walk the plank (**Shift** run), **C / Left Ctrl** crouch = 25 % heavier, **Space** hop = weightless for 0.3 s |
| **Pivot** | hug the post (its left side) | **A / D** turn the crane, hold **Right Mouse** to brace (lock it) |
| **Winch** | the drum on the post (its right side) | **W / S** or **mouse wheel** raise / lower the hook |
| **Hook** | the hook block on the rope | **WASD** walk (rope slack) / swing (hanging), **Space** push off a wall, **E** grab / let go of the load, **Tab** views |

Gamepad: X take a part, hold B get off, LT brace, R3 crouch, **RT / LT raise / lower**, Y next view.

**Parts nobody plays** are merged into a teammate's part:
- **Pivot** → the Counterweight (**A / D**, Right Mouse), else the Winch.
- **Winch** → the Hook (**mouse wheel** or triggers), else the Pivot, else the Counterweight.
- **The Counterweight is never automated.** With nobody on the back end, a hanging Hook alone reads yellow and any
  load tips the crane. The HUD warns about it.

**Two players** (the GDD's baseline): A is Counterweight + Pivot, B is Hook + Winch. A third player takes the Winch;
with four, every part is separate.

**Solo** (the GDD's tripod mode comes in phase 7; this keeps one player playable until then): climb the pegs as the
Counterweight. You also turn (**A / D**) and run the winch (**mouse wheel** / triggers, as W / S walk the plank).
With no Hook player, the **hook block** does the hooking: turn and lower it onto a load's orange ring, press **E**
(*[E] Hook the crate*), reel in, walk back to balance, turn to the balcony, lower it in and press **E** to unhook.
While you use the hook block, E hooks instead of getting off: hold **R** to get off.

**Balance.** The gauge at the top of the screen, also shown on a short mast above the pivot, runs from back heavy
to front heavy. It is green in the middle, yellow from 50 % and red beyond 80 %.
- **Front side:** the rope's real pull at the tip counts. A load only weighs once it hangs on the rope, and a
  swinging load pulls harder.
- **Back side:** the Counterweight's weight times their distance behind the pivot, plus the sandbags (they balance
  a bare hook, nothing more).
- **Tilt:** the beam tilts toward the heavy side, up to 25°. Front heavy dips the tip (and the load); back heavy
  raises it.
- **Rough numbers** (the Counterweight's distance behind the pivot for a level beam): the Hook alone about 1 m; the
  Hook plus the crate about 2.2 m (1.8 m crouched); the Hook plus the cabinet about 1.8 m; solo, the hook block plus
  the crate about 1 m. With nothing hanging on the rope, walking more than about 1 m back tips it backwards.
- Red for 1.5 s and the crane goes over (6.15).

**A lift, two players:**
1. A climbs the pegs (Counterweight). B clips in at the hook block (Hook).
2. A turns the crane (A/D) toward the truck; the rope drags B along.
3. B grabs the crate's orange ring (E) from beside the truck bed. The crate hangs from B's hands, in front of B's
   legs.
4. B scrolls up to reel in: B is lifted first, then the crate. A walks back as the gauge goes front heavy.
5. A turns the crane round to the balcony: over the car (short way, lift high) or over the fence (long way). Don't
   touch either.
6. B lowers the crate over the railing into the left zone, sets it down and lets go (E).

Two seconds in the green zone (2.5 s for the cabinet) and the lift is delivered. Then the glass cabinet (6.15).

**Cameras.** Off the rig you have the normal over-the-shoulder view. On the Counterweight, Pivot or Winch you get
a side view of the whole crane: it follows the beam, the mouse swings it round and the wheel zooms. The Hook gets
a steady camera that never rolls and only tilts 4–32° down, so the horizon stays in view. It looks a little past
you toward the target (the load to pick up, or the green zone once a load is on), turning slowly toward it. The
mouse looks around; two seconds after you let go it swings back. **No crane view zooms by itself:** each keeps its
distance (it looks through a wall behind it instead of jumping in), and only the wheel zooms, eased. Scrolling is
read as wheel notches, at most one every 0.15 s, so a trackpad's smooth scroll and its glide can't run the zoom or
the winch away (**Wheel Notch Interval / Amount**, on the `[LocalInput]` object in Play mode).
**Tab** steps through your part's views: Hook → wide (side) → spotter; Winch → side → spotter (6.15).

**Tuning** (all on the **CraneRig** object, with tooltips):

| Setting | What it changes |
|---|---|
| Tolerance, Tip Pull Share, Counterweight Mass, Sandbag Moment | How strict the balance is |
| Max Tilt, Tilt Frequency | How the beam moves |
| Max Turn Speed, Brace Hold, Yaw Inertia | How hard a swinging load drags the crane round |
| Reel In / Pay Out Speed, Min / Max Rope Length | The winch |
| Hold Height, Hold Reach, Grab Range, Sling Length | Where the Hook holds a load, and how close they must be to grab it |
| Hook Block Grab Range | How close the hook block must be to a ring to hook it (no Hook player) |
| Red Cooldown Rate | How fast the red timer runs down again (lower = swings that keep touching red add up) |

Hook camera: **Hook View Distance / Max Distance**, **Hook Look Ahead**, **Hook Pitch Min / Max / Start**, **Hook
Recenter Delay**, and **Rig Zoom Sharpness** (how fast any crane view eases to a new zoom), on the camera's **Third
Person Camera**. Swing strength and push-off are on the Player prefab: **Hook Swing Force**,
**Hook Push Off Speed**. **F2** shows the live numbers: gauge, tilt, both turning forces, the sandbags, where the
Counterweight stands and where they'd balance, rope length and pull.

### 6.15 The Balcony Job: tip-overs, swapping parts and the whole job (phases 4–5)
Same scene, same menu: run **Human Crane → Balcony Job → Build Graybox Scene** again after updating the scripts
(it rebuilds the scene with the glass cabinet, the fence and the two zones). Then
**Human Crane → Character → Build Worker Animator Controllers** and, for the toon look, **Use Toon Shader** again
(the cabinet glass is see-through, so the toon conversion leaves it as it is).

The cabinet glass is a flat, unlit tint. The first version was shiny and flared into a white glare next to the
crate. **Human Crane → Balcony Job → Refresh Graybox Materials** fixes an existing scene without rebuilding it.
On the Mac the glare came back with the unlit glass (playtest 12-03): a few broken pixels (NaN / infinitely
bright) by the cabinet, which bloom spreads over a third of the screen; they vanish once a load is touched. In Play
mode the camera now guards against it (Main Camera → Third Person Camera → *Picture safety*: **Stop Broken Pixels**
on, **Bloom Clamp** 4). The guard does not run outside Play mode, so the glare can still show there. To hide it
there too, tick **Clamp** under Bloom on the Global Volume and set it to 4.

**The job, start to finish** (GDD "First playable: the Balcony Job"):
1. **Crew up.** The HUD says *Climb on to choose your parts*. The clock starts when the first worker takes a part.
2. **Lift 1: the crate** → the **left** green zone on the balcony.
3. **Lift 2: the glass cabinet** (FRAGILE) → the **right** zone, beside the crate. The delivered crate stays where
   it was set down (frozen) and can't be picked up again; only the current lift's load can be grabbed. Each
   delivered lift is a checkpoint: a later tip-over or reset goes back to the start of the current lift.
4. **Results:** grade, score, time, damage per load, tip-overs, hits on protected things, resets, teamwork, and
   *who was standing where* for every tip-over.

The job has a **10 minute** limit (par 6 min).

**Ways to fail:**
- **Three tip-overs.** The crew is fired: the crash plays, a sad trombone, *FIRED!*
- **The glass cabinet shatters.** It breaks at 100% damage.
- **Time is up.**

The crate does **not** break in this job (the GDD rule: damage only costs points). Only fragile loads break.
That's the Challenge's **Only Fragile Loads Break** switch; turn it off for the old "everything breaks" rule.

**Tip-over** (on the CraneRig, header *Tip-over*). The gauge red for **1.5 s** (the bar under the gauge fills and
the warning beeps speed up) and the crane goes over:
- **The beam:** falls like a seesaw toward the heavy side until that end hits the ground (about 52° front down,
  68° back down), bounces and lies there.
- **The crew:** everyone on it is launched, windmilling and tumbling. The Counterweight flies highest when the
  back end whips up. The Pivot and Winch are knocked off the post. The Hook drops, or is yanked up.
- **The load:** drops off the hook and takes **15%** damage. Its fall does no more damage.
- **On screen:** a *TIP-OVER 1/3* stamp, a comic crash, and one of the hard hats under the gauge (*TIP-OVERS
  LEFT*) pops off and goes grey.
- **After 4 s:** the crane stands up again pointing at the load, the load is back at the start of the lift, and
  everyone is back on their part. The Hook player stands beside the load. There are 2 s of grace before it can
  go over again.

**Swap parts (F / D-pad right)**, between lifts (nothing on the hook). Everyone moves on to the next part the crew
holds: with two players, Counterweight ↔ Hook, so A and B swap jobs and places. Alone, you hop between the
Counterweight and the Hook (as the Hook alone nobody holds the back end, so any load tips it: lift solo as the
Counterweight with the hook block, 6.14). After each lift the HUD suggests it.

**Spotter view (Tab)** for whoever runs the winch: the Winch, the Hook in two-player mode (the winch is merged
into the Hook), or the Counterweight when playing solo. It shows the drop zone from above, from the crane's side. While a load hangs on the hook,
a line drops from it to where it would land: **green** over the zone, **red** if not, with the height to go.

**Protected things:** hitting the **parked car** costs 150 points and the **garden fence** 75. The car honks and
flashes red and everyone sees *You hit the client's car! −150*. One crash counts once (2 s cooldown). It's the
*Protected Object* component on each: name, penalty, cooldown.

**Feedback:**
- **The beam groans** louder and higher as the gauge leaves the green.
- **Warning beeps:** soft and slow in the yellow, fast and rising in the red.
- **The glass cabinet** clinks and cracks where it is hit, and shatters with a crash.

**Tuning for the playtest:**
- **Tip-overs:** **Red Time To Tip**, **Tip Over Angle**, **Tip Reset Time**, **Tip Over Load Damage** (CraneRig);
  **Max Tip Overs** (Challenge); **Tip Over Penalty** (ChallengeManager).
- **How easily it goes red:** **Tolerance** (CraneRig). Higher is more forgiving.
- **The cabinet:** **Safe Impact Speed** 1.6 m/s, **Damage Per Impact Speed** 22 (on the Glass Cabinet's Load).
- **The crate:** **Safe Impact Speed** 2.5 m/s, **Damage Per Impact Speed** 8, not fragile (on the Crate's Load).
- **Delivery:** **Required Hold Time**, **Max Settle Speed**, **Forgiving** (on each Delivery Zone).

### 6.16 Client feedback 12-03: the crew IS the crane
The client's first playtest of the Balcony Job said the core idea was missing: it looked like players riding a
steel tower crane. These are the changes, by the client's numbering. Rebuild the scene after updating the scripts
(6.14, "Build it"), then run Build Worker Animator Controllers and, for the toon look, Use Toon Shader.

1. **The rig is the concept now:** a short wooden post, a beam 3.6 m up, one rope, and the players' bodies as the
   parts (6.14). The yellow turntable, the ladder, the steel tower and the robot arm are gone. The Counterweight is
   always a player standing on the beam.
2. **Balance tension.** Nothing balances for you any more: the sandbags only cancel a bare hook, so a hanging Hook
   needs the Counterweight about 1 m back and the Hook plus the crate about 2.2 m back. Walking, crouching, hopping
   and a swinging load all move the gauge; too far either way goes red. The red timer now runs down only as fast as
   it fills (**Red Cooldown Rate** 1), so a load that keeps swinging into the red adds up.
3. **Tip-over meter and strikes are visible.** Under the gauge: *TIP-OVERS LEFT* with three hard hats (the newest
   lost one pops off), the red countdown bar, and a blinking warning when nobody stands on the back end. The seesaw
   tip and the launch are in 6.15; on the short beam it stops where the end hits the ground (about 52° at the front).
4. **Delivery is easier.** Two big zones on a low balcony: the crate's zone is 2.9 × 2 × 1.9 m and needs 2 s, the
   cabinet's 2.6 × 2 × 1.8 m and 2.5 s. They are **forgiving**: a load that wobbles a little inside only slows the
   count down instead of starting it over (DeliveryZone → **Forgiving**).
5. **Damage feedback.** Every hit on a load pops up where it happened: *thud* / *CRUNCH!* on the crate, *clink* /
   *CRACK!* on the glass, with the percentage. The panel at the top left shows the current load's damage bar, and a
   hard hit on a fragile load warns *The glass cabinet cracked! Gently!*. The crate was wrongly marked FRAGILE (an
   old Prototype setting); it now dents and costs points but doesn't fail the job. A drop of more than about 0.3 m
   (2.5 m/s) damages it.
6. **Camera while hanging.** The Hook camera never rolls and only tilts 4–32° down, so it can't look at the sky or
   straight down. It keeps the hook and the target (the load, or the zone once a load is on) in frame (6.14,
   "Cameras").
7. **Prompt labels.** The crane's part labels only show while you're off the rig. The one you're aiming at hides
   and its *[E] Take the …* prompt sits at a fixed spot on screen. Labels that would overlap stack.
8. **Less text.** Your part's full controls card shows for 10 s after you take a part, then folds to one line
   (*F1: controls*). The objective sentence shows for 12 s at the start and at each new lift. **F1** brings both
   back.
9. **The load hangs from the Hook's hands,** 0.7 m in front of them at waist height (CraneRig → **Hold Height**,
   **Hold Reach**). The Hook keeps facing it, both hands reach down to the strap, and the rope moves to their
   harness while they hold a load, so they can no longer end up standing on the crate.

**Solo is playable** (6.14, "Solo"): climb on as the Counterweight, turn and winch yourself, and hook loads with the
hook block (E).

### 6.17 Recording a demo video (F9: the scripted demo run)
For a gameplay video without playing it by hand (the client asked for one; a trackpad is too fiddly for a clean
run). **F9** plays the solo lift by itself through the normal controls, as if keys were pressed, so everything on
screen is the real game. It takes about a minute:
1. a fresh job, a look at the crane, a walk round to the pegs, *[E] Take the COUNTERWEIGHT*;
2. raise the hook block, turn to the truck, lower onto the crate's ring, *[E] Hook the crate*;
3. reel in while walking back to balance, swing past the car to the balcony, lower into the green zone: *LIFT 1 DONE*;
4. hook the glass cabinet, lift it, then run to the back end: red, tip-over, a hard hat lost, the cabinet cracks;
   the crane stands itself up.

**To record** (keyboard and a few trackpad clicks):
1. Open `BalconyJob.unity`. Set the Game view to **1920×1080**, and in its toolbar set the play dropdown (*Play
   Focused*) to **Play Maximized**.
2. Press **Play**, type a name, **Host** alone (no one else joined; Multiplayer Play Mode players off).
3. **Cmd+Shift+5** → *Record Entire Screen* (or *Record Selected Portion* around the Game view) → **Record**.
4. Click into the Game view once, then press **F9**. Don't touch anything: your keys and trackpad are ignored while
   it drives (Esc still opens the menu; F9 stops it).
5. When the toast says *Demo run finished*, stop the recording (the stop button in the menu bar, or
   **Cmd+Ctrl+Esc**). The video is saved on the Desktop.

If a step takes far too long (something changed in the scene or the tuning), it stops and the toast says which step.
F9 again starts over from a fresh job. Tell the client it is an automated run of the real game. Tuning: the
`[DemoPilot]` object in Play mode (lean while carrying, carry height, timeouts).

---

## 7. Test it

### 7.1 Solo smoke test
Press **Play** → type **your name** → click **HOST A GAME** (or *Same-PC test → Host* offline). Without a name, the
menu says "Type your name first". You should spawn on a spawn point, the HUD shows "1/1 Lift the Crate",
and the tutorial banner appears at the top.
- Walk to the crate, aim at a yellow socket, press **E**: a rope in your color connects you to the crate.
- Walk away: the rope goes from pale (slack) to taut and the crate gets dragged.
- Hold **Right Mouse** to brace (and **W** to wind the rope in hand over hand). Hold **R** to release.
  Hold **Left Shift** to run.
- Solo, be a **human winch**: attach a rope to a top socket, route it over a pulley (E at the post base), then walk
  away from the pulley. You lean into the rope and the crate rises slowly.
  Or use the **winch**: tie the rope to the winch (E on the winch), then E on the winch again with empty hands → hold **W**.

### 7.2 Multiplayer in the editor (Multiplayer Play Mode)
1. **Window → Multiplayer → Multiplayer Play Mode**. Enable **Player 2** (and 3/4 if you like). The first time,
   wait for the virtual players to finish setting up.
2. Press **Play**. Each virtual player gets its own window.
3. Main editor: **Same-PC test → Host**. Each other window: **Same-PC test → Join** (no internet needed).
   All windows on one PC share the saved name, so type a different name in each window (if you don't, the host
   names the copies "Sam 2", "Sam 3"…).
   Room codes work here too: **HOST A GAME** in the main editor, **Esc → Copy** the code, then **Paste → JOIN**
   in the other windows.
4. Click inside a window to control that player. **Esc** frees the mouse.

### 7.3 Online multiplayer with room codes (any network, any city)
**One-time setup (project owner):**
1. The project must be linked to Unity Cloud: **Edit → Project Settings → Services** shows the organization and
   project. (This project is already linked.)
2. Turn on **Relay** for that project at **cloud.unity.com** → your project → **Relay** (Multiplayer section) →
   enable / *Get started*. Relay has a free tier, and a few test players are well within it. If you skip this, *Host a
   game* says "Relay isn't enabled for this game's Unity project".

**Playing:**
1. **File → Build Profiles → Build And Run** (Windows) and send the *same* build to everyone. A different build
   (e.g. one made before a level change) gets rejected when joining.
2. Host: **HOST A GAME**. The room code appears in the bottom-right corner and in the **Esc** menu (with **Copy**).
3. Friends: type or **Paste** the code → **JOIN** (Enter works too). Up to 4 players.
4. The code stays valid while the host's game is open. If the host stops hosting, host again and share the new code.

No IP addresses, port forwarding, VPN or firewall rules are needed: every player only connects *out* to Unity's
relay server. (If you added the old `Human Crane host (UDP 7777)` firewall rule, it's no longer needed:
`Remove-NetFirewallRule -DisplayName "Human Crane host (UDP 7777)"` in an administrator PowerShell.)

### 7.4 What to check (mirrors GDD 13 "Success criteria")
- [ ] Two players lift the crate together via the two pulleys and deliver it, repeatedly, in host/client tests.
- [ ] Human winch: one player routes a rope over a pulley and walks away: the crate rises slowly (about 1.3 m/s).
      With two players on two ropes it rises much faster. On a heavier load the hauler sees "TOO HEAVY to haul alone!".
- [ ] Ropes bend around walls: pull a rope around a wall corner, over a fence or over the trench lip. The rope
      wraps the edge instead of passing through, slides along it when you walk sideways, and lets go when you walk
      back. The crate is pulled toward the edge the rope bends over.
- [ ] Visible damage: there is no damage bar. Drop the crate from about 3 m: the boards on the side that hit crack
      and bend inward with splinters; another hard hit there knocks boards off (the dark inside shows). Dragging
      over spike strips chews up the bottom boards.
- [ ] Breaking: keep damaging the crate: at 100% it bursts into boards with a crunch, "Crate broke apart!", its
      ropes drop and the challenge fails. **Retry** brings back a whole crate; the pieces disappear.
- [ ] Rope colors match player colors. Slack / taut / overload is readable without explanation.
- [ ] Overloading a rope (e.g. winch reeling against a snagged crate) flashes red, then snaps after ~1.5 s.
- [ ] A player holding a rope gets dragged when the load swings or drops. Bracing resists it.
- [ ] Hold Backspace resets the crate to its checkpoint with a +15 s penalty and no full restart.
- [ ] Delivering shows the end screen (time, damage, breaks, resets, teamwork, grade). Host can Retry.
- [ ] Join mid-challenge works; leaving drops that player's rope.
- [ ] Camera: over the right shoulder, ~3.4 m behind; mouse turns it freely around the worker; the wheel zooms;
      backing into a wall pulls it in without clipping through, and it eases back out.
- [ ] Low-poly props (6.12): winch drum turns while reeling (W/S); the rope leaves the winch at the fairlead; pulley
      sheaves turn as rope runs over them and the block turns toward the rope; a hook sits on each crate socket in use;
      crate boards crack, then fly out leaving dark gaps; at 100% the crate bursts into pack-coloured pieces.
- [ ] Character: the worker walks (W), runs with **Left Shift**, strafes / walks backward with matching animations,
      jumps, falls and lands. Feet don't slide noticeably at walk or run speed.
- [ ] Rope in hand: with a slack rope the worker carries it in the right hand at the side. When it goes taut, the
      worker turns to the load, grips the rope with both hands in front of the chest (the rope ends in the hand with a
      short tail hanging out behind), leans back and walks backward to haul. Over a pulley the hands follow the rope up.
- [ ] Winch: both hands turn the crank while reeling (W/S); the crank almost stops when the winch stalls.
- [ ] Walkie-talkie (hold T): the left hand brings it from the hip to the mouth (stays on the hip while both hands are on a rope).
- [ ] Hand winding: attach a rope, hold **Right Mouse + W**: hand over hand, the slack comes in quickly, then the crate is dragged slowly.
      Left Shift no longer braces (it runs).
      Over a pulley, one worker's haul stalls ("TOO HEAVY") before the crate leaves the ground; two workers hauling lift it.
      **Shift + S** pays the rope out again (lowers a hanging load).
- [ ] Voice: two players near each other hear each other in 3D; walking 25 m apart fades the voice out.
      A wall between you muffles it.
- [ ] Walkie-talkie: hold **T** far apart: the other player hears you with a radio sound, a squelch at the end,
      sees "RADIO" + your name on the left, and your walkie is raised to your mouth with a red LED.
- [ ] Esc menu → Sound panel: the mic level bar moves; **Mic test** plays your own voice back.
- [ ] Names: each player's typed name shows above their head, in the Esc player list, on the rope panel and on pings.
      Two players with the same name become "Sam" and "Sam 2". The name is pre-filled next time.
- [ ] Sound balance: voices (default 150%) are clearly louder than the rope creak / hand-winding rasp; game sounds dip
      while a teammate talks. **Voice volume** goes up to 200%, **Game sounds** down to 0%.
- [ ] Respawn: jump off the edge of the map. About a second later you're back near where you jumped, the camera cuts
      to you, and "You fell off. Back on solid ground." appears (teammates see "Sam fell off and respawned"). Holding a
      rope when you fall drops it; the crate stays where it is.
- [ ] Extended Level 1 (6.11): two players reach the tower's green zone in roughly 10–15 minutes; one player can also
      finish it; "Checkpoint reached" appears after each stage; the crate can't be dragged around a stage.

### 7.5 What to check: the Balcony Job crane (6.14)
Open `BalconyJob.unity`. Use Multiplayer Play Mode with Player 2 for the two-player checks.

**The rig (phase 1, reworked 12-03).** The GDD gate: host and client agree on tilt and load position, with no jitter.
- [ ] The crane is a short wooden post with a wooden beam on top (about 3.6 m up), climbing pegs, a winch drum on
      the post and one rope to a small hook block. No tower, ladder, yellow turntable or robot arm anywhere.
- [ ] The rope runs from the drum up the post, along the top of the beam, over the tip pulley and down.
- [ ] Two windows: the beam's tilt and turn, the rope and the crate look the same in both. Nothing shakes with the
      rope paid fully out (5 m) or while the crate swings.

**Counterweight + Pivot (phase 2).**
- [ ] E at the pegs puts you on the back plank, just behind the post. W / S walks the plank (Shift runs), and the
      side camera shows the whole crane.
- [ ] With nothing on the rope, walking back makes the gauge go back heavy and the beam tilt back (tip up). About
      1 m back it goes red; stay there 1.5 s and it tips over backwards.
- [ ] Crouching (C) and hopping (Space) visibly change the gauge. Hopping briefly drops your weight to zero.
- [ ] Alone on the Counterweight, A / D turns the crane. The rope drags a Hook player standing on the ground along.
- [ ] Right Mouse brace stops the turn. A crate swinging hard can still drag the crane round slowly.
- [ ] A second player hugging the post takes over turning. The Counterweight's A / D then does nothing.
- [ ] Hold R climbs down: you're at the foot of the pegs with the normal camera.

**Hook + Winch (phase 3).**
- [ ] E at the hook block clips you in; the block disappears into your hands. With a slack rope you can walk around
      under the tip.
- [ ] Scrolling up (the merged winch) lifts you. You hang with both hands on the rope and your legs dangling (after
      rebuilding the animator). The gauge leans front heavy until the Counterweight walks back about 1 m.
- [ ] WASD swings you. Space next to the house wall, the balcony or the truck pushes you off.
- [ ] E within reach of the crate's orange ring grabs it: an orange strap runs from your hands down to the ring.
      Reeling in lifts you first, then the crate, which hangs in front of your legs, never under your feet. You
      keep facing it, and the rope moves to your back.
- [ ] Lower the crate over the balcony railing into the green zone and let go (E). After 2 seconds: DELIVERED.
- [ ] A third player at the drum takes over the winch (W / S or the wheel). The Hook's wheel then zooms its camera.
- [ ] Hold R unclips you: you drop, the hook block reappears on the rope, and a held crate stays on the rope.
- [ ] Backspace resets the crate to the truck and lets go of it. Retry on the end screen resets the whole crane.

### 7.6 What to check: tip-overs and the whole job (6.15)
**Tip-over and two-player feel (phase 4).** The GDD gate: in a two-player test, tip-overs get unprompted laughs and
both players want to swap.
- [ ] Climb on as the Counterweight with an empty hook and walk back (about 1 m). The gauge goes red and the beeps
      speed up. After 1.5 s the beam slams down at the back, you're thrown off and the stamp says *TIP-OVER 1/3*.
- [ ] Hook plus crate with the Counterweight near the pivot: the beam goes over front first. The Counterweight is
      catapulted up and flips, and the crate drops (it loses about 15%, no more for the fall).
- [ ] In both windows: the crash, the stamp, one hard hat under the gauge popping off and greying, and *Back on in 3*. After 4 s the crane
      is up, pointing at the crate on the truck, and both players are back on their parts.
- [ ] Right after the reset it can't go over again for 2 s.
- [ ] The beam creaks louder the further the gauge is off-centre. Soft beeps in the yellow, fast rising beeps in
      the red.
- [ ] F with nothing on the hook: A and B swap places and parts (toast *you are the HOOK now*). F with a load on the
      hook: *Swap parts between lifts*.
- [ ] Alone: F hops you between the Counterweight and the Hook.

**The Balcony Job (phase 5).**
- [ ] Start: *Climb on to choose your parts* and the clock at 00:00. It starts on the first E at a part
      (*the clock is running*).
- [ ] Deliver the crate in the left zone: *LIFT 1 DONE! Next: the glass cabinet*. The crate stays put and can't be
      grabbed, and only the right zone shows.
- [ ] The cabinet: tap it against the truck or the railing. It clinks and cracks appear on the glass near the hit.
      Bang it hard (or tip over three times with it on the hook): it shatters, *Glass Cabinet shattered!*, FAILED.
- [ ] Swing the crate into the parked car: honk, the car flashes, *You hit the client's car! −150*. The fence: −75.
- [ ] As the Winch, the Hook in two-player mode, or solo on the Counterweight, Tab to the spotter view. The drop line goes green over the
      zone, with the height to go.
- [ ] Deliver both: *JOB DONE!* with the grade, damage per load, tip-overs, protected hits and who stood where.
- [ ] Three tip-overs: the third crash, then *FIRED!* with the sad trombone. The crane stays down until Retry.
- [ ] Let the 10 minutes run out: *Time ran out.*
- [ ] Retry resets everything: both loads on the truck, the hats back, the clock waiting for the crew.

### 7.7 What to check: client feedback 12-03 (6.16)
Rebuild the scene first (6.14, "Build it"). Numbers follow the client's list.
- [ ] **1. Concept:** a short wooden post, a beam about 3.6 m up, one rope; players stand on, hug, crank and hang
      from it. No robot arm or *AUTO* anywhere, even with nobody on the back end.
- [ ] **2. Tension:** two players, Hook plus crate. The gauge doesn't stay *BALANCED* by itself: it leans front heavy
      as the crate lifts, the Counterweight has to walk back about 2 m, and swinging the crate pushes it yellow.
      Overdo either and it goes red; 1.5 s of red tips it.
- [ ] **3. Tip-over meter:** under the gauge, *TIP-OVERS LEFT* with three hard hats; one pops off at each tip-over.
      The seesaw tip throws the crew. Three and you're FIRED.
- [ ] **4. Delivery:** lower the crate into the left zone and let it wobble a little: the delivery bar slows down
      but doesn't restart. Settled for 2 s: DELIVERED. Time the first delivery; it should take well under the
      clock.
- [ ] **5. Damage:** drop the crate from about 1 m: a *CRUNCH! −N%* pops up where it hit and the top-left panel's
      damage bar fills. The crate no longer says FRAGILE. Tap the cabinet: *clink*; hit it hard: *CRACK!* plus a
      warning.
- [ ] **6. Camera:** hang as the Hook and swing hard, and move the mouse up and down to its limits: the view never
      rolls, never looks at the sky or straight down, and keeps you plus the crate (or, once it is on, the green
      zone) in frame. Let go of the mouse: after 2 s it swings back to that view.
- [ ] **Camera zoom (playtest 12-03):** in every crane view (side, Hook, spotter) the distance stays put while the
      crane turns, the hook swings or a load moves, even when the side view passes behind the house, the truck or a
      tree. Only scrolling zooms it, in smooth steps. On a trackpad, a flick zooms a few steps and stops.
- [ ] **7. Labels:** walk around the post. The part labels never sit on top of each other, the one you aim at hides,
      and its *[E] Take the …* prompt shows at a fixed spot on screen. On the rig there are no part labels.
- [ ] **8. Text:** take a part: the full controls card shows for about 10 s, then folds to one line. The objective
      sentence shows for about 12 s, then goes. F1 brings them back.
- [ ] **9. Hook pose:** with the crate on, the Hook hangs from the rope by the back, holds the strap in front, and
      the crate hangs in front of their legs. Landing it on the balcony never leaves the Hook standing on it.
- [ ] **No glare (playtest 12-03):** press Play and look at the truck before touching anything. There is no big
      white glow around the glass cabinet or the crate. (Outside Play mode it can still show; see 6.15.)
- [ ] **Demo run (6.17):** host alone, press F9. It runs to *Demo run finished* in about a minute without stopping
      early: crate delivered (*LIFT 1 DONE*), cabinet hooked, tip-over, crane back up. Your keys do nothing meanwhile;
      F9 stops it and hands the controls back.
- [ ] **Solo:** host alone, climb the pegs. Turn with A / D, lower the hook block onto the crate's ring with the
      wheel, E (*[E] Hook the crate*), reel in while walking back, turn to the balcony, lower it into the zone, E to
      unhook. The lift is delivered. Hold R gets you off.

---

## 8. Controls

| Action | Keyboard / Mouse | Gamepad |
|---|---|---|
| Move (walk) / Camera / Zoom | WASD / Mouse / Wheel | Left stick / Right stick |
| Run | **hold Left Shift** | click the left stick (runs until you stop) |
| Attach rope, tie off, take a rope end, route over pulley, operate winch | **E** | X |
| Release (drop/remove) a rope (hold) | **hold R** | hold B |
| Brace (hold position, resist pull) | **hold Right Mouse** | LT |
| Hand winding: wind rope in / pay out (while bracing with a rope in hand) | **Right Mouse + W / S** | LT + left stick |
| Jump (also leaves a winch) | Space | A |
| Winch reel in / pay out (while operating) | W / S | Left stick |
| Ping a spot for your team | Q or Middle Mouse | RB |
| Reset load to checkpoint (hold) | hold Backspace | hold Select |
| Walkie-talkie (whole team hears you) | **hold T** | hold LB |
| Push-to-talk (only if chosen in the Esc menu; default is open mic) | hold V | hold D-pad down |
| Mute / unmute microphone | M | D-pad up |
| Menu + mouse cursor + sound / voice settings | Esc | Start |
| Controls help (on the crane: also your part's card again) | F1 | — |
| **Crane:** take / leave a part | E / hold R | X / hold B |
| **Crane:** hook / unhook a load with the hook block (no Hook player; you run the winch, e.g. solo) | E | X |
| **Crane:** crouch (Counterweight) | C or Left Ctrl | click the right stick |
| **Crane:** raise / lower the hook (when you run the winch from another part, e.g. the Hook or solo) | mouse wheel | RT / LT |
| **Crane:** next camera view (wide, spotter) | Tab | Y |
| **Crane:** swap parts with the crew (between lifts) | F | D-pad right |
| **Crane:** rig numbers | F2 | — |
| Scripted demo run, for recording (host alone, Balcony Job) | F9 (again: stop) | — |

**Rope rules:** a rope runs from what you attached it to into your hands (your harness).
Pressing **E** on a free socket or anchor while holding a rope **ties it off** there; the slack is taken in, so
the load stays put. **E** on an occupied anchor with empty hands **takes that rope end**. **E** at a pulley post
while holding a rope **routes it over the pulley** (E again removes it). Ropes bend over walls and edges like a
real rope (with no friction, like a pulley), so you can also drag a load around a corner or haul it up over a
ledge. Walk the rope back around to free it.

---

## 9. The other four GDD challenges (recipes)

Build each one as another room root with a **Challenge** component, placed somewhere else in the same scene
(e.g. 40 m apart). Then add it to **Challenge Manager → Challenges**. The host switches rooms in the **Esc menu**.
Build loads exactly like the crate (root with NetworkObject + NetworkRigidbody + collider + Load, child mesh
without collider, socket spheres without colliders).

**2. The Long Beam** (counter-rotation, team positioning). Root at `(40, 0, 0)`.
A wall across the room with a **2.2 m wide doorway** (two wall cubes + a lintel).
Beam: root collider Size `(6, 0.4, 0.4)`, mesh cube scale `(6, 0.4, 0.4)`, Load archetype **Long Beam** →
Apply Archetype Defaults (150 kg). Sockets at `(-2.9, 0.25, 0)`, `(0, 0.25, 0)`, `(2.9, 0.25, 0)`.
Start it parallel to the wall. Put the delivery zone (4 × 2 × 8) behind the door.
Optional: **Use Custom Center Of Mass** `(1.2, 0, 0)` makes it awkward. Budget 3, rope length 8.

**3. Fragile Delivery** (smooth movement). Root at `(80, 0, 0)`.
A 20 m route over uneven ground (tilted cubes, small ramps). Flat red cubes as spike strips with
**Hazard Volume** (Damage On Enter 25, Damage Per Second 10, collider set to trigger automatically).
Load: root collider `(0.8, 1.6, 0.8)`, archetype **Fragile** → Apply Archetype Defaults (45 kg, breaks at
100 damage, which fails the challenge). Sockets: top `(0, 0.85, 0)` + 4 sides at `y = 0`.
Add a **Load Checkpoint** box halfway (its transform is the respawn pose). Budget 2.

**4. Over the Gap** (anchor and pulley routing). Root at `(0, 0, 40)`.
Two ground blocks with a **4 m pit** between them. In the pit, a big trigger box with **Hazard Volume →
Reset Load On Enter ✔** (or rely on Kill Height `-3`). A tall gantry spanning the pit with pulleys above the
near and far edges. Crate on the near side, delivery zone on the far side. **Load Checkpoint** boxes on both
sides. Budget 3, rope length 14.

**5. The Tight Corner** (communication, staged movement). Root at `(40, 0, 40)`.
An L-shaped corridor **3 m wide** (wall cubes, height 3). Load: long crate `(4.5, 1, 1)`, 140 kg,
archetype Balanced Crate. Sockets on both ends and both long sides. Two anchors at the inside corner to
use as a pivot. Delivery zone at the end of the second leg. Budget 4, rope length 8.

---

## 10. Tuning knobs

| Where | Field | Effect |
|---|---|---|
| Player Controller | Move Force (900) / Brace Force (1900) | How strong one worker is. Decides how many players a load needs. |
| Player Controller | Walk Speed (1.9 m/s), Run Speed (4.5 m/s, Left Shift) | Movement speeds. The animations follow any speed (slower/faster cycles), so feel free to tune. |
| Worker Animator *(on the model)* | Grip Height, Rear / Front Hand Reach, Wind Stroke, Max Rope Pitch | Where the hands hold the rope and how far each hand-over-hand stroke goes. |
| Worker Animator | Lean Amount (0.65), Brace Crouch (0.16 m), Rope Tail Length | How much the hips lean against the pull, how deep a brace is, the loose rope end. |
| Worker Animator | Tint With Player Color (on) | Off = keep the model's own materials (make sure they are URP materials). |
| Load's Rigidbody | Mass | Crate 120 (one hauler lifts it slowly, two quickly), beam 150, fragile 45. |
| Rope System | Break Force (2400 N), Break Warning Time (1.5 s) | How easily ropes snap. |
| Rope System | Iterations (10), Stiffness (0.25) | Rope solver. More iterations = stiffer with many ropes. |
| Challenge | Rope Budget, Rope Length, Par Time, Time Limit | Per-room rules. |
| Load | Safe Impact Speed, Damage Per Impact Speed | How forgiving damage is. |
| Challenge Manager | Scoring + grade thresholds | Score formula (delivery 1000 + time bonus − damage − breaks − resets + teamwork). |
| Rope Winch | Reel Speed, Max Reel Force | Winch strength (its "mechanical advantage"). |
| Third Person Camera | Camera Distance (3.4 m), Shoulder Offset (0.55 m, negative = left shoulder), Pivot Height (1.6 m) | Over-the-shoulder framing. Min / Max Zoom Distance limit the mouse wheel. |
| Third Person Camera | Mouse Sensitivity, Min / Max Pitch, Follow Sharpness | Look speed, how far up/down, how tightly it follows. |
| Rigging Prop *(on winches / pulleys)* | Rope Radius, Align Sharpness | How fast drums / sheaves turn per metre of rope, how quickly a pulley block turns toward its rope. |
| Player Controller | Slack Wind Speed (3), Haul Speed (0.8), Pay Out Speed (1.5) | Hand winding speeds (m/s). |
| Player Controller | Hand Haul Force (900 N) | Max tension one worker can wind in by hand (braced, arms only). |
| Player Controller | Haul Force (1500 N), Haul Power (1500 W) | Human winch: pull when walking away from a taut rope, and how fast a heavy rope lets you walk (speed = power ÷ tension). Haul Force below 1177 makes the crate a two-person lift again. |
| Rope System | Bend Around Walls (on) | Ropes bend over static edges. Off = the old straight ropes. |
| Load Damage Visuals *(add to a load to edit)* | Plank / Frame Color, Plank Width, Impact Radius, Plank Weakness, Debris Lifetime | Look of the wooden crate and how quickly boards crack and fall off. When the whole load breaks is still set by Load → Max Damage / Safe Impact Speed / Damage Per Impact Speed. |
| Voice Chat *(add to a scene object to edit)* | Proximity Range (25 m), Full Volume Distance (8 m, measured from your camera) | How far voices carry. |
| *(Esc menu, per player)* | Voice volume (150%, up to 200%), Walkie-talkie volume (125%), Game sounds (60%) | Voice vs. game sound balance. Saved on each PC. |
| Voice Chat | Radio Range (0 = whole map), Radio Nearby Volume | Walkie-talkie reach and loudness when the talker is next to you. |
| Voice Chat | Jitter Buffer (100 ms) | Raise if voices stutter over a bad connection (adds delay). |

---

## 11. Troubleshooting

| Symptom | Fix |
|---|---|
| `The type or namespace 'Unity.Netcode' could not be found` | Netcode for GameObjects isn't installed (Step 1). |
| Ropes are pink / invisible | Assign `M_Rope` (URP **Unlit**) on the Rope prefab's Line Renderer. |
| "Rope prefab not registered" / ropes never appear on clients | Add the Rope (and Player) prefab to `DefaultNetworkPrefabs`. |
| A socket/anchor never highlights or can't be used | It needs a Network Object on itself (anchors/pulleys/winch) or on its load (sockets). Save the scene afterwards. |
| Players tip over or stick to walls | Check the root Capsule Collider uses `PM_Player` and no child has a collider. |
| Errors about in-scene objects after duplicating things | Save the scene (Network Object IDs are generated on save). |
| "Relay isn't enabled for this game's Unity project" | Enable Relay for the project at cloud.unity.com (7.3, one-time setup). |
| "No open room with that code" | Typo, or the host closed/restarted the game (codes change every time you host). Ask for the current code: the host's bottom-right corner. |
| "Couldn't sign in" / "Can't reach Unity's servers" | No internet, or something (school/office network, antivirus) blocks the game from reaching Unity's servers. Try another network or a phone hotspot. |
| Joins, then gets kicked straight away | The two players run different builds. Build once, send that same build to everyone. |
| Same-PC test: "No same-PC test host found" | Press *Same-PC test → Host* in one window before *Join* in the others. It only works between windows on one PC. |
| Client movement feels slightly delayed | Expected: the host simulates everyone (GDD 10). Raise NetworkManager **Tick Rate** to 50–60. |
| Camera clips into the platform | Normal at extreme angles. Zoom with the mouse wheel. |
| A huge white glow around one object | Broken pixels made bigger by bloom. Check that Main Camera → Third Person Camera → **Stop Broken Pixels** is ticked and **Bloom Clamp** is 4 (Play mode). Still there? Click the object in the Scene view and tell me its name. |
| HUD says "No microphone found" / mic bar never moves | Windows **Settings → Privacy & security → Microphone**: allow microphone access *and* "Let desktop apps access your microphone". Pick the right mic in Esc → Voice (click the mic name). |
| Others hear me cut in and out | Esc → Voice: lower the **Activation threshold** (yellow line should sit just above your idle level), or raise **Mic boost**, or switch to push-to-talk. |
| Echo: others hear themselves through me | Use headphones (there is no echo cancellation). |
| Voice testing with Multiplayer Play Mode on one PC | Every virtual player opens the same mic, so you hear yourself from the other windows. Press **M** in all windows but one, and use headphones. |

When you have tested, tell me what felt off (rope feel, strength numbers, controls, bugs) and we'll iterate.
