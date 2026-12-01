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
        Arrow,
        Circle,
        Square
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
    public Image circleToolImage;
    public Image squareToolImage;
    [Tooltip("Sprite used when a tool is NOT selected (e.g. rounded_20_border_dark_0)")]
    public Sprite defaultToolSprite;
    [Tooltip("Sprite used when a tool IS selected (with your custom border)")]
    public Sprite activeToolSprite;

    [Header("Active Tool Icon & Text Colors")]
    public Color activeToolContentColor = new Color(0.20f, 0.58f, 1f, 1f);
    public Color idleToolContentColor = new Color(0.25f, 0.25f, 0.25f, 1f);

    [Header("Undo Keybind (Right Controller Side / Grip Button)")]
    public InputActionProperty undoAction;

    [Header("Brush & Shape Settings")]
    public AnnotationTool activeTool = AnnotationTool.Draw;
    public Color activeDrawColor = Color.red;
    public float strokeWidth = 0.015f;
    public float arrowHeadLength = 0.12f;
    public float arrowHeadAngle = 30f;
    [Range(24, 96)]
    public int circleSegments = 48;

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

    // 2-Click Shape (Circle / Square) state
    private bool isPlacingShape = false;
    private Transform shapeAnchor;
    private Vector3 shapeCorner1Local;
    private Vector3 shapeCorner1Normal;
    private GameObject shapePreviewObj;
    private LineRenderer shapePreviewLine;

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

    public void SelectDrawTool()   => SetActiveTool(AnnotationTool.Draw);
    public void SelectArrowTool()  => SetActiveTool(AnnotationTool.Arrow);
    public void SelectCircleTool() => SetActiveTool(AnnotationTool.Circle);
    public void SelectSquareTool() => SetActiveTool(AnnotationTool.Square);

    public void SetActiveTool(AnnotationTool newTool)
    {
        CancelPendingArrow();
        CancelPendingShape();
        activeTool = newTool;
        RefreshToolVisuals();

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] 🛠️ Active tool switched to: {activeTool}");
    }

    private void RefreshToolVisuals()
    {
        UpdateSingleToolVisual(drawToolImage,   activeTool == AnnotationTool.Draw);
        UpdateSingleToolVisual(arrowToolImage,  activeTool == AnnotationTool.Arrow);
        UpdateSingleToolVisual(circleToolImage, activeTool == AnnotationTool.Circle);
        UpdateSingleToolVisual(squareToolImage, activeTool == AnnotationTool.Square);
    }

    private void UpdateSingleToolVisual(Image buttonBgImage, bool isSelected)
    {
        if (buttonBgImage == null) return;

        if (isSelected && activeToolSprite != null)
            buttonBgImage.sprite = activeToolSprite;
        else if (defaultToolSprite != null)
            buttonBgImage.sprite = defaultToolSprite;

        Color contentColor = isSelected ? activeToolContentColor : idleToolContentColor;

        Button parentBtn = buttonBgImage.GetComponentInParent<Button>();
        Transform searchRoot = parentBtn != null ? parentBtn.transform : buttonBgImage.transform;

        TMP_Text[] labels = searchRoot.GetComponentsInChildren<TMP_Text>(true);
        foreach (TMP_Text label in labels)
        {
            label.overrideColorTags = true;
            label.color = contentColor;
            label.SetAllDirty();
        }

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

        if (isPlacingShape && shapePreviewLine != null)
        {
            ApplyLineColor(shapePreviewLine, activeDrawColor);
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

        if (isPlacingShape)
        {
            CancelPendingShape();
            if (enableDebugLogs)
                Debug.Log($"[TagPlacer] ↩️ Cancelled pending {activeTool} placement.");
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
            else if (activeTool == AnnotationTool.Circle || activeTool == AnnotationTool.Square)
            {
                HandleShapeTool(anchor, hit.point, hit.normal, justPressed);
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

    // --- 2-CLICK CIRCLE & SQUARE (BUILT FROM SCRATCH WITH 3D VECTOR MATH) ---

    private void HandleShapeTool(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal, bool justPressed)
    {
        Vector3 inwardNormal = Vector3.Dot(worldHitNormal, rightHandRayOrigin.forward) > 0f
            ? -worldHitNormal
            : worldHitNormal;

        Vector3 worldOffsetPoint = worldHitPoint + inwardNormal * 0.01f;
        Vector3 localHitPos = anchor.InverseTransformPoint(worldOffsetPoint);
        Vector3 localHitNormal = anchor.InverseTransformDirection(inwardNormal).normalized;

        if (!isPlacingShape)
        {
            if (justPressed)
            {
                isPlacingShape = true;
                shapeAnchor = anchor;
                shapeCorner1Local = localHitPos;
                shapeCorner1Normal = localHitNormal;

                shapePreviewObj = new GameObject($"{activeTool}Preview");
                shapePreviewObj.layer = anchor.gameObject.layer;
                shapePreviewObj.transform.SetParent(anchor, false);

                shapePreviewLine = shapePreviewObj.AddComponent<LineRenderer>();
                ConfigureLineRenderer(shapePreviewLine);
                shapePreviewLine.loop = true;

                BuildShapeOnSphere(shapePreviewLine, shapeCorner1Local, shapeCorner1Local, shapeCorner1Normal);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] 📐 {activeTool} corner 1 placed on '{anchor.name}'. Click opposite corner.");
            }
        }
        else
        {
            if (shapeAnchor == anchor && shapePreviewLine != null)
            {
                BuildShapeOnSphere(shapePreviewLine, shapeCorner1Local, localHitPos, shapeCorner1Normal);
            }

            if (justPressed && shapeAnchor == anchor)
            {
                if (Vector3.Distance(shapeCorner1Local, localHitPos) < 0.015f)
                {
                    CancelPendingShape();
                    return;
                }

                string toolName = activeTool == AnnotationTool.Circle ? "circle" : "square";
                shapePreviewObj.name = activeTool == AnnotationTool.Circle ? "AnchoredCircle" : "AnchoredSquare";
                strokeHistory.Add(shapePreviewObj);

                SendCompletedStroke(shapeAnchor, shapePreviewLine, toolName);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] ✅ {activeTool} finalized on '{shapeAnchor.name}'!");

                shapePreviewObj = null;
                shapePreviewLine = null;
                shapeAnchor = null;
                isPlacingShape = false;
            }
        }
    }

    private Vector3 GetSphereCenterLocal(Transform anchor, Vector3 samplePointLocal, Vector3 sampleInwardNormalLocal, out float surfaceRadius)
    {
        float baseRadius = 4.0f;
        if (anchor != null)
        {
            CurvedDrawingSurface curved = anchor.GetComponentInChildren<CurvedDrawingSurface>();
            if (curved != null)
                baseRadius = curved.sphereRadius;
        }

        // The drawing surface is a concave bowl wrapping around the user,
        // so the sphere center lies along +inwardNormal (toward the user), NOT -inwardNormal!
        // Subtract the 0.01f surface offset so surfaceRadius matches the exact offset shell.
        surfaceRadius = Mathf.Max(0.5f, baseRadius - 0.01f);
        return samplePointLocal + sampleInwardNormalLocal.normalized * surfaceRadius;
    }

    private void BuildShapeOnSphere(LineRenderer lr, Vector3 corner1Local, Vector3 corner2Local, Vector3 corner1Normal)
    {
        if (Vector3.Distance(corner1Local, corner2Local) < 0.005f)
        {
            lr.positionCount = 2;
            lr.SetPosition(0, corner1Local);
            lr.SetPosition(1, corner1Local);
            return;
        }

        Vector3 center = GetSphereCenterLocal(shapeAnchor, corner1Local, corner1Normal, out float radius);

        // Unit radial vectors from sphere center to each corner (works at any angle, zero Euler inversions)
        Vector3 u1 = (corner1Local - center).normalized;
        Vector3 u2 = (corner2Local - center).normalized;

        // Great-circle midpoint direction between corner 1 and corner 2
        Vector3 midDir = (u1 + u2).normalized;
        if (midDir.sqrMagnitude < 0.001f)
            midDir = u1;

        // Orthonormal tangent basis (right, up) at the midpoint on the sphere
        // Inward normal toward user is -midDir, so right = Cross(Vector3.up, -midDir) = Cross(midDir, Vector3.up)
        Vector3 right = Vector3.Cross(midDir, Vector3.up);
        if (right.sqrMagnitude < 0.001f)
            right = Vector3.Cross(midDir, Vector3.forward);
        right.Normalize();
        Vector3 up = Vector3.Cross(right, midDir).normalized;

        // Decompose corner1 -> corner2 along the great-circle arcs in (right, up)
        // Project u1 and u2 onto the horizontal (right-midDir) and vertical (up-midDir) planes
        Vector3 horiz1 = (u1 - up * Vector3.Dot(u1, up)).normalized;
        Vector3 horiz2 = (u2 - up * Vector3.Dot(u2, up)).normalized;

        Vector3 vert1 = (u1 - right * Vector3.Dot(u1, right)).normalized;
        Vector3 vert2 = (u2 - right * Vector3.Dot(u2, right)).normalized;

        if (activeTool == AnnotationTool.Square)
        {
            // True spherical rectangle:
            // Top & bottom edges follow horizontal great-circle arcs (Slerp between horiz1 & horiz2, tilted by vert1 / vert2)
            // Left & right edges follow vertical great-circle arcs (Slerp between vert1 & vert2, tilted by horiz1 / horiz2)
            Vector3 cBottomLeft  = ProjectOntoSphereGrid(horiz1, vert1, midDir, right, up, center, radius);
            Vector3 cBottomRight = ProjectOntoSphereGrid(horiz2, vert1, midDir, right, up, center, radius);
            Vector3 cTopRight    = ProjectOntoSphereGrid(horiz2, vert2, midDir, right, up, center, radius);
            Vector3 cTopLeft     = ProjectOntoSphereGrid(horiz1, vert2, midDir, right, up, center, radius);

            int edgeSteps = 20;
            List<Vector3> pts = new List<Vector3>(edgeSteps * 4);

            AddSlerpEdge(pts, cBottomLeft,  cBottomRight, edgeSteps, center, radius);
            AddSlerpEdge(pts, cBottomRight, cTopRight,    edgeSteps, center, radius);
            AddSlerpEdge(pts, cTopRight,    cTopLeft,     edgeSteps, center, radius);
            AddSlerpEdge(pts, cTopLeft,     cBottomLeft,  edgeSteps, center, radius);

            lr.loop = true;
            lr.positionCount = pts.Count;
            lr.SetPositions(pts.ToArray());
        }
        else // AnnotationTool.Circle
        {
            // Spherical ellipse sweeping smoothly between horiz1..horiz2 and vert1..vert2
            int segs = Mathf.Max(24, circleSegments);
            Vector3[] pts = new Vector3[segs];

            for (int i = 0; i < segs; i++)
            {
                float theta = (float)i / segs * Mathf.PI * 2f;
                float tx = (Mathf.Cos(theta) + 1f) * 0.5f; // 0..1 between horiz1 and horiz2
                float ty = (Mathf.Sin(theta) + 1f) * 0.5f; // 0..1 between vert1 and vert2

                Vector3 hDir = Vector3.Slerp(horiz1, horiz2, tx);
                Vector3 vDir = Vector3.Slerp(vert1, vert2, ty);

                pts[i] = ProjectOntoSphereGrid(hDir, vDir, midDir, right, up, center, radius);
            }

            lr.loop = true;
            lr.positionCount = segs;
            lr.SetPositions(pts);
        }
    }

    private Vector3 ProjectOntoSphereGrid(
        Vector3 horizDir,
        Vector3 vertDir,
        Vector3 midDir,
        Vector3 right,
        Vector3 up,
        Vector3 center,
        float radius)
    {
        // Combine horizontal direction component and vertical direction component cleanly in 3D without Euler angles
        float x = Vector3.Dot(horizDir, right);
        float y = Vector3.Dot(vertDir, up);
        float zh = Vector3.Dot(horizDir, midDir);
        float zv = Vector3.Dot(vertDir, midDir);
        float z = (zh + zv) * 0.5f;

        Vector3 dir = (right * x + up * y + midDir * z).normalized;
        return center + dir * radius;
    }

    private void AddSlerpEdge(List<Vector3> pts, Vector3 startPos, Vector3 endPos, int steps, Vector3 center, float radius)
    {
        Vector3 dirA = (startPos - center).normalized;
        Vector3 dirB = (endPos - center).normalized;

        for (int i = 0; i < steps; i++)
        {
            float t = (float)i / steps;
            Vector3 dir = Vector3.Slerp(dirA, dirB, t).normalized;
            pts.Add(center + dir * radius);
        }
    }

    private void CancelPendingShape()
    {
        if (shapePreviewObj != null)
        {
            Destroy(shapePreviewObj);
        }
        shapePreviewObj = null;
        shapePreviewLine = null;
        shapeAnchor = null;
        isPlacingShape = false;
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

        Vector3 tipPos = endLocal + endNormal * 0.002f;
        Vector3 tailPos = startLocal + startNormal * 0.002f;

        Vector3 sphereCenterLocal = GetSphereCenterLocal(arrowAnchor, tailPos, startNormal, out _);

        Vector3 v0 = tailPos - sphereCenterLocal;
        Vector3 v1 = tipPos - sphereCenterLocal;

        int segments = Mathf.Clamp(Mathf.CeilToInt(length / 0.08f), 2, 24);
        shaft.positionCount = segments + 1;
        shaft.SetPosition(0, tailPos);

        for (int i = 1; i < segments; i++)
        {
            float t = (float)i / segments;
            Vector3 p = sphereCenterLocal + Vector3.Slerp(v0, v1, t);
            shaft.SetPosition(i, p);
        }

        shaft.SetPosition(segments, tipPos);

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

        if (line.loop && positions.Length > 1)
        {
            payload.localPoints.Add(positions[0]);
        }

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
        if (shapePreviewObj != null) Destroy(shapePreviewObj);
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