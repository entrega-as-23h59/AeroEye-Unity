# AeroEye — VR annotation client

Meta Quest 3 VR client for AeroEye. It plays a live 360° drone feed, tracks AprilTags in the
video to anchor virtual drawing surfaces, and lets the wearer annotate what they see
(pen, arrow, circle, rectangle and text boxes). Annotations are streamed to the AeroEye
backend over WebSocket.

## Requirements

- Unity **6000.3.26f1** (Unity 6.3)
- Meta Quest 3 / Quest 3S (OpenXR + Meta OpenXR features)
- Android build support
- Packages are already pinned in `Packages/manifest.json` (URP, XR Interaction Toolkit,
  XR Hands, WebRTC, AprilTag, TextMesh Pro, Unified Universal Blur)

## Scenes

| Scene | Purpose |
| --- | --- |
| `Assets/Scenes/DroneStreamScene.unity` | Main scene: video stream, tag detection, hand menu, annotations |
| `Assets/Scenes/BasicScene.unity` | Minimal test scene |
| `Assets/Scenes/SampleScene.unity` | Unity template scene |

## Running

1. Open the project in the pinned Unity version.
2. Open `Assets/Scenes/DroneStreamScene.unity`.
3. Press Play with the XR Device Simulator, or build and run on the headset:
   `File > Build Settings > Android > Build And Run`.

### Stream and backend endpoints

`Assets/Resources/IntentReceiver.cs` reads these Android intent extras at launch (Android
builds only) and falls back to the Inspector defaults:

| Extra | Used for |
| --- | --- |
| `MOVEMENT_SOCKET_URL` | Camera/player movement WebSocket |
| `DRAW_SOCKET_URL` | Annotation WebSocket (`.../ws/draw`) |
| `VIDEO_WEBRTC_URL` | WHEP endpoint for the 360° stream |
| `LARAVEL_SESSION_TOKEN` | **Required for the sockets.** Sent as `Authorization: Bearer <token>` and as the `session_token` query parameter on the movement and draw WebSocket URLs; also used on the WHEP request |
| `ANOMALY_TYPE` | Anomaly being annotated (shown on the hand toolbox) |
| `BUSINESS_NAME` | Business / company name (shown on the hand toolbox) |
| `FACTORY_NAME` | Factory / site name (shown on the hand toolbox) |
| `MACHINE` | Machine or asset id (shown on the hand toolbox) |

On Android builds the token must come from the intent: the movement and draw sockets are
**not connected** when it is missing (the editor keeps using its Inspector fallback token).
The query parameter name is configurable on `IntentReceiver` (`sessionTokenQueryParam`,
default `session_token`).

Example launch command:

```bash
adb shell am start -n com.DefaultCompany.AeroEye \
  -e VIDEO_WEBRTC_URL http://192.168.1.20:8889/test/whep \
  -e DRAW_SOCKET_URL ws://192.168.1.20:8080/ws/draw \
  -e MOVEMENT_SOCKET_URL ws://192.168.1.20:8080/ws/movement \
  -e LARAVEL_SESSION_TOKEN dev-token \
  -e ANOMALY_TYPE "Cracked rotor blade" \
  -e BUSINESS_NAME "AeroEye" \
  -e FACTORY_NAME "Factory 1" \
  -e MACHINE "Drone 01"
```

## Controls

| Input | Action |
| --- | --- |
| Right trigger (draw tool) | Draw a freehand stroke |
| Right trigger (arrow) | Tap the tail, then the head |
| Right trigger (circle/square) | Tap two opposite corners |
| Right trigger (text) | Tap two opposite corners, then type |
| Right trigger (text) on an existing box | Re-open that box and edit its text |
| Right grip | Undo the last annotation (or cancel the pending one) |
| Hand menu buttons | Switch tool / color, undo |
| Toolbox session labels | Show anomaly, business, factory and machine from the launch intent |
| EXIT button | Finishes the Unity activity and returns to the host Compose app |

### Stroke smoothing

Freehand strokes are filtered so hand tremor does not show: a low-pass filter smooths the
ray hit point (`strokeSmoothingSeconds`, default 0.055 s), points closer than
`minPointDistance` (12 mm) are merged, and a final Laplacian pass
(`strokeFinalSmoothingPasses`, default 1) is applied when the stroke ends. All three are in
the Inspector under **Stroke Smoothing** on `TagAnnotationPlacer`; set
`strokeSmoothingSeconds` to 0 for raw, unsmoothed input.

### Text boxes (XR Interaction Toolkit spatial keyboard)

Typing uses the XRI 3.5.1 **Spatial Keyboard** sample that is imported under
`Assets/Samples/XR Interaction Toolkit/3.5.1/Spatial Keyboard`. The old custom in-world
keyboard (`AnnotationKeyboard.cs`) was removed.

Scene setup:

