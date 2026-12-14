using UnityEngine;

public class IntentReceiver : MonoBehaviour
{
    [Header("Editor Fallback Defaults")]
    public string defaultMovementSocketUrl = "ws://192.168.1.100:8080/ws/movement";
    public string defaultDrawSocketUrl = "ws://192.168.1.100:8080/ws/draw";
    public string defaultVideoWebrtcUrl = "http://192.168.1.100:8889/mystream/whep";
    public string defaultLaravelSessionToken = "dev-editor-session-token";

    [Header("Session Context (overridden by intent extras on Android)")]
    public string defaultAnomalyType = "Cracked rotor blade";
    public string defaultBusinessName = "AeroEye";
    public string defaultFactoryName = "Factory 1";
    public string defaultMachine = "Drone 01";

    public static string MovementSocketUrl { get; private set; }
    public static string DrawSocketUrl { get; private set; }
    public static string VideoWebrtcUrl { get; private set; }
    public static string LaravelSessionToken { get; private set; }

    // Session context shown in the hand toolbox.
    public static string AnomalyType { get; private set; }
    public static string BusinessName { get; private set; }
    public static string FactoryName { get; private set; }
    public static string Machine { get; private set; }

    void Awake()
    {
        DontDestroyOnLoad(gameObject);

        // Initialize with Inspector defaults first
        MovementSocketUrl = defaultMovementSocketUrl;
        DrawSocketUrl = defaultDrawSocketUrl;
        VideoWebrtcUrl = defaultVideoWebrtcUrl;
        LaravelSessionToken = defaultLaravelSessionToken;

        AnomalyType = defaultAnomalyType;
        BusinessName = defaultBusinessName;
        FactoryName = defaultFactoryName;
        Machine = defaultMachine;

#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (AndroidJavaObject currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (AndroidJavaObject intent = currentActivity.Call<AndroidJavaObject>("getIntent"))
            {
                if (intent.Call<bool>("hasExtra", "MOVEMENT_SOCKET_URL"))
                    MovementSocketUrl = intent.Call<string>("getStringExtra", "MOVEMENT_SOCKET_URL");

                if (intent.Call<bool>("hasExtra", "VIDEO_WEBRTC_URL"))
                    VideoWebrtcUrl = intent.Call<string>("getStringExtra", "VIDEO_WEBRTC_URL");

                if (intent.Call<bool>("hasExtra", "LARAVEL_SESSION_TOKEN"))
                    LaravelSessionToken = intent.Call<string>("getStringExtra", "LARAVEL_SESSION_TOKEN");

                if (intent.Call<bool>("hasExtra", "DRAW_SOCKET_URL"))
                    DrawSocketUrl = intent.Call<string>("getStringExtra", "DRAW_SOCKET_URL");

                if (intent.Call<bool>("hasExtra", "ANOMALY_TYPE"))
                    AnomalyType = intent.Call<string>("getStringExtra", "ANOMALY_TYPE");

                if (intent.Call<bool>("hasExtra", "BUSINESS_NAME"))
                    BusinessName = intent.Call<string>("getStringExtra", "BUSINESS_NAME");

                if (intent.Call<bool>("hasExtra", "FACTORY_NAME"))
                    FactoryName = intent.Call<string>("getStringExtra", "FACTORY_NAME");

                if (intent.Call<bool>("hasExtra", "MACHINE"))
                    Machine = intent.Call<string>("getStringExtra", "MACHINE");
            }

            Debug.Log($"[Auth] Session config | Movement: {MovementSocketUrl} | WebRTC: {VideoWebrtcUrl} | Token len: {LaravelSessionToken?.Length ?? 0}");
            Debug.Log($"[Session] Anomaly: '{AnomalyType}' | Business: '{BusinessName}' | Factory: '{FactoryName}' | Machine: '{Machine}'");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[Auth] Failed to read Intent extras: {ex.Message}");
        }
#endif
    }
}
