using System;
using System.Collections.Generic;
using UnityEngine;
using AprilTag;

[Serializable]
public class StaticDetectorView
{
    public string viewName = "Camera View";
    public Camera detectorCamera;
    public RenderTexture detectorRT;
    [HideInInspector] public TagDetector detector;
    [HideInInspector] public Texture2D readbackTex;
    [HideInInspector] public Color32[] pixelBuffer;
}

public class AprilTagAnchorManager : MonoBehaviour
{
    [Header("3 Static Detector Cameras")]
    [Tooltip("Assign your 3 static cameras and their separate RenderTextures")]
    public List<StaticDetectorView> detectorViews = new List<StaticDetectorView>();

    [Header("Tag & Sphere Settings")]
    public float tagSizeMeters = 0.80f;
    [Tooltip("Tag distance that maps to sphere scale 1 (0 = use the sphere's own radius). The sphere radius follows the tag distance so annotations stay glued to it.")]
    public float panelDistanceMeters = 4.0f;
    [Range(1, 4)]
    public int decimation = 2;

    [Header("Sphere Anchoring (always centred on the viewer)")]
    [Tooltip("Sphere centre. Defaults to Camera.main (the XR head) when empty.")]
    public Transform viewerTransform;
    [Tooltip("Scale the drawing sphere from how large the AprilTag appears (its estimated distance)")]
    public bool scaleWithTagDistance = true;
    public float minAnchorScale = 0.4f;
    public float maxAnchorScale = 3f;
    public float scaleDeadzone = 0.01f;
    public float scaleSmoothSpeed = 4f;

    [Header("Continuous Tracking Settings")]
    public float rotationDeadzoneDegrees = 0.5f;
    [Tooltip("How fast the sphere rotation follows the tag (higher = tighter follow)")]
    public float followSmoothSpeed = 25f;

    [Header("Annotation Anchor")]
    public GameObject tagAnchorPrefab;

    [Header("Debug Logs")]
    public bool enableDebugLogs = true;
    public float logIntervalSeconds = 1.0f;

    private Dictionary<int, Transform> activeAnchors = new Dictionary<int, Transform>();
    private float nextLogTime = 0f;

    private struct TagCandidate
    {
        public Vector3 direction;       // world direction from the viewer to the tag
        public Quaternion rotation;     // tag rotation in world space
        public float distance;          // estimated tag distance (meters)
        public float centerScore;       // angle from the lens center (lower is better)
        public string sourceCamName;
    }

    void Start()
    {
        if (detectorViews == null || detectorViews.Count == 0)
        {
            Debug.LogError("[AprilTag] ❌ Assign at least 1 StaticDetectorView in the Inspector!");
            return;
        }

        foreach (var view in detectorViews)
        {
            if (view.detectorCamera == null || view.detectorRT == null)
            {
                Debug.LogError($"[AprilTag] ❌ Missing Camera or RenderTexture on '{view.viewName}'!");
                continue;
            }

            int w = view.detectorRT.width;
            int h = view.detectorRT.height;

            view.detector = new TagDetector(w, h, decimation);
            view.readbackTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            view.pixelBuffer = new Color32[w * h];
        }

        Transform viewer = ResolveViewer();
        if (viewer == null)
            Debug.LogError("[AprilTag] ❌ No viewer transform. The sphere cannot be centred on the user.");
        else if (enableDebugLogs)
            Debug.Log($"[AprilTag] Drawing sphere stays centred on '{viewer.name}'.");
    }

