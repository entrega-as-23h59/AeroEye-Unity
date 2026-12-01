using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;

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
    public InputActionProperty triggerAction;
    public GameObject markerPrefab;
    public Material lineMaterial;

    [Header("Aim Pointer Settings")]
    public bool showAimPointer = true;
    public float pointerDiameter = 0.03f;
    public Color pointerColor = Color.cyan;

    [Header("Debug Logs")]
    public bool enableDebugLogs = true;

    private LineRenderer currentLine;
    private Transform currentAnchor;
    private int pointCount = 0;
    private bool wasHittingLastFrame = false;

    private GameObject aimPointerInstance;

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
                rend.material.color = pointerColor;
            }
        }

        aimPointerInstance.name = "DrawingAimPointer";

        // Remove any colliders so the pointer never intercepts the drawing raycast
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

    void OnEnable() => triggerAction.action?.Enable();
    void OnDisable() => triggerAction.action?.Disable();

    void Update()
    {
        if (triggerAction.action == null || rightHandRayOrigin == null) return;

        bool isPressed = triggerAction.action.IsPressed();
        bool justPressed = triggerAction.action.WasPressedThisFrame();

        if (justPressed && enableDebugLogs)
        {
            Debug.Log("[TagPlacer] 🔫 Trigger pressed!");
        }

        if (Physics.Raycast(rightHandRayOrigin.position, rightHandRayOrigin.forward, out RaycastHit hit, 15f, drawingSurfaceMask))
        {
            Transform anchor = hit.collider.transform.root;

            // Update pointer position right on the exact stroke offset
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

            if (justPressed && enableDebugLogs)
            {
                if (Physics.Raycast(rightHandRayOrigin.position, rightHandRayOrigin.forward, out RaycastHit anyHit, 25f))
                {
                    Debug.LogWarning($"[TagPlacer] ⚠️ Ray missed DrawingSurfaceMask, but hit '{anyHit.collider.name}' on layer '{LayerMask.LayerToName(anyHit.collider.gameObject.layer)}' at distance {anyHit.distance:F2}m!");
                }
                else
                {
                    Debug.LogWarning("[TagPlacer] ⚠️ Trigger pressed, and ray hit NOTHING within 25m on any layer! Check Scene view to see where Anchor_Tag_0 and RightHandRayOrigin are pointing.");
                }
            }
        }

        // Send the completed stroke ONLY when the draw button is released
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

        // Match the drawing surface layer so AprilTag detector cameras ignore the dot
        if (aimPointerInstance.layer != surfaceLayer)
            aimPointerInstance.layer = surfaceLayer;

        // Place at the exact same 1cm normal offset where ink points spawn
        aimPointerInstance.transform.position = worldHitPoint + worldHitNormal * 0.01f;
        aimPointerInstance.transform.rotation = Quaternion.LookRotation(worldHitNormal);
    }

    private void StartNewStroke(Transform anchor, Vector3 worldHitPoint, Vector3 worldHitNormal)
    {
        currentAnchor = anchor;
        GameObject strokeObj = new GameObject("AnchoredStroke");
        strokeObj.layer = anchor.gameObject.layer; // Keep strokes hidden from AprilTag detector cameras
        strokeObj.transform.SetParent(anchor, false);

        currentLine = strokeObj.AddComponent<LineRenderer>();
        currentLine.useWorldSpace = false;
        currentLine.material = lineMaterial;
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
        // Offset along the curved surface's normal so strokes float 1cm in front of the sphere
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

        Color lineColor = line.material != null && line.material.HasProperty("_BaseColor")
            ? line.material.GetColor("_BaseColor")
            : line.startColor;

        StrokePayload payload = new StrokePayload
        {
            tagId = tagId,
            colorHex = "#" + ColorUtility.ToHtmlStringRGBA(lineColor),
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