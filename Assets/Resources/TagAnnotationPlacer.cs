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
using UnityEngine.XR.Interaction.Toolkit.Samples.SpatialKeyboard;

[Serializable]
public class StrokePayload
{
    public int tagId;
    public string toolType = "draw";
    public string colorHex;
    public float width;
    public List<Vector3> localPoints = new List<Vector3>();

    // Optional fields populated for "textbox" annotations
    public string text;
    public Vector3 localCenter;
    public Quaternion localRotation;
    public Vector2 boxSizeMeters;
}

public class TagAnnotationPlacer : MonoBehaviour
{
    public enum AnnotationTool
    {
        Draw,
        Arrow,
        Circle,
        Square,
        Text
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
    public Image textToolImage;
    [Tooltip("Sprite used when a tool is NOT selected (e.g. rounded_20_border_dark_0)")]
    public Sprite defaultToolSprite;
    [Tooltip("Sprite used when a tool IS selected (with your custom border)")]
    public Sprite activeToolSprite;

    [Header("Active Tool Icon & Text Colors")]
    public Color activeToolContentColor = new Color(0.20f, 0.58f, 1f, 1f);
    public Color idleToolContentColor = new Color(0.25f, 0.25f, 0.25f, 1f);

    [Header("Text Box Tool Settings")]
    [Tooltip("Assign your 9-sliced rounded background sprite for placed text boxes")]
    public Sprite textBoxSprite;
    [Tooltip("Light, translucent fill so the feed stays visible behind the note")]
    public Color textBoxFillColor = new Color(0.97f, 0.98f, 1f, 0.50f);
    [Tooltip("Colour of the annotation text inside a text box")]
    public Color textBoxTextColor = Color.black;
    public TMP_FontAsset textBoxFont;
    public float textBoxFontSize = 72f;
    public float textPaddingPixels = 32f;
    [Tooltip("Pixels per meter for World Space text boxes (higher = crisper text)")]
    public float textPixelsPerMeter = 1000f;

    [Header("Spatial Keyboard (XR Interaction Toolkit)")]
    [Tooltip("The 'XRI Global Keyboard Manager' in the scene. Leave empty to use the one in the scene automatically.")]
    public GlobalNonNativeKeyboard spatialKeyboardManager;
    [Tooltip("Optional scene XRKeyboard. Leave empty to use the keyboard spawned by the Global Keyboard Manager.")]
    public XRKeyboard spatialKeyboard;

    [Header("Spatial Keyboard Theme")]
    [Tooltip("Restyle the XRI spatial keyboard to a light theme with dark letters.")]
    public bool applySpatialKeyboardTheme = true;
    public Color keyboardPanelColor = new Color(0.97f, 0.98f, 1f, 0.94f);
    public Color keyboardKeyColor = Color.white;
    public Color keyboardKeyHighlightColor = new Color(0.80f, 0.90f, 1f, 1f);
    public Color keyboardKeyPressedColor = new Color(0.20f, 0.52f, 0.98f, 1f);
    public Color keyboardTextColor = new Color(0.08f, 0.10f, 0.16f, 1f);
    public Color keyboardAccentColor = new Color(0.20f, 0.52f, 0.98f, 1f);

    [Header("Session Info Labels (assign TMP texts from your toolbox)")]
    [Tooltip("Optional toolbox label that receives ANOMALY_TYPE")]
    public TMP_Text anomalyTypeLabel;
    [Tooltip("Optional toolbox label that receives BUSINESS_NAME")]
    public TMP_Text businessNameLabel;
    [Tooltip("Optional toolbox label that receives FACTORY_NAME")]
    public TMP_Text factoryNameLabel;
    [Tooltip("Optional toolbox label that receives MACHINE")]
    public TMP_Text machineLabel;
    [Tooltip("Optional single label that receives all four values on separate lines")]
    public TMP_Text sessionInfoLabel;
    [Tooltip("Optional EXIT button. Its onClick is wired to CloseToAnomalies() automatically.")]
    public Button exitButton;

    [Header("Undo Keybind (Right Controller Side / Grip Button)")]
    public InputActionProperty undoAction;

    [Header("Brush & Shape Settings")]
    public AnnotationTool activeTool = AnnotationTool.Draw;
    public Color activeDrawColor = Color.red;
    public float strokeWidth = 0.015f;

    [Header("Stroke Smoothing (hand tremor filter)")]
    [Tooltip("Low-pass filter time constant in seconds. Higher = smoother line, but it lags behind the hand a little.")]
    [Range(0f, 0.25f)]
    public float strokeSmoothingSeconds = 0.055f;
    [Tooltip("Minimum world distance between recorded points. Larger = fewer points and less jitter.")]
    public float minPointDistance = 0.012f;
    [Tooltip("Extra smoothing passes applied to the finished freehand stroke")]
    [Range(0, 3)]
    public int strokeFinalSmoothingPasses = 1;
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