    void Update()
    {
        Dictionary<int, TagCandidate> bestDetections = new Dictionary<int, TagCandidate>();
        RenderTexture previousRT = RenderTexture.active;

        // 1. Continuously scan all 3 static cameras every frame
        foreach (var view in detectorViews)
        {
            if (view.detector == null || view.detectorRT == null || view.detectorCamera == null)
                continue;

            // The detectors read a skybox, so only their rotation matters.
            view.detectorCamera.transform.localPosition = Vector3.zero;

            RenderTexture.active = view.detectorRT;
            view.readbackTex.ReadPixels(new Rect(0, 0, view.detectorRT.width, view.detectorRT.height), 0, 0);
            view.readbackTex.Apply();
            view.pixelBuffer = view.readbackTex.GetPixels32();

            float horizontalFov = Camera.VerticalToHorizontalFieldOfView(
                view.detectorCamera.fieldOfView,
                view.detectorCamera.aspect
            );
            view.detector.ProcessImage(view.pixelBuffer, horizontalFov, tagSizeMeters);

            foreach (var tag in view.detector.DetectedTags)
            {
                Vector3 localDirection = tag.Position;
                if (localDirection.sqrMagnitude < 0.0001f)
                    continue;

                // Direction of the tag as seen through the video, and its estimated distance.
                Vector3 worldDirection =
                    (view.detectorCamera.transform.rotation * localDirection).normalized;
                float distance = localDirection.magnitude;

                Quaternion worldRotation =
                    view.detectorCamera.transform.rotation * tag.Rotation;

                // Prefer the camera where the tag is closest to the centre of the lens.
                float angleFromCenter = Vector3.Angle(Vector3.forward, localDirection);

                if (!bestDetections.TryGetValue(tag.ID, out TagCandidate existing) ||
                    angleFromCenter < existing.centerScore)
                {
                    bestDetections[tag.ID] = new TagCandidate
                    {
                        direction = worldDirection,
                        rotation = worldRotation,
                        distance = distance,
                        centerScore = angleFromCenter,
                        sourceCamName = view.detectorCamera.name
                    };
                }
            }
        }

        RenderTexture.active = previousRT;

        // 2. Keep every anchor on a sphere that is centred on the viewer. Only the rotation
        //    and the scale (from the tag's apparent size) change as the tag moves.
        Transform viewer = ResolveViewer();
        if (viewer == null) return;

        Vector3 viewerPosition = viewer.position;

        foreach (var kvp in bestDetections)
        {
            int tagId = kvp.Key;
            TagCandidate best = kvp.Value;

            Quaternion targetRotation = BuildAnchorRotation(best.direction, best.rotation);

            if (!activeAnchors.TryGetValue(tagId, out Transform anchor))
            {
                GameObject anchorObj = tagAnchorPrefab != null
                    ? Instantiate(tagAnchorPrefab)
                    : new GameObject($"Anchor_Tag_{tagId}");

                anchorObj.name = $"Anchor_Tag_{tagId}";
                anchor = anchorObj.transform;
                activeAnchors[tagId] = anchor;

                float baseRadius = GetSphereRadius(anchor);
                float targetScale = GetTargetScale(best.distance, baseRadius);
                anchor.rotation = targetRotation;
                anchor.localScale = Vector3.one * targetScale;
                anchor.position = viewerPosition + anchor.forward * (baseRadius * targetScale);

                if (enableDebugLogs)
                    Debug.Log($"[AprilTag] 🎯 Anchor_Tag_{tagId} via '{best.sourceCamName}' | " +
                              $"distance {best.distance:F2} m | scale {targetScale:F2} | " +
                              $"centre pinned to '{viewer.name}'");
            }
            else
            {
                if (Quaternion.Angle(anchor.rotation, targetRotation) > rotationDeadzoneDegrees)
                {
                    anchor.rotation = Quaternion.Slerp(
                        anchor.rotation,
                        targetRotation,
                        Time.deltaTime * followSmoothSpeed
                    );
                }

                float baseRadius = GetSphereRadius(anchor);
                float targetScale = GetTargetScale(best.distance, baseRadius);
                float currentScale = anchor.localScale.x;
                if (Mathf.Abs(currentScale - targetScale) > scaleDeadzone)
                {
                    float smoothedScale = Mathf.Lerp(
                        currentScale,
                        targetScale,
                        Time.deltaTime * scaleSmoothSpeed
                    );
                    anchor.localScale = Vector3.one * smoothedScale;
                }

                // Pin the sphere centre to the viewer again after the rotation/scale change.
                anchor.position = viewerPosition + anchor.forward * (baseRadius * anchor.localScale.x);
            }
        }

        // Keep every sphere centred on the viewer, even while its tag is not visible.
        foreach (var anchorPair in activeAnchors)
        {
            Transform anchor = anchorPair.Value;
            if (anchor == null) continue;

            float radius = GetSphereRadius(anchor) * anchor.localScale.x;
            anchor.position = viewerPosition + anchor.forward * radius;
        }

        // 3. Always log scanning status even after an anchor was already spawned
        if (enableDebugLogs && Time.time >= nextLogTime)
        {
            nextLogTime = Time.time + logIntervalSeconds;
            if (bestDetections.Count == 0)
            {
                Debug.Log($"[AprilTag] 🔍 Scanning across {detectorViews.Count} cameras... 0 tags currently in view.");
            }
            else
            {
                foreach (var kvp in bestDetections)
                {
                    Debug.Log($"[AprilTag] 📍 Live tracking ID={kvp.Key} via '{kvp.Value.sourceCamName}' | " +
                              $"distance {kvp.Value.distance:F2} m | direction {kvp.Value.direction:F2}");
                }
            }
        }
    }

