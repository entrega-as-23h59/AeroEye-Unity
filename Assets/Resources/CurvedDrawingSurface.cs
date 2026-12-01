using UnityEngine;

[RequireComponent(typeof(MeshFilter), typeof(MeshCollider))]
public class CurvedDrawingSurface : MonoBehaviour
{
    [Header("Sphere Settings")]
    [Tooltip("Radius of the 360 sphere around the viewer (e.g., 4.0m)")]
    public float sphereRadius = 4.0f;

    [Tooltip("Check this for a complete 360x180 closed sphere around you")]
    public bool isFull360Sphere = true;

    [Header("Partial Dome Overrides (Only if Full 360 is unchecked)")]
    [Range(30f, 360f)]
    public float horizontalAngle = 360f;

    [Range(20f, 180f)]
    public float verticalAngle = 180f;

    [Header("Mesh Resolution")]
    public int horizontalSegments = 48;
    public int verticalSegments = 32;

    void Awake()
    {
        BuildCurvedSurface();
    }

    [ContextMenu("Rebuild Surface Now")]
    public void BuildCurvedSurface()
    {
        Mesh mesh = new Mesh();
        mesh.name = "Full360SphereSurface";

        float hSpan = isFull360Sphere ? 360f : horizontalAngle;
        float vSpan = isFull360Sphere ? 180f : verticalAngle;

        int numVertsX = horizontalSegments + 1;
        int numVertsY = verticalSegments + 1;
        Vector3[] vertices = new Vector3[numVertsX * numVertsY];
        int[] triangles = new int[horizontalSegments * verticalSegments * 12];

        float halfH = hSpan * 0.5f * Mathf.Deg2Rad;
        float halfV = vSpan * 0.5f * Mathf.Deg2Rad;

        int vIndex = 0;
        for (int y = 0; y < numVertsY; y++)
        {
            float vFrac = (float)y / verticalSegments;
            float pitch = Mathf.Lerp(-halfV, halfV, vFrac);

            for (int x = 0; x < numVertsX; x++)
            {
                float hFrac = (float)x / horizontalSegments;
                float yaw = Mathf.Lerp(-halfH, halfH, hFrac);

                Vector3 dirFromCenter = new Vector3(
                    Mathf.Cos(pitch) * Mathf.Sin(yaw),
                    Mathf.Sin(pitch),
                    Mathf.Cos(pitch) * Mathf.Cos(yaw)
                );

                // Places the tag at (0,0,0) on the front wall and wraps the entire sphere
                // 360 degrees around the viewer at (0, 0, -sphereRadius)
                vertices[vIndex++] = new Vector3(
                    dirFromCenter.x * sphereRadius,
                    dirFromCenter.y * sphereRadius,
                    (dirFromCenter.z - 1f) * sphereRadius
                );
            }
        }

        int tIndex = 0;
        for (int y = 0; y < verticalSegments; y++)
        {
            for (int x = 0; x < horizontalSegments; x++)
            {
                int bottomLeft = y * numVertsX + x;
                int bottomRight = bottomLeft + 1;
                int topLeft = bottomLeft + numVertsX;
                int topRight = topLeft + 1;

                // Inward-facing triangles (visible/drawable from inside the sphere)
                triangles[tIndex++] = bottomLeft;
                triangles[tIndex++] = bottomRight;
                triangles[tIndex++] = topLeft;

                triangles[tIndex++] = topLeft;
                triangles[tIndex++] = bottomRight;
                triangles[tIndex++] = topRight;

                // Outward-facing triangles (so raycasts never miss regardless of anchor rotation)
                triangles[tIndex++] = bottomLeft;
                triangles[tIndex++] = topLeft;
                triangles[tIndex++] = bottomRight;

                triangles[tIndex++] = topLeft;
                triangles[tIndex++] = topRight;
                triangles[tIndex++] = bottomRight;
            }
        }

        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();

        GetComponent<MeshFilter>().sharedMesh = mesh;

        MeshCollider meshCol = GetComponent<MeshCollider>();
        meshCol.sharedMesh = null;
        meshCol.sharedMesh = mesh;
        meshCol.convex = false;
    }
}