    // Stroke smoothing state
    private Vector3 smoothedStrokeWorldPos;
    private Vector3 lastAppendedStrokeWorldPos;
    private bool hasLastAppendedStrokePoint = false;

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

    // 2-Click Text Box state
    private bool isPlacingTextBox = false;
    private Transform textBoxAnchor;
    private Vector3 textCorner1Local;
    private Vector3 textCorner1Normal;
    private TextBoxAnnotation activeTextBoxPreview;
    private TextBoxAnnotation editingTextBox;
    private XRKeyboard activeSpatialKeyboard;
    private string editorTypingBuffer = "";
    private string editingOriginalText = "";

    private const string TextBoxPlaceholder = "Tap trigger & type...";

    private readonly List<GameObject> strokeHistory = new List<GameObject>();
    private readonly List<TextBoxAnnotation> textBoxes = new List<TextBoxAnnotation>();

    private GameObject aimPointerInstance;
    private Renderer aimPointerRenderer;

    private ClientWebSocket drawSocket;
    private CancellationTokenSource cts;
    private string activeDrawServerUrl;

    private class TextBoxAnnotation
    {
        public GameObject rootObj;
        public Transform anchor;
        public RectTransform canvasRect;
        public Image bgImage;
        public TextMeshProUGUI tmpText;
        public Vector3 topCenterLocal;
        public Vector3 inwardNormalLocal;
        public Quaternion baseLocalRotation;
        public float minWidthMeters;
        public float minHeightMeters;
        public Color textColor;
    }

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

        if (exitButton != null)
        {
            exitButton.onClick.RemoveListener(CloseToAnomalies);
            exitButton.onClick.AddListener(CloseToAnomalies);
        }

        RefreshSessionInfo();

        activeDrawServerUrl = ResolveDrawServerUrl();
        await ConnectDrawSocket();
    }

    /// <summary>
    /// Copies the values received through the launch intent into the toolbox labels
    /// assigned in the Inspector. Safe to call again if the session changes.
    /// </summary>
    public void RefreshSessionInfo()
    {
        SetSessionLabel(anomalyTypeLabel, IntentReceiver.AnomalyType);
        SetSessionLabel(businessNameLabel, IntentReceiver.BusinessName);
        SetSessionLabel(factoryNameLabel, IntentReceiver.FactoryName);
        SetSessionLabel(machineLabel, IntentReceiver.Machine);

        if (sessionInfoLabel != null)
        {
            sessionInfoLabel.text =
                $"ANOMALY: {SessionValue(IntentReceiver.AnomalyType)}\n" +
                $"BUSINESS: {SessionValue(IntentReceiver.BusinessName)}\n" +
                $"FACTORY: {SessionValue(IntentReceiver.FactoryName)}\n" +
                $"MACHINE: {SessionValue(IntentReceiver.Machine)}";
        }

        if (enableDebugLogs)
            Debug.Log("[TagPlacer] Toolbox session labels refreshed.");
    }

    private static void SetSessionLabel(TMP_Text label, string value)
    {
        if (label != null)
            label.text = SessionValue(value);
    }

    private static string SessionValue(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();
    }

