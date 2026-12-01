using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[Serializable]
public class StrokePayload
{
    public int tagId;
    public string toolType = "draw";
    public string colorHex;
    public float width;
    public List<Vector3> localPoints = new List<Vector3>();
}

public class TagAnnotationPlacer : MonoBehaviour
{
    public enum AnnotationTool
    {
        Draw,
        Arrow
    }

    [Header("Draw WebSocket Settings")]
    [Tooltip("Fallback Draw WebSocket endpoint (used if IntentReceiver.DrawSocketUrl is empty)")]
    public string drawServerUrl = "ws://localhost:8080/ws/draw";

    [Header("Drawing References")]
    public Transform rightHandRayOrigin;
    public LayerMask drawingSurfaceMask;
    [Tooltip("Optional: Include UI layer here to block drawing if your toolbox uses 3D colliders")]
    public LayerMask uiBlockingMask;
    public InputActionProperty triggerAction;
    public GameObject markerPrefab;
    public Material lineMaterial;

    [Header("Hand Menu Tool Buttons & Sprites")]
    public Image drawToolImage;
    public Image arrowToolImage;
    [Tooltip("Sprite used when a tool is NOT selected (e.g. rounded_20_border_dark_0)")]
    public Sprite defaultToolSprite;
    [Tooltip("Sprite used when a tool IS selected (with your custom border)")]
    public Sprite activeToolSprite;

    [Header("Active Tool Icon & Text Colors")]
    public Color activeToolContentColor = new Color(0.20f, 0.58f, 1f, 1f);
    public Color idleToolContentColor = new Color(0.25f, 0.25f, 0.25f, 1f);

    [Header("Undo Keybind (Right Controller Side / Grip Button)")]
    public InputActionProperty undoAction;

    [Header("Brush & Arrow Settings")]
    public AnnotationTool activeTool = AnnotationTool.Draw;
    public Color activeDrawColor = Color.red;
    public float strokeWidth = 0.015f;
    public float arrowHeadLength = 0.12f;
    public float arrowHeadAngle = 30f;

    [Header("Aim Pointer Settings")]
    public bool showAimPointer = true;
    public float pointerDiameter = 0.03f;

    [Header("Debug Logs")]
    public bool enableDebugLogs = true;

    // Freehand Draw state
    private LineRenderer currentLine;
    private Transform currentAnchor;
    private int pointCount = 0;
    private bool wasHittingLastFrame = false;

    // 2-Click Arrow state
    private bool isPlacingArrow = false;
    private Transform arrowAnchor;
    private Vector3 arrowStartLocal;
    private Vector3 arrowStartLocalNormal;
    private GameObject arrowPreviewObj;
    private LineRenderer arrowPreviewShaft;
    private LineRenderer arrowPreviewHead;

    private readonly List<GameObject> strokeHistory = new List<GameObject>();

    private GameObject aimPointerInstance;
    private Renderer aimPointerRenderer;

    private ClientWebSocket drawSocket;
    private CancellationTokenSource cts;
    private string activeDrawServerUrl;

    private async void Start()
    {
        if (rightHandRayOrigin == null)
            Debug.LogError("[TagPlacer] ❌ Right Hand Ray Origin is NOT assigned!");
        if (drawingSurfaceMask.value == 0)
            Debug.LogWarning("[TagPlacer] ⚠️ Drawing Surface Mask is set to 'Nothing' — raycast will never hit!");
        if (triggerAction.action == null)
            Debug.LogError("[TagPlacer] ❌ Trigger Action is NOT bound!");

        if (defaultToolSprite == null && drawToolImage != null)
            defaultToolSprite = drawToolImage.sprite;

        CreateAimPointer();
        RefreshToolVisuals();

        activeDrawServerUrl = ResolveDrawServerUrl();
        await ConnectDrawSocket();
    }

    // --- PUBLIC UI METHODS FOR TOOL SELECTION ---

    public void SelectDrawTool() => SetActiveTool(AnnotationTool.Draw);
    public void SelectArrowTool() => SetActiveTool(AnnotationTool.Arrow);

