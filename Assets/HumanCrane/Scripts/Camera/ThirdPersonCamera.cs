using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace HumanCrane
{
    /// <summary>
    /// Local over-the-shoulder third-person (TPS) camera.
    /// - A pivot at the worker's head height follows the local player tightly; the camera sits a few metres behind it
    ///   and a little to the right, so the worker stands left of the crosshair and the view ahead stays clear.
    /// - Mouse / right stick turn it freely around the worker; W moves where the camera looks (PlayerController).
    /// - Walls push it in quickly (sphere casts from the head out to the shoulder, then back to the camera) and it eases
    ///   back out. Players, loads and broken pieces never push it.
    /// - Wheel zooms between a close shoulder view and a wider view for rigging.
    /// Before the local player exists it slowly orbits the load (menu backdrop).
    /// On the crane rig it switches to the rig views (ThirdPersonCamera.Rig.cs).
    /// Put it on the scene's Main Camera.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public partial class ThirdPersonCamera : MonoBehaviour
    {
        public static ThirdPersonCamera Instance { get; private set; }

        [Header("Over the shoulder")]
        [Tooltip("Height (m) of the point the camera turns around: the worker's head.")]
        [SerializeField] float pivotHeight = 1.6f;
        [Tooltip("Distance (m) behind the pivot.")]
        [SerializeField] float cameraDistance = 3.4f;
        [Tooltip("How far (m) the camera sits to the right of the worker. Negative = left shoulder.")]
        [SerializeField] float shoulderOffset = 0.55f;
        [Tooltip("How far (m) above the pivot the camera sits.")]
        [SerializeField] float shoulderHeight = 0.1f;
        [SerializeField] float minZoomDistance = 1.6f;
        [SerializeField] float maxZoomDistance = 7f;
        [SerializeField] float zoomStep = 0.5f;

        [Header("Look")]
        [SerializeField] float mouseSensitivity = 0.12f;
        [SerializeField] float stickSensitivity = 160f;
        [SerializeField] float minPitch = -40f;
        [SerializeField] float maxPitch = 70f;
        [SerializeField] float startPitch = 12f;
        [Tooltip("How tightly the pivot follows the worker sideways / up and down (higher = tighter).")]
        [SerializeField] float followSharpness = 25f;
        [SerializeField] float verticalFollowSharpness = 12f;

        [Header("Collision")]
        [SerializeField] float collisionRadius = 0.2f;
        [Tooltip("How fast (m/s) the camera eases back out after a wall stopped pushing it in.")]
        [SerializeField] float easeOutSpeed = 4f;

        [Header("Menu backdrop (before you join)")]
        [SerializeField] float backdropDistance = 11f;
        [SerializeField] float backdropTurnSpeed = 6f;

        [Header("Picture safety")]
        [Tooltip("Turn broken pixels (NaN / infinitely bright) black before post-processing (URP's Stop NaN). On the Mac " +
                 "a few such pixels on the truck's loads made bloom flood a third of the screen with white glare.")]
        [SerializeField] bool stopBrokenPixels = true;
        [Tooltip("The brightest value one pixel can feed into bloom. Normal colours here stay below 2, so 4 changes " +
                 "nothing you'd see, but one over-bright pixel can't become a huge glare. 0 = keep the scene's bloom as it is.")]
        [SerializeField] float bloomClamp = 4f;

        public float Yaw => yaw;
        public float Pitch => pitch;
        /// <summary>Degrees of turn per unit of mouse movement (the demo run turns the camera with mouse-like input).</summary>
        public float MouseSensitivity => mouseSensitivity;

        // A followed player moving further than this in one frame was teleported (respawn, restart): cut, don't glide.
        const float TeleportCutDistance = 4f;

        float yaw;
        float pitch;
        float zoom;            // current wanted distance (wheel)
        float currentDistance; // after collisions
        Vector3 pivot;
        bool initialized;
        PlayerController lastFollowed;
        Vector3 lastFollowedPosition;
        readonly RaycastHit[] hits = new RaycastHit[16];

        void Awake()
        {
            Instance = this;
            yaw = transform.eulerAngles.y;
            pitch = startPitch;
            zoom = cameraDistance;
            currentDistance = cameraDistance;
            ApplyPictureSafety();
        }

        /// <summary>
        /// Guards the picture against a few broken pixels. URP's Stop NaN pass turns NaN / infinite pixels black, and a
        /// bloom clamp caps what any one pixel adds to bloom. Without them, a handful of bad pixels (playtest 12-03, on
        /// the Mac: on the truck by the glass cabinet, gone once a load was touched) became a white glare a third of the
        /// screen wide. The volume profile asset is not changed: Volume.profile is a copy for this play session.
        /// </summary>
        void ApplyPictureSafety()
        {
            if (stopBrokenPixels) GetComponent<Camera>().GetUniversalAdditionalCameraData().stopNaN = true;
            if (bloomClamp <= 0f) return;
            foreach (Volume volume in FindObjectsByType<Volume>())
            {
                if (volume.sharedProfile == null) continue;
                if (!volume.profile.TryGet(out Bloom bloom)) continue;
                if (!bloom.clamp.overrideState || bloom.clamp.value > bloomClamp) bloom.clamp.Override(bloomClamp);
            }
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            LocalInput input = LocalInput.Instance;

            Vector2 look = input.LookDelta * mouseSensitivity + input.LookStick * (stickSensitivity * dt);
            // Notches, not raw scroll: a trackpad scrolls a little every frame and would zoom on its own.
            float wheel = CraneRig.LocalUsesWinchLever ? 0f : input.WheelNotch; // the wheel runs the crane winch instead

            PlayerController player = PlayerController.Local;
            if (player != null && UpdateRigCamera(player, input, look, wheel, dt)) return;

            yaw = Mathf.Repeat(yaw + look.x, 360f);
            pitch = Mathf.Clamp(pitch - look.y, minPitch, maxPitch);
            if (Mathf.Abs(wheel) > 0.01f) zoom = Mathf.Clamp(zoom - Mathf.Sign(wheel) * zoomStep, minZoomDistance, maxZoomDistance);

            if (player == null)
            {
                Backdrop(input, dt);
                lastFollowed = null;
                return;
            }

            // ---- pivot: the worker's head (tight sideways, a little softer up/down so steps don't jolt the view)
            Vector3 playerPosition = player.transform.position;
            bool teleported = player == lastFollowed &&
                              (playerPosition - lastFollowedPosition).sqrMagnitude > TeleportCutDistance * TeleportCutDistance;
            if (player != lastFollowed || teleported) initialized = false;
            lastFollowed = player;
            lastFollowedPosition = playerPosition;

            Vector3 target = playerPosition + Vector3.up * pivotHeight;
            if (!initialized)
            {
                pivot = target;
                currentDistance = zoom;
                initialized = true;
            }
            float k = 1f - Mathf.Exp(-followSharpness * dt);
            float kv = 1f - Mathf.Exp(-verticalFollowSharpness * dt);
            pivot = new Vector3(Mathf.Lerp(pivot.x, target.x, k), Mathf.Lerp(pivot.y, target.y, kv), Mathf.Lerp(pivot.z, target.z, k));

            // ---- shoulder, then back to the camera, both stopped by walls
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 side = rotation * new Vector3(shoulderOffset, shoulderHeight, 0f);
            float sideLength = side.magnitude;
            Vector3 shoulder = pivot;
            if (sideLength > 0.001f) shoulder = pivot + side * (CastDistance(pivot, side / sideLength, sideLength) / sideLength);

            Vector3 back = rotation * Vector3.back;
            float allowed = CastDistance(shoulder, back, zoom);
            // In at once (never inside a wall), out smoothly (no popping).
            currentDistance = allowed < currentDistance ? allowed : Mathf.MoveTowards(currentDistance, allowed, easeOutSpeed * dt);

            transform.SetPositionAndRotation(shoulder + back * currentDistance, rotation);
        }

        /// <summary>Menu backdrop: slow orbit around the current load.</summary>
        void Backdrop(LocalInput input, float dt)
        {
            ChallengeManager manager = ChallengeManager.Instance;
            Load load = manager != null ? manager.CurrentLoad : null;
            Vector3 focus = load != null ? load.VisualCenter : Vector3.up;
            if (!input.GameplayEnabled) yaw = Mathf.Repeat(yaw + backdropTurnSpeed * dt, 360f);

            Quaternion rotation = Quaternion.Euler(Mathf.Max(pitch, 15f), yaw, 0f);
            Vector3 back = rotation * Vector3.back;
            float distance = CastDistance(focus, back, backdropDistance);
            transform.SetPositionAndRotation(focus + back * distance, rotation);
            initialized = false; // snap onto the worker when it appears
        }

        /// <summary>How far a camera-sized sphere can travel from <paramref name="origin"/> before touching level geometry.</summary>
        float CastDistance(Vector3 origin, Vector3 direction, float maxDistance)
        {
            int count = Physics.SphereCastNonAlloc(origin, collisionRadius, direction, hits, maxDistance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = maxDistance;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.rigidbody != null) continue; // players, loads and debris never push the camera
                if (hit.distance <= 0f) continue;    // started inside a collider
                best = Mathf.Min(best, hit.distance);
            }
            return Mathf.Max(0.05f, best);
        }
    }
}