    // The sphere is centred on the head, so its local forward points from the centre to the
    // surface. The tag's up axis decides the roll around that axis.
    private static Quaternion BuildAnchorRotation(Vector3 outwardDirection, Quaternion tagWorldRotation)
    {
        Vector3 up = Vector3.ProjectOnPlane(tagWorldRotation * Vector3.up, outwardDirection);
        if (up.sqrMagnitude < 0.0001f)
            up = Vector3.ProjectOnPlane(Vector3.up, outwardDirection);
        if (up.sqrMagnitude < 0.0001f)
            up = Vector3.forward;

        return Quaternion.LookRotation(outwardDirection, up.normalized);
    }

    private float GetTargetScale(float tagDistance, float baseRadius)
    {
        if (!scaleWithTagDistance)
            return 1f;

        // With reference == baseRadius the radius ends up equal to the tag distance, so the
        // drawing surface sits where the tag really is and annotations keep its apparent size.
        float reference = panelDistanceMeters > 0.01f ? panelDistanceMeters : Mathf.Max(0.5f, baseRadius);
        return Mathf.Clamp(tagDistance / Mathf.Max(0.05f, reference), minAnchorScale, maxAnchorScale);
    }

    private static float GetSphereRadius(Transform anchor)
    {
        CurvedDrawingSurface surface = anchor != null
            ? anchor.GetComponentInChildren<CurvedDrawingSurface>(true)
            : null;

        return surface != null ? Mathf.Max(0.5f, surface.sphereRadius) : 4f;
    }

    private bool viewerFallbackLogged;

    private Transform ResolveViewer()
    {
        if (viewerTransform != null)
            return viewerTransform;

        if (Camera.main != null)
        {
            viewerTransform = Camera.main.transform;
            return viewerTransform;
        }

        // No MainCamera tag: use the XR/head camera that renders to the screen (the detector
        // cameras render into RenderTextures, so they are skipped).
        Camera best = null;
        Camera[] cameras = Camera.allCameras;
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera cam = cameras[i];
            if (cam == null || cam.targetTexture != null) continue;

            if (best == null) best = cam;
            if (cam.stereoTargetEye != StereoTargetEyeMask.None)
            {
                best = cam;
                break;
            }
        }

        if (best != null)
        {
            viewerTransform = best.transform;
            if (!viewerFallbackLogged)
            {
                viewerFallbackLogged = true;
                Debug.LogWarning($"[AprilTag] Camera.main not found; using '{best.name}' as the sphere centre.");
            }
            return viewerTransform;
        }

        if (detectorViews != null && detectorViews.Count > 0 && detectorViews[0].detectorCamera != null)
        {
            viewerTransform = detectorViews[0].detectorCamera.transform;
            if (!viewerFallbackLogged)
            {
                viewerFallbackLogged = true;
                Debug.LogWarning("[AprilTag] No screen camera found; using the first detector camera as the sphere centre.");
            }
            return viewerTransform;
        }

        return null;
    }

    public Transform GetAnchor(int tagId)
    {
        activeAnchors.TryGetValue(tagId, out Transform anchor);
        return anchor;
    }

    void OnDestroy()
    {
        foreach (var view in detectorViews)
        {
            view.detector?.Dispose();
        }
    }
}