    /// <summary>
    /// Closes the Unity activity so the host (Jetpack Compose) app comes back to the front
    /// on its anomalies page. Also wired to the EXIT button in the hand toolbox.
    /// </summary>
    public void CloseToAnomalies()
    {
        Debug.Log("[TagPlacer] Exiting Unity and returning to the anomalies page.");

#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            {
                AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                if (activity != null)
                {
                    AndroidJavaRunnable finishOnUiThread = new AndroidJavaRunnable(() => activity.Call("finish"));
                    activity.Call("runOnUiThread", finishOnUiThread);
                    return;
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[TagPlacer] Could not close the Unity activity: {ex.Message}");
        }

        Application.Quit();
#elif UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    // --- PUBLIC UI METHODS FOR TOOL SELECTION ---

    public void SelectDrawTool()   => SetActiveTool(AnnotationTool.Draw);
    public void SelectArrowTool()  => SetActiveTool(AnnotationTool.Arrow);
    public void SelectCircleTool() => SetActiveTool(AnnotationTool.Circle);
    public void SelectSquareTool() => SetActiveTool(AnnotationTool.Square);
    public void SelectTextTool()   => SetActiveTool(AnnotationTool.Text);

    public void SetActiveTool(AnnotationTool newTool)
    {
        CancelPendingArrow();
        CancelPendingShape();
        CancelPendingTextBox();
        CloseKeyboardEditing(sendFinalPayload: true);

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
        UpdateSingleToolVisual(textToolImage,   activeTool == AnnotationTool.Text);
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
            if (enableDebugLogs) Debug.Log("[TagPlacer] ↩️ Cancelled pending arrow placement.");
            return;
        }

        if (isPlacingShape)
        {
            CancelPendingShape();
            if (enableDebugLogs) Debug.Log($"[TagPlacer] ↩️ Cancelled pending {activeTool} placement.");
            return;
        }

        if (isPlacingTextBox)
        {
            CancelPendingTextBox();
            if (enableDebugLogs) Debug.Log("[TagPlacer] ↩️ Cancelled pending text box placement.");
            return;
        }

        CloseKeyboardEditing(sendFinalPayload: false);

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

        textBoxes.RemoveAll(box => box == null || box.rootObj == null || box.rootObj == lastStroke);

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
        // The session token is required: without it the server rejects the handshake.
        if (!IntentReceiver.HasSessionToken)
        {
            Debug.LogError("[TagPlacer] No session token from the launch intent. Draw socket not connected.");
            return;
        }

        cts = new CancellationTokenSource();
        drawSocket = new ClientWebSocket();

        drawSocket.Options.SetRequestHeader(
            "Authorization",
            $"Bearer {IntentReceiver.LaravelSessionToken}"
        );

        string authenticatedUrl = IntentReceiver.BuildAuthenticatedUrl(activeDrawServerUrl);

        try
        {
            await drawSocket.ConnectAsync(new Uri(authenticatedUrl), cts.Token);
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

        // While a text box is being edited, the ray belongs to the spatial keyboard.
        if (editingTextBox != null)
        {
            UpdateAimPointer(false, Vector3.zero, Vector3.up, 0);
            return;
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

        // Text tool: pointing at a finished note selects it for editing instead of
        // starting another box. Only boxes that were already finalized are considered.
        if (activeTool == AnnotationTool.Text && !isPlacingTextBox &&
            TryGetTextBoxUnderRay(rightHandRayOrigin.position, rightHandRayOrigin.forward,
                out TextBoxAnnotation hoveredBox, out Vector3 boxHitPoint))
        {
            UpdateAimPointer(true, boxHitPoint, -rightHandRayOrigin.forward, hoveredBox.rootObj.layer);

            if (justPressed)
                OpenTextBoxForEdit(hoveredBox);

            return;
        }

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
            else if (activeTool == AnnotationTool.Text)
            {
                HandleTextBoxTool(anchor, hit.point, hit.normal, justPressed);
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

    // --- 2-CLICK ROUNDED TEXT BOX WITH AUTO VERTICAL EXPANSION ---

    private void HandleTextBoxTool(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal, bool justPressed)
    {
        Vector3 inwardNormal = Vector3.Dot(worldHitNormal, rightHandRayOrigin.forward) > 0f
            ? -worldHitNormal
            : worldHitNormal;

        // Offset 1.5cm in front of the drawing surface so text boxes sit slightly above strokes without z-fighting
        Vector3 worldOffsetPoint = worldHitPoint + inwardNormal * 0.015f;
        Vector3 localHitPos = anchor.InverseTransformPoint(worldOffsetPoint);
        Vector3 localHitNormal = anchor.InverseTransformDirection(inwardNormal).normalized;

        if (!isPlacingTextBox)
        {
            if (justPressed)
            {
                // Finish any previously open keyboard session first
                CloseKeyboardEditing(sendFinalPayload: true);

                isPlacingTextBox = true;
                textBoxAnchor = anchor;
                textCorner1Local = localHitPos;
                textCorner1Normal = localHitNormal;

                activeTextBoxPreview = CreateTextBoxVisual(anchor, "TextBoxPreview");
                UpdateTextBoxBounds(activeTextBoxPreview, textCorner1Local, textCorner1Local, textCorner1Normal);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] 📝 TextBox corner 1 placed on '{anchor.name}'. Click opposite corner.");
            }
        }
        else
        {
            if (textBoxAnchor == anchor && activeTextBoxPreview != null)
            {
                UpdateTextBoxBounds(activeTextBoxPreview, textCorner1Local, localHitPos, textCorner1Normal);
            }

            if (justPressed && textBoxAnchor == anchor)
            {
                if (Vector3.Distance(textCorner1Local, localHitPos) < 0.03f)
                {
                    CancelPendingTextBox();
                    return;
                }

                activeTextBoxPreview.rootObj.name = "AnchoredTextBox";
                strokeHistory.Add(activeTextBoxPreview.rootObj);

                TextBoxAnnotation finalizedBox = activeTextBoxPreview;
                activeTextBoxPreview = null;
                textBoxAnchor = null;
                isPlacingTextBox = false;

                textBoxes.Add(finalizedBox);

                // Open text entry immediately so the user can type into the new rounded box
                OpenKeyboardForTextBox(finalizedBox);

                if (enableDebugLogs)
                    Debug.Log($"[TagPlacer] ✅ TextBox finalized ({finalizedBox.minWidthMeters:F2}m × {finalizedBox.minHeightMeters:F2}m). Keyboard opened.");
            }
        }
    }

    private TextBoxAnnotation CreateTextBoxVisual(Transform anchor, string objName)
    {
        GameObject rootObj = new GameObject(objName);
        rootObj.layer = anchor.gameObject.layer;
        rootObj.transform.SetParent(anchor, false);

        Canvas canvas = rootObj.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;

        RectTransform canvasRect = rootObj.GetComponent<RectTransform>();
        // Pivot at top-center (0.5, 1.0) so vertical expansion grows downward while top edge stays pinned!
        canvasRect.pivot = new Vector2(0.5f, 1.0f);
        canvasRect.localScale = Vector3.one / textPixelsPerMeter;

        // Rounded 9-sliced background Image
        GameObject bgObj = new GameObject("Background");
        bgObj.layer = anchor.gameObject.layer;
        bgObj.transform.SetParent(rootObj.transform, false);

        RectTransform bgRect = bgObj.AddComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;

        Image bgImage = bgObj.AddComponent<Image>();
        bgImage.sprite = textBoxSprite;
        bgImage.type = Image.Type.Sliced; // Keeps rounded corners crisp at any box width/height
        bgImage.color = textBoxFillColor;

        // TextMeshProUGUI child with word-wrapping enabled
        GameObject textObj = new GameObject("Label");
        textObj.layer = anchor.gameObject.layer;
        textObj.transform.SetParent(bgObj.transform, false);

        RectTransform textRect = textObj.AddComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(textPaddingPixels, textPaddingPixels);
        textRect.offsetMax = new Vector2(-textPaddingPixels, -textPaddingPixels);

        TextMeshProUGUI tmp = textObj.AddComponent<TextMeshProUGUI>();
        TMP_FontAsset font = textBoxFont != null ? textBoxFont : TMP_Settings.defaultFontAsset;
        if (font != null) tmp.font = font;
        tmp.fontSize = textBoxFontSize;
        tmp.color = textBoxTextColor;
        tmp.textWrappingMode = TextWrappingModes.Normal;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.alignment = TextAlignmentOptions.TopLeft;
        tmp.text = TextBoxPlaceholder;

        return new TextBoxAnnotation
        {
            rootObj = rootObj,
            anchor = anchor,
            canvasRect = canvasRect,
            bgImage = bgImage,
            tmpText = tmp,
            textColor = textBoxTextColor
        };
    }

    private void UpdateTextBoxBounds(TextBoxAnnotation box, Vector3 corner1Local, Vector3 corner2Local, Vector3 corner1Normal)
    {
        Vector3 center = GetSphereCenterLocal(box.anchor, corner1Local, corner1Normal, out float radius);

        Vector3 u1 = (corner1Local - center).normalized;
        Vector3 u2 = (corner2Local - center).normalized;
        Vector3 midDir = (u1 + u2).normalized;
        if (midDir.sqrMagnitude < 0.001f) midDir = u1;

        // Inward normal toward the viewer is -midDir
        Vector3 inwardNorm = -midDir;

        Vector3 right = Vector3.Cross(midDir, Vector3.up);
        if (right.sqrMagnitude < 0.001f)
            right = Vector3.Cross(midDir, Vector3.forward);
        right.Normalize();
        Vector3 up = Vector3.Cross(right, midDir).normalized;

        // Arc lengths along the sphere between the two opposite corners
        Vector3 horiz1 = (u1 - up * Vector3.Dot(u1, up)).normalized;
        Vector3 horiz2 = (u2 - up * Vector3.Dot(u2, up)).normalized;
        float horizAngleRad = Vector3.Angle(horiz1, horiz2) * Mathf.Deg2Rad;
        float widthMeters = Mathf.Max(0.15f, horizAngleRad * radius);

        Vector3 vert1 = (u1 - right * Vector3.Dot(u1, right)).normalized;
        Vector3 vert2 = (u2 - right * Vector3.Dot(u2, right)).normalized;
        float vertAngleRad = Vector3.Angle(vert1, vert2) * Mathf.Deg2Rad;
        float heightMeters = Mathf.Max(0.06f, vertAngleRad * radius);

        // Find the top-center edge on the sphere so vertical overflow expands downward cleanly
        float dot1 = Vector3.Dot(u1, up);
        float dot2 = Vector3.Dot(u2, up);
        Vector3 topVertDir = dot1 >= dot2 ? vert1 : vert2;
        Vector3 topCenterDir = Vector3.Slerp(midDir, topVertDir, 0.5f);
        // Project topCenterDir to match the exact top latitude and center longitude
        float topY = Vector3.Dot(topVertDir, up);
        float topZ = Vector3.Dot(topVertDir, midDir);
        Vector3 exactTopCenterDir = (up * topY + midDir * topZ).normalized;

        box.topCenterLocal = center + exactTopCenterDir * radius;
        box.inwardNormalLocal = inwardNorm;
        // World Space Canvas front face points along -forward, so look along -inwardNorm (= midDir)
        box.baseLocalRotation = Quaternion.LookRotation(midDir, up);
        box.minWidthMeters = widthMeters;
        box.minHeightMeters = heightMeters;

        box.rootObj.transform.localPosition = box.topCenterLocal;
        box.rootObj.transform.localRotation = box.baseLocalRotation;

        RecalculateTextBoxVerticalFit(box);
    }

    private void RecalculateTextBoxVerticalFit(TextBoxAnnotation box)
    {
        if (box == null || box.canvasRect == null || box.tmpText == null) return;

        float widthPx = box.minWidthMeters * textPixelsPerMeter;
        float minHeightPx = box.minHeightMeters * textPixelsPerMeter;
        float innerTextWidthPx = Mathf.Max(20f, widthPx - textPaddingPixels * 2f);

        // Force TMP to calculate wrapped height for the fixed box width
        box.tmpText.ForceMeshUpdate();
        Vector2 preferred = box.tmpText.GetPreferredValues(box.tmpText.text, innerTextWidthPx, Mathf.Infinity);
        float requiredHeightPx = preferred.y + textPaddingPixels * 2f;

        // Expand vertically if text exceeds the user-defined height; never shrink below minHeightPx
        float finalHeightPx = Mathf.Max(minHeightPx, requiredHeightPx);
        box.canvasRect.sizeDelta = new Vector2(widthPx, finalHeightPx);
    }

    private void OpenKeyboardForTextBox(TextBoxAnnotation box)
    {
        editingTextBox = box;
        if (box.tmpText.text == TextBoxPlaceholder)
            box.tmpText.text = "";

        editorTypingBuffer = box.tmpText.text;
        editingOriginalText = editorTypingBuffer;
        RecalculateTextBoxVerticalFit(box);

        XRKeyboard keyboard = ResolveSpatialKeyboard();
        if (keyboard == null)
        {
            Debug.LogError("[TagPlacer] No XR spatial keyboard found. Add the 'XRI Global Keyboard Manager' prefab to the scene or assign one on TagAnnotationPlacer.");
            return;
        }

        activeSpatialKeyboard = keyboard;

        keyboard.onTextUpdated.AddListener(OnSpatialTextUpdated);
        keyboard.onTextSubmitted.AddListener(OnSpatialTextSubmitted);
        keyboard.onClosed.AddListener(OnSpatialClosed);
        keyboard.submitOnEnter = true;
        keyboard.closeOnSubmit = true;

        GlobalNonNativeKeyboard manager = ResolveKeyboardManager();
        if (manager != null && manager.keyboard == keyboard)
        {
            // Let the XRI manager put the keyboard in front of the camera and open it.
            if (manager.cameraTransform == null)
            {
                Transform view = ResolveViewTransform();
                if (view != null)
                    manager.cameraTransform = view;
            }

            manager.ShowKeyboard(editorTypingBuffer);
        }
        else
        {
            keyboard.Open(editorTypingBuffer);
        }

        if (applySpatialKeyboardTheme)
            StyleSpatialKeyboard(keyboard);

        HideSpatialKeyboardHandles(keyboard);

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] ⌨️ Spatial keyboard opened for text box ({editorTypingBuffer.Length} chars).");
    }

    private GlobalNonNativeKeyboard ResolveKeyboardManager()
    {
        return spatialKeyboardManager != null ? spatialKeyboardManager : GlobalNonNativeKeyboard.instance;
    }

    private XRKeyboard ResolveSpatialKeyboard()
    {
        if (spatialKeyboard != null)
            return spatialKeyboard;

        GlobalNonNativeKeyboard manager = ResolveKeyboardManager();
        return manager != null ? manager.keyboard : null;
    }

    private Transform ResolveViewTransform()
    {
        if (Camera.main != null)
            return Camera.main.transform;

        Camera[] cameras = Camera.allCameras;
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera cam = cameras[i];
            if (cam == null || cam.targetTexture != null) continue;
            if (cam.stereoTargetEye != StereoTargetEyeMask.None) return cam.transform;
        }

        for (int i = 0; i < cameras.Length; i++)
        {
            Camera cam = cameras[i];
            if (cam != null && cam.targetTexture == null) return cam.transform;
        }

        return rightHandRayOrigin != null ? rightHandRayOrigin.root : null;
    }

    private void OpenTextBoxForEdit(TextBoxAnnotation box)
    {
        if (box == null || editingTextBox != null) return;

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] ✏️ Editing text box on '{(box.anchor != null ? box.anchor.name : "?")}'.");

        OpenKeyboardForTextBox(box);
    }

