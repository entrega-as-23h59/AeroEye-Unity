using System;
using UnityEngine;

public class IntentReceiver : MonoBehaviour
{
    [Header("Editor Fallback Defaults")]
    public string defaultMovementSocketUrl = "ws://192.168.1.100:8080/ws/movement";
    public string defaultDrawSocketUrl = "ws://192.168.1.100:8080/ws/draw";
    public string defaultVideoWebrtcUrl = "http://192.168.1.100:8889/mystream/whep";
    public string defaultLaravelSessionToken = "dev-editor-session-token";

    [Header("Session Auth")]
    [Tooltip("Query parameter name used to pass the session token on the WebSocket URLs")]
    public string sessionTokenQueryParam = "session_token";

    [Header("Session Context (overridden by intent extras on Android)")]
    public string defaultAnomalyType = "Cracked rotor blade";
    public string defaultBusinessName = "AeroEye";
    public string defaultFactoryName = "Factory 1";
    public string defaultMachine = "Drone 01";

    public static string MovementSocketUrl { get; private set; }
    public static string DrawSocketUrl { get; private set; }
    public static string VideoWebrtcUrl { get; private set; }
    public static string LaravelSessionToken { get; private set; }
    public static string SessionTokenQueryParam { get; private set; } = "session_token";

    public static bool HasSessionToken => !string.IsNullOrWhiteSpace(LaravelSessionToken);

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
        SessionTokenQueryParam = string.IsNullOrWhiteSpace(sessionTokenQueryParam)
            ? "session_token"
            : sessionTokenQueryParam.Trim();

#if UNITY_ANDROID && !UNITY_EDITOR
        // A build must get the token from the host app. The Inspector fallback is only for
        // the editor, so a missing intent extra really means "not authenticated".
        LaravelSessionToken = "";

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

            if (!HasSessionToken)
                Debug.LogError("[Auth] No LARAVEL_SESSION_TOKEN intent extra. Movement and draw sockets will not connect.");

            Debug.Log($"[Auth] Session config | Movement: {MovementSocketUrl} | WebRTC: {VideoWebrtcUrl} | Token len: {LaravelSessionToken?.Length ?? 0}");
            Debug.Log($"[Session] Anomaly: '{AnomalyType}' | Business: '{BusinessName}' | Factory: '{FactoryName}' | Machine: '{Machine}'");
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[Auth] Failed to read Intent extras: {ex.Message}");
        }
#endif
    }

    /// <summary>
    /// Appends the session token as a query parameter (the Authorization header is also set
    /// by the sockets). Servers that authenticate the WebSocket upgrade can read it from
    /// either place. Returns the URL unchanged when there is no token.
    /// </summary>
    public static string BuildAuthenticatedUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !HasSessionToken)
            return url;

        string separator = url.Contains("?") ? "&" : "?";
        return url + separator
            + Uri.EscapeDataString(SessionTokenQueryParam)
            + "=" + Uri.EscapeDataString(LaravelSessionToken);
    }
}
