using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[Serializable]
public class StrokePayload
{
    public int tagId;
    public string colorHex;
    public float width;
    public List<Vector3> localPoints = new List<Vector3>();
}

public class TagAnnotationPlacer : MonoBehaviour
{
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

    [Header("Undo Keybind (Right Controller Side / Grip Button)")]
    public InputActionProperty undoAction;

    [Header("Brush Settings")]
    public Color activeDrawColor = Color.red;

    [Header("Aim Pointer Settings")]
    public bool showAimPointer = true;
    public float pointerDiameter = 0.03f;

    [Header("Debug Logs")]
    public bool enableDebugLogs = true;

    private LineRenderer currentLine;
    private Transform currentAnchor;
    private int pointCount = 0;
    private bool wasHittingLastFrame = false;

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

        CreateAimPointer();

        activeDrawServerUrl = ResolveDrawServerUrl();
        await ConnectDrawSocket();
    }

    // --- PUBLIC UI METHODS FOR HAND MENU BUTTONS ---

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

        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] 🎨 Brush color changed to #{ColorUtility.ToHtmlStringRGB(activeDrawColor)}");
    }

    public void UndoLastStroke()
    {
        if (enableDebugLogs)
            Debug.Log($"[TagPlacer] ↩️ Undo triggered! History count before undo: {strokeHistory.Count}");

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
            Debug.Log($"[TagPlacer] ✅ Undid last stroke. Remaining strokes: {strokeHistory.Count}");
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
        // 1. Check Unity EventSystem (works with XRI UI Ray Interactors & Canvas buttons)
        if (EventSystem.current != null)
        {
            // Check standard pointer ID (-1) and XRI controller pointer IDs (0..5)
            if (EventSystem.current.IsPointerOverGameObject())
                return true;

            for (int id = 0; id <= 5; id++)
            {
                if (EventSystem.current.IsPointerOverGameObject(id))
                    return true;
            }
        }

        // 2. Check physical/UI collider mask in front of the drawing surface (if assigned)
        if (uiBlockingMask.value != 0 && rightHandRayOrigin != null)
        {
            if (Physics.Raycast(rightHandRayOrigin.position, rightHandRayOrigin.forward, 3f, uiBlockingMask))
                return true;
        }

        return false;
    }

    void Update()
    {
        // Check hardware Undo button on the right controller
        if (undoAction.action != null && undoAction.action.WasPressedThisFrame())
        {
            UndoLastStroke();
        }

        if (triggerAction.action == null || rightHandRayOrigin == null) return;

        // If the user is pointing at the Hand Menu toolbox, hide the drawing dot and don't start new strokes
        bool pointingAtUI = IsPointerOverHandMenu();
        if (pointingAtUI)
        {
            UpdateAimPointer(false, Vector3.zero, Vector3.up, 0);

            // If a stroke was mid-draw and the user released the trigger while over UI, still finish & send it
            if (triggerAction.action.WasReleasedThisFrame() && currentLine != null)
            {
                SendCompletedStroke(currentAnchor, currentLine);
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

            if (justPressed)
            {
                StartNewStroke(anchor, hit.point, hit.normal);
            }
            else if (isPressed && currentLine != null && currentAnchor == anchor)
            {
                AddPointToStroke(anchor, hit.point, hit.normal);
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

        if (triggerAction.action.WasReleasedThisFrame() && currentLine != null)
        {
            if (enableDebugLogs)
            {
                Debug.Log($"[TagPlacer] ✅ Released button — sending stroke ({pointCount} points) from '{currentAnchor.name}'");
            }

            SendCompletedStroke(currentAnchor, currentLine);

            currentLine = null;
            currentAnchor = null;
        }
    }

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
        currentLine.useWorldSpace = false;

        if (lineMaterial != null)
        {
            Material strokeMat = new Material(lineMaterial);
            if (strokeMat.HasProperty("_BaseColor"))
                strokeMat.SetColor("_BaseColor", activeDrawColor);
            strokeMat.color = activeDrawColor;
            currentLine.material = strokeMat;
        }

        currentLine.startColor = activeDrawColor;
        currentLine.endColor = activeDrawColor;
        currentLine.startWidth = 0.015f;
        currentLine.endWidth = 0.015f;
        currentLine.positionCount = 0;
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

    private void SendCompletedStroke(Transform anchor, LineRenderer line)
    {
        if (line.positionCount == 0) return;

        int tagId = 0;
        if (anchor.name.StartsWith("Anchor_Tag_"))
        {
            int.TryParse(anchor.name.Replace("Anchor_Tag_", ""), out tagId);
        }

        StrokePayload payload = new StrokePayload
        {
            tagId = tagId,
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(activeDrawColor),
            width = line.startWidth
        };

        Vector3[] positions = new Vector3[line.positionCount];
        line.GetPositions(positions);
        payload.localPoints.AddRange(positions);

        string json = JsonUtility.ToJson(payload);
        _ = SendDrawMessageAsync(json);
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
                Debug.Log("[TagPlacer] 📤 Stroke sent to server!");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[TagPlacer] WebSocket send error: {ex.Message}");
        }
    }

    private async void OnDestroy()
    {
        if (aimPointerInstance != null) Destroy(aimPointerInstance);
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