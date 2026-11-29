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

    [Header("Tag & Panel Distance Settings")]
    public float tagSizeMeters = 0.80f;
    public float panelDistanceMeters = 4.0f;
    [Range(1, 4)]
    public int decimation = 2;

    [Header("Continuous Tracking Settings")]
    [Tooltip("Keep at 0 (or very low like 0.01) so moving tags in the video update immediately")]
    public float positionDeadzoneMeters = 0.01f;
    public float rotationDeadzoneDegrees = 0.5f;
    [Tooltip("How fast the panel follows the moving tag (higher = tighter follow)")]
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
        public Vector3 worldPos;
        public Quaternion worldRot;
        public float centerScore;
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
                Vector3 rawWorldPos = view.detectorCamera.transform.TransformPoint(tag.Position);
                Vector3 rayDir = (rawWorldPos - view.detectorCamera.transform.position).normalized;
                Vector3 targetPos = view.detectorCamera.transform.position + rayDir * panelDistanceMeters;
                Quaternion targetRot = view.detectorCamera.transform.rotation * tag.Rotation;

                // Pick the camera where the tag is closest to the center of the lens
                float angleFromCenter = Vector3.Angle(view.detectorCamera.transform.forward, rayDir);

                if (!bestDetections.TryGetValue(tag.ID, out TagCandidate existing) || angleFromCenter < existing.centerScore)
                {
                    bestDetections[tag.ID] = new TagCandidate
                    {
                        worldPos = targetPos,
                        worldRot = targetRot,
                        centerScore = angleFromCenter,
                        sourceCamName = view.detectorCamera.name
                    };
                }
            }
        }

        RenderTexture.active = previousRT;

        // 2. Continuously update Anchor_Tag_<ID> whenever the tag moves in the video
        foreach (var kvp in bestDetections)
        {
            int tagId = kvp.Key;
            TagCandidate best = kvp.Value;

            if (!activeAnchors.TryGetValue(tagId, out Transform anchor))
            {
                GameObject anchorObj = tagAnchorPrefab != null
                    ? Instantiate(tagAnchorPrefab)
                    : new GameObject($"Anchor_Tag_{tagId}");

                anchorObj.name = $"Anchor_Tag_{tagId}";
                anchor = anchorObj.transform;
                anchor.position = best.worldPos;
                anchor.rotation = best.worldRot;
                activeAnchors[tagId] = anchor;

                if (enableDebugLogs)
                    Debug.Log($"[AprilTag] 🎯 Found Anchor_Tag_{tagId} via '{best.sourceCamName}' at {best.worldPos:F2}");
            }
            else
            {
                float posDelta = Vector3.Distance(anchor.position, best.worldPos);
                float rotDelta = Quaternion.Angle(anchor.rotation, best.worldRot);

                if (posDelta > positionDeadzoneMeters)
                {
                    anchor.position = Vector3.Lerp(anchor.position, best.worldPos, Time.deltaTime * followSmoothSpeed);
                }
                if (rotDelta > rotationDeadzoneDegrees)
                {
                    anchor.rotation = Quaternion.Slerp(anchor.rotation, best.worldRot, Time.deltaTime * followSmoothSpeed);
                }
            }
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
                    Debug.Log($"[AprilTag] 📍 Live tracking ID={kvp.Key} via '{kvp.Value.sourceCamName}' -> Pos={kvp.Value.worldPos:F2}");
                }
            }
        }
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