    /// <summary>
    /// True when the ray crosses the flat rectangle of a finished text box. This is done in
    /// the box's local space instead of with a collider so notes never block drawing or the
    /// two-click placement raycasts.
    /// </summary>
    private bool TryGetTextBoxUnderRay(
        Vector3 worldOrigin,
        Vector3 worldDirection,
        out TextBoxAnnotation hitBox,
        out Vector3 hitPoint)
    {
        hitBox = null;
        hitPoint = Vector3.zero;
        float bestDistance = float.MaxValue;

        for (int i = textBoxes.Count - 1; i >= 0; i--)
        {
            TextBoxAnnotation box = textBoxes[i];
            if (box == null || box.rootObj == null || box.canvasRect == null)
            {
                textBoxes.RemoveAt(i);
                continue;
            }

            Transform boxTransform = box.rootObj.transform;
            Vector3 localOrigin = boxTransform.InverseTransformPoint(worldOrigin);
            Vector3 localDirection = boxTransform.InverseTransformDirection(worldDirection);

            if (Mathf.Abs(localDirection.z) < 0.00001f) continue;

            float distanceAlongRay = -localOrigin.z / localDirection.z;
            if (distanceAlongRay <= 0f) continue;

            Vector3 localPoint = localOrigin + localDirection * distanceAlongRay;
            Vector2 size = box.canvasRect.sizeDelta;

            // The RectTransform pivot sits at the top-centre, so the rect is
            // x in [-w/2, w/2] and y in [-h, 0].
            if (localPoint.x < -size.x * 0.5f || localPoint.x > size.x * 0.5f) continue;
            if (localPoint.y < -size.y || localPoint.y > 0f) continue;

            Vector3 worldPoint = boxTransform.TransformPoint(localPoint);
            float distance = Vector3.Distance(worldOrigin, worldPoint);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                hitBox = box;
                hitPoint = worldPoint;
            }
        }