1. Drag `Samples/XR Interaction Toolkit/3.5.1/Spatial Keyboard/Prefabs/XRI Global Keyboard
   Manager.prefab` into `DroneStreamScene`. It spawns `XRI Spatial Keyboard.prefab` at
   runtime and places it in front of the camera (`Keyboard Offset`, default 0 / -0.35 /
   0.25). Leave `Keyboard Prefab` as the spatial keyboard. Assign `Camera Transform` (the XR
   camera) if `Camera.main` is missing; `TagAnnotationPlacer` also resolves it at runtime.
2. Make sure the scene has an active `EventSystem` with the `XRUIInputModule`, and the XR
   rig has a ray/poke interactor with UI interaction enabled — the keyboard keys are uGUI
   buttons (the keyboard prefab brings its own Canvas + raycasters).
3. On `TagAnnotationPlacer`, `Spatial Keyboard Manager` and `Spatial Keyboard` are optional:
   leave them empty to use the manager/keyboard in the scene automatically.

When a text box is created (or clicked with the text tool) the script opens the keyboard
with the existing text. Press `Enter` (submit) or `Hide` (close) to commit; an unchanged
note is not re-sent and an empty new box is removed. While the keyboard is open the right
hand ray belongs to the keyboard, so the drawing tools are paused until it closes.

`TagAnnotationPlacer` also restyles the keyboard at runtime into a light theme (white keys,
dark letters, blue press state, light panel) and hides the sample's grab/scale handles,
which are pink in URP and need grab interactors the rig does not have. Colors are in the
Inspector under **Spatial Keyboard Theme**; `applySpatialKeyboardTheme` switches the restyle
off. Enter is forced to submit and close the keyboard (`submitOnEnter` / `closeOnSubmit`).

Text boxes are light and translucent with black text so the stream stays visible behind
them.

### Annotation payload

Text boxes are sent on the same draw socket as strokes:

```json
{
  "tagId": 1,
  "toolType": "textbox",
  "colorHex": "#FF0000FF",
  "width": 0.015,
  "text": "Rotor damage here",
  "localCenter": { "x": 0.0, "y": 0.0, "z": 0.0 },
  "localRotation": { "x": 0.0, "y": 0.0, "z": 0.0, "w": 1.0 },
  "boxSizeMeters": { "x": 0.3, "y": 0.12 }
}
```

Strokes use `toolType: "draw" | "circle" | "square"` plus `localPoints`, arrows use
`arrow_shaft` / `arrow_head`.

## AprilTag anchoring

The drawing sphere never moves away from the wearer. `AprilTagAnchorManager` keeps each
`Anchor_Tag_<id>` on a sphere whose centre is the viewer (`Camera.main`, with a fallback to
the head/screen camera). A detection only changes:

- **rotation** — the tag's up axis sets the roll around the radial direction,
- **scale** — the sphere radius follows the tag's estimated distance, so annotations keep
  the same apparent size as the tag (`panelDistanceMeters` is the distance that maps to
  scale 1; `minAnchorScale`/`maxAnchorScale` clamp it).

Anchors whose tag is out of view are re-pinned to the viewer every frame, so the sphere
stays centred even when tracking is lost. Tunables are in the Inspector on
`AprilTagAnchorManager` (`viewerTransform`, `scaleWithTagDistance`, `panelDistanceMeters`,
`minAnchorScale`, `maxAnchorScale`, `scaleSmoothSpeed`).

## Project layout

```
Assets/Resources/
  AprilTagAnchorManager.cs   tag detection -> anchor transforms
  TagAnnotationPlacer.cs     tools, drawing, text boxes, WebSocket output
  AnnotationKeyboard.cs      in-world ray keyboard for text boxes
  CurvedDrawingSurface.cs    sphere mesh that annotations are projected on
  LivreStreamReceiver.cs     WHEP/WebRTC 360 video receiver
  GrabMovementInput.cs       left/right thumbstick movement over the socket
  IntentReceiver.cs          Android intent extras -> endpoint configuration
Testing/                     local MediaMTX / ffmpeg test harness (server.ts, socket.ts)
```

### Session info on the toolbox

Add your own TMP text objects to the hand toolbox and drag them onto `TagAnnotationPlacer`;
the script fills them at startup from the launch intent:

| Inspector field | Filled with |
| --- | --- |
| `anomalyTypeLabel` | `ANOMALY_TYPE` |
| `businessNameLabel` | `BUSINESS_NAME` |
| `factoryNameLabel` | `FACTORY_NAME` |
| `machineLabel` | `MACHINE` |
| `sessionInfoLabel` | All four on separate labelled lines (optional) |

Empty values render as `—`. Call `RefreshSessionInfo()` if the session changes at runtime.
For the close button, either drag a uGUI Button into `exitButton` (its onClick is wired
automatically) or wire `TagAnnotationPlacer.CloseToAnomalies()` manually in the Inspector.
`CloseToAnomalies()` calls `finish()` on the Unity activity; the Compose app underneath
(the anomalies page) comes back to the front.

## Repository notes

Build outputs (`run.apk`, `run_*BackUpThisFolder*`, `export_result/`) and Unity caches are
ignored by `.gitignore` and have been removed from version control. They are regenerated by
Unity and are never needed to build the project.
