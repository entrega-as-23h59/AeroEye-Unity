using UnityEngine;

public class IntentReceiver : MonoBehaviour
{
    [Header("Editor Fallback Defaults")]
    public string defaultMovementSocketUrl = "ws://192.168.1.100:8080/ws/movement";
    public string defaultDrawSocketUrl = "ws://192.168.1.100:8080/ws/draw";
    public string defaultVideoWebrtcUrl = "http://192.168.1.100:8889/mystream/whep";
    public string defaultLaravelSessionToken = "dev-editor-session-token";

    public static string MovementSocketUrl { get; private set; }
    public static string DrawSocketUrl { get; private set; }
    public static string VideoWebrtcUrl { get; private set; }
    public static string LaravelSessionToken { get; private set; }

    void Awake()
    {
        DontDestroyOnLoad(gameObject);

        // Initialize with Inspector defaults first
        MovementSocketUrl = defaultMovementSocketUrl;
        DrawSocketUrl = defaultDrawSocketUrl;
        VideoWebrtcUrl = defaultVideoWebrtcUrl;
        LaravelSessionToken = defaultLaravelSessionToken;

#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (AndroidJavaObject currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (AndroidJavaObject intent = currentActivity.Call<AndroidJavaObject>("getIntent"))
            {
                if (intent.Call<bool>("hasExtra", "MOVEMENT_SOCKET_URL"))
                {
                    MovementSocketUrl = intent.Call<string>("getStringExtra", "MOVEMENT_SOCKET_URL");
                }
                if (intent.Call<bool>("hasExtra", "VIDEO_WEBRTC_URL"))
                {
                    VideoWebrtcUrl = intent.Call<string>("getStringExtra", "VIDEO_WEBRTC_URL");
                }
                if (intent.Call<bool>("hasExtra", "LARAVEL_SESSION_TOKEN"))
                {
                    LaravelSessionToken = intent.Call<string>("getStringExtra", "LARAVEL_SESSION_TOKEN");
                }
                if (intent.Call<bool>("hasExtra", "DRAW_SOCKET_URL"))
                {
                    DrawSocketUrl = intent.Call<string>("getStringExtra", "DRAW_SOCKET_URL");
                }
            }
            Debug.Log($"[Auth] Loaded session config | Movement: {MovementSocketUrl} | WebRTC: {VideoWebrtcUrl} | Token len: {LaravelSessionToken?.Length ?? 0}");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[Auth] Failed to read Intent extras: {ex.Message}");
        }
#endif
    }
}