        return hitBox != null;
    }

    private void OnSpatialTextUpdated(KeyboardTextEventArgs args)
    {
        if (editingTextBox == null) return;

        string text = args.keyboardText ?? string.Empty;

        // Some layouts insert a carriage return instead of submitting: treat it as Enter.
        if (text.IndexOf('\r') >= 0)
        {
            editorTypingBuffer = text.Replace("\r", string.Empty);
            ApplyTypedText(editorTypingBuffer);
            CloseKeyboardEditing(sendFinalPayload: true);
            return;
        }

        editorTypingBuffer = text;
        ApplyTypedText(editorTypingBuffer);
    }

    private void OnSpatialTextSubmitted(KeyboardTextEventArgs args)
    {
        if (editingTextBox == null) return;

        editorTypingBuffer = (args.keyboardText ?? editorTypingBuffer).Replace("\r", string.Empty);
        ApplyTypedText(editorTypingBuffer);

        XRKeyboard keyboard = activeSpatialKeyboard;
        DetachSpatialKeyboard();
        FinalizeEditing(sendFinalPayload: true);

        // Make sure Enter hides the keyboard even if the prefab has Close On Submit off.
        if (keyboard != null && keyboard.isOpen)
            keyboard.Close(false);
    }

    private void OnSpatialClosed(KeyboardTextEventArgs args)
    {
        // The keyboard was hidden (Hide key) without Enter: commit whatever was typed.
        if (editingTextBox == null) return;

        DetachSpatialKeyboard();
        FinalizeEditing(sendFinalPayload: true);
    }

    private void ApplyTypedText(string text)
    {
        if (editingTextBox == null) return;

        editingTextBox.tmpText.text = text;
        RecalculateTextBoxVerticalFit(editingTextBox);
    }

    private void CancelKeyboardEditing()
    {
        if (editingTextBox != null)
        {
            editingTextBox.tmpText.text = editingOriginalText;

            // A brand-new box that was never typed into should not be left behind.
            if (string.IsNullOrWhiteSpace(editingOriginalText))
            {
                strokeHistory.Remove(editingTextBox.rootObj);
                textBoxes.Remove(editingTextBox);
                Destroy(editingTextBox.rootObj);
                editingTextBox = null;
            }
        }

        CloseKeyboardEditing(sendFinalPayload: false);
    }

    private void CloseKeyboardEditing(bool sendFinalPayload)
    {
        XRKeyboard keyboard = activeSpatialKeyboard;
        DetachSpatialKeyboard();

        if (keyboard != null && keyboard.isOpen)
            keyboard.Close();

        FinalizeEditing(sendFinalPayload);
    }

    private void DetachSpatialKeyboard()
    {
        XRKeyboard keyboard = activeSpatialKeyboard;
        activeSpatialKeyboard = null;
        if (keyboard == null) return;

        keyboard.onTextUpdated.RemoveListener(OnSpatialTextUpdated);
        keyboard.onTextSubmitted.RemoveListener(OnSpatialTextSubmitted);
        keyboard.onClosed.RemoveListener(OnSpatialClosed);
    }

    private void StyleSpatialKeyboard(XRKeyboard keyboard)
    {
        if (keyboard == null) return;

        Transform root = keyboard.transform;

        // Light panel, accent border and light input preview bar.
        SetImageColorByName(root, "Background", keyboardPanelColor);
        SetImageColorByName(root, "PanelOutline", keyboardAccentColor);
        SetImageColorByName(root, "Input Field", new Color(0.90f, 0.93f, 0.98f, 1f));

        Transform inputField = FindChildByName(root, "Input Field");
        if (inputField != null)
        {
            foreach (TMP_Text text in inputField.GetComponentsInChildren<TMP_Text>(true))
            {
                bool isPlaceholder = text.name == "Placeholder";
                text.color = isPlaceholder
                    ? new Color(0.45f, 0.48f, 0.55f, 1f)
                    : keyboardTextColor;
            }
        }

        // Keys: white pills with dark letters/icons and a blue press state.
        foreach (XRKeyboardKey key in keyboard.GetComponentsInChildren<XRKeyboardKey>(true))
        {
            if (key == null) continue;

            if (key.targetGraphic is Image background)
                background.color = keyboardKeyColor;

            ColorBlock colors = key.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = keyboardKeyHighlightColor;
            colors.pressedColor = keyboardKeyPressedColor;
            colors.selectedColor = keyboardKeyPressedColor;
            colors.disabledColor = new Color(0.72f, 0.75f, 0.80f, 0.55f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.08f;
            key.colors = colors;
            key.transition = Selectable.Transition.ColorTint;

            if (key.textComponent != null)
                key.textComponent.color = keyboardTextColor;

            if (key.iconComponent != null)
                key.iconComponent.color = keyboardTextColor;

            if (key.highlightComponent != null)
                key.highlightComponent.color = keyboardAccentColor;
        }
    }

    // The sample's grab/scale handles use built-in shaders (pink in URP) and need grab
    // interactors the rig does not have, so hide them; the keyboard is placed in front of
    // the camera by the Global Keyboard Manager when it opens.
    private static void HideSpatialKeyboardHandles(XRKeyboard keyboard)
    {
        if (keyboard == null) return;

        Transform root = keyboard.transform;
        while (root.parent != null &&
               root.parent.name.IndexOf("Keyboard", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            root = root.parent;
        }

        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t == root) continue;

            string n = t.name;
            if (n.IndexOf("Handle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Affordance", StringComparison.OrdinalIgnoreCase) >= 0 ||
                n.IndexOf("Manipulator", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                t.gameObject.SetActive(false);
            }
        }
    }

    private static Transform FindChildByName(Transform root, string name)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, name, StringComparison.Ordinal))
                return t;
        }
        return null;
    }

    private static void SetImageColorByName(Transform root, string name, Color color)
    {
        Transform t = FindChildByName(root, name);
        if (t == null) return;

        Image image = t.GetComponent<Image>();
        if (image != null)
            image.color = color;
    }

    private void FinalizeEditing(bool sendFinalPayload)
    {
        if (editingTextBox == null) return;

        TextBoxAnnotation box = editingTextBox;
        editingTextBox = null;

        if (!sendFinalPayload) return;

        if (string.IsNullOrWhiteSpace(box.tmpText.text))
        {
            // Remove empty text boxes cleanly
            strokeHistory.Remove(box.rootObj);
            textBoxes.Remove(box);
            Destroy(box.rootObj);
        }
        else if (box.tmpText.text != editingOriginalText)
        {
            // Re-sending an unchanged note would just duplicate it on the server.
            SendCompletedTextBox(box);
        }
    }

    private void CancelPendingTextBox()
    {
        if (activeTextBoxPreview != null && activeTextBoxPreview.rootObj != null)
        {
            Destroy(activeTextBoxPreview.rootObj);
        }
        activeTextBoxPreview = null;
        textBoxAnchor = null;
        isPlacingTextBox = false;
    }

    private void SendCompletedTextBox(TextBoxAnnotation box)
    {
        if (box == null || box.anchor == null) return;

        int tagId = ExtractTagId(box.anchor);
        float finalWidthMeters = box.canvasRect.sizeDelta.x / textPixelsPerMeter;
        float finalHeightMeters = box.canvasRect.sizeDelta.y / textPixelsPerMeter;

        // Center in local space (accounting for downward vertical expansion from topCenterLocal)
        Vector3 localDown = box.baseLocalRotation * Vector3.down;
        Vector3 centerLocal = box.topCenterLocal + localDown * (finalHeightMeters * 0.5f);

        StrokePayload payload = new StrokePayload
        {
            tagId = tagId,
            toolType = "textbox",
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(box.textColor),
            width = strokeWidth,
            text = box.tmpText.text,
            localCenter = centerLocal,
            localRotation = box.baseLocalRotation,
            boxSizeMeters = new Vector2(finalWidthMeters, finalHeightMeters)
        };

        string json = JsonUtility.ToJson(payload);
        _ = SendDrawMessageAsync(json);

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] 📤 Sent TextBox '{box.tmpText.text}' ({finalWidthMeters:F2}m × {finalHeightMeters:F2}m)");
    }

    // --- 2-CLICK CIRCLE & SQUARE (3D VECTOR MATH ON CONCAVE SPHERE) ---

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

        Vector3 u1 = (corner1Local - center).normalized;
        Vector3 u2 = (corner2Local - center).normalized;

        Vector3 midDir = (u1 + u2).normalized;
        if (midDir.sqrMagnitude < 0.001f)
            midDir = u1;

        Vector3 right = Vector3.Cross(midDir, Vector3.up);
        if (right.sqrMagnitude < 0.001f)
            right = Vector3.Cross(midDir, Vector3.forward);
        right.Normalize();
        Vector3 up = Vector3.Cross(right, midDir).normalized;

        Vector3 horiz1 = (u1 - up * Vector3.Dot(u1, up)).normalized;
        Vector3 horiz2 = (u2 - up * Vector3.Dot(u2, up)).normalized;

        Vector3 vert1 = (u1 - right * Vector3.Dot(u1, right)).normalized;
        Vector3 vert2 = (u2 - right * Vector3.Dot(u2, right)).normalized;

        if (activeTool == AnnotationTool.Square)
        {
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
            int segs = Mathf.Max(24, circleSegments);
            Vector3[] pts = new Vector3[segs];

            for (int i = 0; i < segs; i++)
            {
                float theta = (float)i / segs * Mathf.PI * 2f;
                float tx = (Mathf.Cos(theta) + 1f) * 0.5f;
                float ty = (Mathf.Sin(theta) + 1f) * 0.5f;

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

        Vector3 firstPoint = worldHitPoint + worldHitNormal * 0.01f;
        smoothedStrokeWorldPos = firstPoint;
        lastAppendedStrokeWorldPos = firstPoint;
        hasLastAppendedStrokePoint = true;
        AppendStrokePoint(anchor, firstPoint, force: true);
    }

    private void AddPointToStroke(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal)
    {
        Vector3 worldOffsetPoint = worldHitPoint + worldHitNormal * 0.01f;

        // Low-pass filter: removes the high-frequency hand tremor while keeping the overall shape.
        if (strokeSmoothingSeconds > 0.0001f)
        {
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            float alpha = 1f - Mathf.Exp(-dt / strokeSmoothingSeconds);
            smoothedStrokeWorldPos = Vector3.Lerp(smoothedStrokeWorldPos, worldOffsetPoint, alpha);
        }
        else
        {
            smoothedStrokeWorldPos = worldOffsetPoint;
        }

        AppendStrokePoint(anchor, smoothedStrokeWorldPos, force: false);
    }

    private void AppendStrokePoint(Transform anchor, Vector3 worldPoint, bool force)
    {
        if (currentLine == null || anchor == null) return;

        float minDistance = Mathf.Max(0.0005f, minPointDistance);
        if (!force && hasLastAppendedStrokePoint &&
            Vector3.Distance(lastAppendedStrokeWorldPos, worldPoint) < minDistance)
            return;

        Vector3 localPos = anchor.InverseTransformPoint(worldPoint);

        pointCount++;
        currentLine.positionCount = pointCount;
        currentLine.SetPosition(pointCount - 1, localPos);

        lastAppendedStrokeWorldPos = worldPoint;
        hasLastAppendedStrokePoint = true;
    }

    // Extra Laplacian pass so the finished stroke has no residual zig-zag. Endpoints are kept.
    private static void SmoothStrokeLine(LineRenderer line, int passes)
    {
        if (line == null || passes <= 0 || line.positionCount < 3) return;

        Vector3[] points = new Vector3[line.positionCount];
        line.GetPositions(points);

        for (int pass = 0; pass < passes; pass++)
        {
            Vector3[] source = points;
            points = new Vector3[source.Length];

            points[0] = source[0];
            points[source.Length - 1] = source[source.Length - 1];

            for (int i = 1; i < source.Length - 1; i++)
                points[i] = (source[i - 1] + source[i] * 2f + source[i + 1]) * 0.25f;
        }

        line.SetPositions(points);
    }

    private void SendCompletedStroke(Transform anchor, LineRenderer line, string toolType)
    {
        if (line.positionCount == 0) return;

        if (toolType == "draw" && strokeFinalSmoothingPasses > 0)
            SmoothStrokeLine(line, strokeFinalSmoothingPasses);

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
        XRKeyboard keyboard = activeSpatialKeyboard;
        DetachSpatialKeyboard();
        if (keyboard != null && keyboard.isOpen) keyboard.Close();

        if (aimPointerInstance != null) Destroy(aimPointerInstance);
        if (arrowPreviewObj != null) Destroy(arrowPreviewObj);
        if (shapePreviewObj != null) Destroy(shapePreviewObj);
        if (activeTextBoxPreview != null && activeTextBoxPreview.rootObj != null)
            Destroy(activeTextBoxPreview.rootObj);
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