    public void SetActiveTool(AnnotationTool newTool)
    {
        CancelPendingArrow();
        activeTool = newTool;
        RefreshToolVisuals();

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] 🛠️ Active tool switched to: {activeTool}");
    }

    private void RefreshToolVisuals()
    {
        UpdateSingleToolVisual(drawToolImage, activeTool == AnnotationTool.Draw);
        UpdateSingleToolVisual(arrowToolImage, activeTool == AnnotationTool.Arrow);
    }

    private void UpdateSingleToolVisual(Image buttonBgImage, bool isSelected)
    {
        if (buttonBgImage == null) return;

        // 1. Swap background sprite
        if (isSelected && activeToolSprite != null)
            buttonBgImage.sprite = activeToolSprite;
        else if (defaultToolSprite != null)
            buttonBgImage.sprite = defaultToolSprite;

        Color contentColor = isSelected ? activeToolContentColor : idleToolContentColor;

        // Search from the Button root (handles whether buttonBgImage is on Button_draw or a child)
        Button parentBtn = buttonBgImage.GetComponentInParent<Button>();
        Transform searchRoot = parentBtn != null ? parentBtn.transform : buttonBgImage.transform;

        // 2. Recolor all TextMeshPro labels inside the button
        TMP_Text[] labels = searchRoot.GetComponentsInChildren<TMP_Text>(true);
        foreach (TMP_Text label in labels)
        {
            label.overrideColorTags = true;
            label.color = contentColor;
            label.SetAllDirty();
        }

        // 3. Recolor child icon Image(s) (skip the background Image itself)
        Image[] childImages = searchRoot.GetComponentsInChildren<Image>(true);
        foreach (Image img in childImages)
        {
            if (img != buttonBgImage)
            {
                img.color = contentColor;
            }
        }
    }

    // --- PUBLIC UI METHODS FOR COLOR & UNDO ---

    public void SelectRed()    => SetDrawColor(new Color(1f, 0.35f, 0.32f));
    public void SelectBlue()   => SetDrawColor(new Color(0.35f, 0.62f, 1f));
    public void SelectGreen()  => SetDrawColor(new Color(0.38f, 0.92f, 0.45f));
    public void SelectYellow() => SetDrawColor(new Color(1f, 0.92f, 0.3f));
    public void SelectBlack()  => SetDrawColor(Color.black);
    public void SelectWhite()  => SetDrawColor(Color.white);

    public void SetDrawColor(Color newColor)
    {
        activeDrawColor = newColor;

        if (aimPointerRenderer != null)
        {
            if (aimPointerRenderer.material.HasProperty("_BaseColor"))
                aimPointerRenderer.material.SetColor("_BaseColor", activeDrawColor);
            aimPointerRenderer.material.color = activeDrawColor;
        }

        if (isPlacingArrow && arrowPreviewShaft != null && arrowPreviewHead != null)
        {
            ApplyLineColor(arrowPreviewShaft, activeDrawColor);
            ApplyLineColor(arrowPreviewHead, activeDrawColor);
        }

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] 🎨 Brush color changed to #{ColorUtility.ToHtmlStringRGB(activeDrawColor)}");
    }

    public void UndoLastStroke()
    {
        if (isPlacingArrow)
        {
            CancelPendingArrow();
            if (enableDebugLogs)
                Debug.Log("[TagPlacer] ↩️ Cancelled pending arrow placement.");
            return;
        }

        for (int i = strokeHistory.Count - 1; i >= 0; i--)
        {
            if (strokeHistory[i] == null)
                strokeHistory.RemoveAt(i);
        }

        if (strokeHistory.Count == 0)
        {
            if (enableDebugLogs)
                Debug.Log("[TagPlacer] ↩️ Nothing to undo.");
            return;
        }

        int lastIndex = strokeHistory.Count - 1;
        GameObject lastStroke = strokeHistory[lastIndex];
        strokeHistory.RemoveAt(lastIndex);

        if (currentLine != null && lastStroke == currentLine.gameObject)
        {
            currentLine = null;
            currentAnchor = null;
        }

        Destroy(lastStroke);

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] ✅ Undid last annotation. Remaining: {strokeHistory.Count}");
    }

    // -----------------------------------------------

    private void CreateAimPointer()
    {
        if (!showAimPointer) return;

        if (markerPrefab != null)
        {
            aimPointerInstance = Instantiate(markerPrefab);
        }
        else
        {
            aimPointerInstance = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            aimPointerInstance.transform.localScale = Vector3.one * pointerDiameter;

            Renderer rend = aimPointerInstance.GetComponent<Renderer>();
            if (rend != null)
            {
                Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
                if (unlit == null) unlit = Shader.Find("Unlit/Color");
                rend.material = new Material(unlit);
            }
        }

        aimPointerInstance.name = "DrawingAimPointer";
        aimPointerRenderer = aimPointerInstance.GetComponentInChildren<Renderer>();

        if (aimPointerRenderer != null)
        {
            if (aimPointerRenderer.material.HasProperty("_BaseColor"))
                aimPointerRenderer.material.SetColor("_BaseColor", activeDrawColor);
            aimPointerRenderer.material.color = activeDrawColor;
        }

        foreach (Collider col in aimPointerInstance.GetComponentsInChildren<Collider>())
        {
            Destroy(col);
        }

        aimPointerInstance.SetActive(false);
    }

    private string ResolveDrawServerUrl()
    {
        if (string.IsNullOrEmpty(IntentReceiver.DrawSocketUrl))
            return drawServerUrl;

        return IntentReceiver.DrawSocketUrl.TrimEnd('/');
    }

    private async Task ConnectDrawSocket()
    {
        cts = new CancellationTokenSource();
        drawSocket = new ClientWebSocket();

        if (!string.IsNullOrEmpty(IntentReceiver.LaravelSessionToken))
        {
            drawSocket.Options.SetRequestHeader(
                "Authorization",
                $"Bearer {IntentReceiver.LaravelSessionToken}"
            );
        }

        try
        {
            await drawSocket.ConnectAsync(new Uri(activeDrawServerUrl), cts.Token);
            if (enableDebugLogs)
                Debug.Log($"🟢 [TagPlacer] Connected to Draw WebSocket: {activeDrawServerUrl}");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"🔴 [TagPlacer] Draw WebSocket connection failed: {ex.Message}");
        }
    }

    void OnEnable()
    {
        triggerAction.action?.Enable();
        undoAction.action?.Enable();
    }

    void OnDisable()
    {
        triggerAction.action?.Disable();
        undoAction.action?.Disable();
    }

    private bool IsPointerOverHandMenu()
    {
        if (EventSystem.current != null)
        {
            if (EventSystem.current.IsPointerOverGameObject())
                return true;

            for (int id = 0; id <= 5; id++)
            {
                if (EventSystem.current.IsPointerOverGameObject(id))
                    return true;
            }
        }

        if (uiBlockingMask.value != 0 && rightHandRayOrigin != null)
        {
            if (Physics.Raycast(rightHandRayOrigin.position, rightHandRayOrigin.forward, 3f, uiBlockingMask))
                return true;
        }

        return false;
    }

    void Update()
    {
        if (undoAction.action != null && undoAction.action.WasPressedThisFrame())
        {
            UndoLastStroke();
        }

        if (triggerAction.action == null || rightHandRayOrigin == null) return;

        bool pointingAtUI = IsPointerOverHandMenu();
        if (pointingAtUI)
        {
            UpdateAimPointer(false, Vector3.zero, Vector3.up, 0);

            if (triggerAction.action.WasReleasedThisFrame() && currentLine != null)
            {
                SendCompletedStroke(currentAnchor, currentLine, "draw");
                currentLine = null;
                currentAnchor = null;
            }
            return;
        }

        bool isPressed = triggerAction.action.IsPressed();
        bool justPressed = triggerAction.action.WasPressedThisFrame();

        if (Physics.Raycast(rightHandRayOrigin.position, rightHandRayOrigin.forward, out RaycastHit hit, 15f, drawingSurfaceMask))
        {
            Transform anchor = hit.collider.transform.root;
            UpdateAimPointer(true, hit.point, hit.normal, anchor.gameObject.layer);

            if (!wasHittingLastFrame && enableDebugLogs)
            {
                Debug.Log($"[TagPlacer] 🟢 Ray HIT surface '{hit.collider.name}' on anchor '{anchor.name}' at {hit.point:F2}");
            }
            wasHittingLastFrame = true;

            if (activeTool == AnnotationTool.Draw)
            {
                if (justPressed)
                {
                    StartNewStroke(anchor, hit.point, hit.normal);
                }
                else if (isPressed && currentLine != null && currentAnchor == anchor)
                {
                    AddPointToStroke(anchor, hit.point, hit.normal);
                }
            }
            else if (activeTool == AnnotationTool.Arrow)
            {
                HandleArrowTool(anchor, hit.point, hit.normal, justPressed);
            }
        }
        else
        {
            UpdateAimPointer(false, Vector3.zero, Vector3.up, 0);

            if (wasHittingLastFrame && enableDebugLogs)
            {
                Debug.Log("[TagPlacer] ⚪ Ray left drawing surface.");
            }
            wasHittingLastFrame = false;
        }

        if (activeTool == AnnotationTool.Draw && triggerAction.action.WasReleasedThisFrame() && currentLine != null)
        {
            if (enableDebugLogs)
            {
                Debug.Log($"[TagPlacer] ✅ Released button — sending stroke ({pointCount} points) from '{currentAnchor.name}'");
            }

            SendCompletedStroke(currentAnchor, currentLine, "draw");

            currentLine = null;
            currentAnchor = null;
        }
    }

    // --- 2-CLICK ARROW LOGIC (TAIL -> HEAD: -->) ---

    private void HandleArrowTool(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal, bool justPressed)
    {
        Vector3 inwardNormal = Vector3.Dot(worldHitNormal, rightHandRayOrigin.forward) > 0f
            ? -worldHitNormal
            : worldHitNormal;

        Vector3 worldOffsetPoint = worldHitPoint + inwardNormal * 0.01f;
        Vector3 localHitPos = anchor.InverseTransformPoint(worldOffsetPoint);
        Vector3 localHitNormal = anchor.InverseTransformDirection(inwardNormal).normalized;

        if (!isPlacingArrow)
        {
            if (justPressed)
            {
                isPlacingArrow = true;
                arrowAnchor = anchor;
                arrowStartLocal = localHitPos;
                arrowStartLocalNormal = localHitNormal;

                CreateArrowVisual(anchor, "ArrowPreview", out arrowPreviewObj, out arrowPreviewShaft, out arrowPreviewHead);
                UpdateArrowGeometry(arrowPreviewShaft, arrowPreviewHead, arrowStartLocal, arrowStartLocal, arrowStartLocalNormal, arrowStartLocalNormal);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] ➡️ Arrow tail (-) placed on '{anchor.name}'. Click again for head (>).");
            }
        }
        else
        {
            if (arrowAnchor == anchor && arrowPreviewShaft != null && arrowPreviewHead != null)
            {
                UpdateArrowGeometry(arrowPreviewShaft, arrowPreviewHead, arrowStartLocal, localHitPos, arrowStartLocalNormal, localHitNormal);
            }

            if (justPressed && arrowAnchor == anchor)
            {
                if (Vector3.Distance(arrowStartLocal, localHitPos) < 0.02f)
                {
                    CancelPendingArrow();
                    return;
                }

                arrowPreviewObj.name = "AnchoredArrow";
                strokeHistory.Add(arrowPreviewObj);

                SendCompletedArrow(arrowAnchor, arrowPreviewShaft, arrowPreviewHead);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] ✅ Arrow (-->) finalized on '{arrowAnchor.name}'!");

                arrowPreviewObj = null;
                arrowPreviewShaft = null;
                arrowPreviewHead = null;
                arrowAnchor = null;
                isPlacingArrow = false;
            }
        }
    }

    private void CreateArrowVisual(Transform anchor, string objName, out GameObject rootObj, out LineRenderer shaft, out LineRenderer head)
    {
        rootObj = new GameObject(objName);
        rootObj.layer = anchor.gameObject.layer;
        rootObj.transform.SetParent(anchor, false);

        GameObject shaftObj = new GameObject("Shaft");
        shaftObj.layer = anchor.gameObject.layer;
        shaftObj.transform.SetParent(rootObj.transform, false);
        shaft = shaftObj.AddComponent<LineRenderer>();
        ConfigureLineRenderer(shaft);

        GameObject headObj = new GameObject("Head");
        headObj.layer = anchor.gameObject.layer;
        headObj.transform.SetParent(rootObj.transform, false);
        head = headObj.AddComponent<LineRenderer>();
        ConfigureLineRenderer(head);
    }

    private void ConfigureLineRenderer(LineRenderer lr)
    {
        lr.useWorldSpace = false;
        lr.startWidth = strokeWidth;
        lr.endWidth = strokeWidth;
        lr.numCapVertices = 4;
        lr.numCornerVertices = 4;
        lr.positionCount = 0;

        if (lineMaterial != null)
        {
            lr.material = new Material(lineMaterial);
        }
        ApplyLineColor(lr, activeDrawColor);
    }

    private void ApplyLineColor(LineRenderer lr, Color color)
    {
        if (lr == null) return;
        if (lr.material != null)
        {
            if (lr.material.HasProperty("_BaseColor"))
                lr.material.SetColor("_BaseColor", color);
            lr.material.color = color;
        }
        lr.startColor = color;
        lr.endColor = color;
    }

    private void UpdateArrowGeometry(
        LineRenderer shaft,
        LineRenderer head,
        Vector3 startLocal,
        Vector3 endLocal,
        Vector3 startNormal,
        Vector3 endNormal)
    {
        Vector3 delta = endLocal - startLocal;
        float length = delta.magnitude;

        if (length < 0.01f)
        {
            shaft.positionCount = 2;
            shaft.SetPosition(0, startLocal);
            shaft.SetPosition(1, startLocal);
            head.positionCount = 0;
            return;
        }

        // Exact tip coordinate shared by both the shaft end and the arrowhead apex
        Vector3 tipPos = endLocal + endNormal * 0.002f;
        Vector3 tailPos = startLocal + startNormal * 0.002f;

        // Build curved shaft from tailPos to tipPos using spherical interpolation around the sphere center
        float estimatedRadius = 4.0f;
        if (arrowAnchor != null)
        {
            CurvedDrawingSurface curved = arrowAnchor.GetComponentInChildren<CurvedDrawingSurface>();
            if (curved != null) estimatedRadius = curved.sphereRadius;
        }
        Vector3 sphereCenterLocal = tailPos - startNormal * estimatedRadius;

        Vector3 v0 = tailPos - sphereCenterLocal;
        Vector3 v1 = tipPos - sphereCenterLocal;

        int segments = Mathf.Clamp(Mathf.CeilToInt(length / 0.08f), 2, 24);
        shaft.positionCount = segments + 1;
        shaft.SetPosition(0, tailPos);

        for (int i = 1; i < segments; i++)
        {
            float t = (float)i / segments;
            // Slerp interpolates both angle and radius smoothly from v0 to v1 so it never cuts short
            Vector3 p = sphereCenterLocal + Vector3.Slerp(v0, v1, t);
            shaft.SetPosition(i, p);
        }

        // Pin the final shaft vertex directly onto tipPos so tail and head ALWAYS touch
        shaft.SetPosition(segments, tipPos);

        // Fixed-size '>' arrowhead built on the tip's tangent plane
        Vector3 prevPoint = shaft.GetPosition(segments - 1);
        Vector3 forwardDir = Vector3.ProjectOnPlane(tipPos - prevPoint, endNormal).normalized;
        if (forwardDir.sqrMagnitude < 0.001f)
            forwardDir = Vector3.ProjectOnPlane(delta, endNormal).normalized;

        Vector3 sideDir = Vector3.Cross(endNormal, forwardDir).normalized;

        float headLen = arrowHeadLength;
        float angleRad = arrowHeadAngle * Mathf.Deg2Rad;
        float backDist = Mathf.Cos(angleRad) * headLen;
        float sideDist = Mathf.Sin(angleRad) * headLen;

        Vector3 leftWing = tipPos - forwardDir * backDist + sideDir * sideDist;
        Vector3 rightWing = tipPos - forwardDir * backDist - sideDir * sideDist;

        head.positionCount = 3;
        head.SetPosition(0, leftWing);
        head.SetPosition(1, tipPos);
        head.SetPosition(2, rightWing);
    }

    private void CancelPendingArrow()
    {
        if (arrowPreviewObj != null)
        {
            Destroy(arrowPreviewObj);
        }
        arrowPreviewObj = null;
        arrowPreviewShaft = null;
        arrowPreviewHead = null;
        arrowAnchor = null;
        isPlacingArrow = false;
    }

    // -----------------------------------------------

    private void UpdateAimPointer(bool visible, Vector3 worldHitPoint, Vector3 worldHitNormal, int surfaceLayer)
    {
        if (aimPointerInstance == null) return;

        if (!visible)
        {
            if (aimPointerInstance.activeSelf)
                aimPointerInstance.SetActive(false);
            return;
        }

        if (!aimPointerInstance.activeSelf)
            aimPointerInstance.SetActive(true);

        if (aimPointerInstance.layer != surfaceLayer)
            aimPointerInstance.layer = surfaceLayer;

        aimPointerInstance.transform.position = worldHitPoint + worldHitNormal * 0.01f;
        aimPointerInstance.transform.rotation = Quaternion.LookRotation(worldHitNormal);
    }

    private void StartNewStroke(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal)
    {
        currentAnchor = anchor;
        GameObject strokeObj = new GameObject("AnchoredStroke");
        strokeObj.layer = anchor.gameObject.layer;
        strokeObj.transform.SetParent(anchor, false);

        strokeHistory.Add(strokeObj);

        currentLine = strokeObj.AddComponent<LineRenderer>();
        ConfigureLineRenderer(currentLine);
        pointCount = 0;

        if (enableDebugLogs)
        {
            Debug.Log($"[TagPlacer] ✏️ Started new stroke on '{anchor.name}'");
        }

        AddPointToStroke(anchor, worldHitPoint, worldHitNormal);
    }

    private void AddPointToStroke(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal)
    {
        Vector3 worldOffsetPoint = worldHitPoint + worldHitNormal * 0.01f;
        Vector3 localPos = anchor.InverseTransformPoint(worldOffsetPoint);

        if (pointCount == 0 || Vector3.Distance(currentLine.GetPosition(pointCount - 1), localPos) > 0.01f)
        {
            pointCount++;
            currentLine.positionCount = pointCount;
            currentLine.SetPosition(pointCount - 1, localPos);
        }
    }

    private void SendCompletedStroke(Transform anchor, LineRenderer line, string toolType)
    {
        if (line.positionCount == 0) return;

        int tagId = ExtractTagId(anchor);

        StrokePayload payload = new StrokePayload
        {
            tagId = tagId,
            toolType = toolType,
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(activeDrawColor),
            width = line.startWidth
        };

        Vector3[] positions = new Vector3[line.positionCount];
        line.GetPositions(positions);
        payload.localPoints.AddRange(positions);

        string json = JsonUtility.ToJson(payload);
        _ = SendDrawMessageAsync(json);
    }

    private void SendCompletedArrow(Transform anchor, LineRenderer shaft, LineRenderer head)
    {
        int tagId = ExtractTagId(anchor);

        StrokePayload shaftPayload = new StrokePayload
        {
            tagId = tagId,
            toolType = "arrow_shaft",
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(activeDrawColor),
            width = shaft.startWidth
        };
        Vector3[] shaftPts = new Vector3[shaft.positionCount];
        shaft.GetPositions(shaftPts);
        shaftPayload.localPoints.AddRange(shaftPts);
        _ = SendDrawMessageAsync(JsonUtility.ToJson(shaftPayload));

        StrokePayload headPayload = new StrokePayload
        {
            tagId = tagId,
            toolType = "arrow_head",
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(activeDrawColor),
            width = head.startWidth
        };
        Vector3[] headPts = new Vector3[head.positionCount];
        head.GetPositions(headPts);
        headPayload.localPoints.AddRange(headPts);
        _ = SendDrawMessageAsync(JsonUtility.ToJson(headPayload));
    }

    private int ExtractTagId(Transform anchor)
    {
        int tagId = 0;
        if (anchor.name.StartsWith("Anchor_Tag_"))
        {
            int.TryParse(anchor.name.Replace("Anchor_Tag_", ""), out tagId);
        }
        return tagId;
    }

    private async Task SendDrawMessageAsync(string message)
    {
        if (drawSocket == null || drawSocket.State != WebSocketState.Open)
        {
            Debug.LogWarning("[TagPlacer] ⚠️ Draw WebSocket not connected — stroke was not sent.");
            return;
        }

        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            await drawSocket.SendAsync(
                new ArraySegment<byte>(bytes),
                WebSocketMessageType.Text,
                true,
                cts.Token
            );

            if (enableDebugLogs)
                Debug.Log("[TagPlacer] 📤 Annotation sent to server!");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[TagPlacer] WebSocket send error: {ex.Message}");
        }
    }

    private async void OnDestroy()
    {
        if (aimPointerInstance != null) Destroy(aimPointerInstance);
        if (arrowPreviewObj != null) Destroy(arrowPreviewObj);
        if (cts != null) cts.Cancel();

        if (drawSocket != null)
        {
            if (drawSocket.State == WebSocketState.Open)
            {
                await drawSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
            }
            drawSocket.Dispose();
        }
    }
}