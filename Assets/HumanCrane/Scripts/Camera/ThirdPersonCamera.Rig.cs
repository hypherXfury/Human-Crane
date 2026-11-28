using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Crane rig views (new GDD: "side-on gameplay camera that frames the whole rig, plus a closer hook camera",
    /// and the Winch's "spotter view of the drop zone"):
    /// - Counterweight / Pivot / Winch: side-on view of the whole rig (beam, rope, hook). It follows the beam as it
    ///   turns and stays on the side it started on. Mouse swings it around a bit (±80°), wheel zooms.
    /// - Hook: a steady camera on the hook player. It follows the swing softly, keeps the horizon level, and the
    ///   mouse looks around.
    /// - Spotter: the drop zone from above and in front, with the load coming in (and its drop line). Whoever runs the
    ///   winch has it: the Winch, or the Hook when the winch is merged into the Hook (two players).
    /// Tab / Y steps through the views the part has: Hook → wide (side) → spotter; Winch → side → spotter.
    /// While the crane goes over, the crew that was on it keeps the side view to watch the crash.
    /// </summary>
    public partial class ThirdPersonCamera
    {
        [Header("Crane rig views")]
        [Tooltip("Distance (m) of the side-on view that frames the whole rig.")]
        [SerializeField] float rigViewDistance = 15f;
        [SerializeField] float rigViewMinDistance = 8f;
        [SerializeField] float rigViewMaxDistance = 28f;
        [SerializeField] float rigViewPitch = 16f;
        [Tooltip("Distance (m) of the Hook camera.")]
        [SerializeField] float hookViewDistance = 5.5f;
        [Tooltip("How quickly the Hook camera follows the swinging player (lower = steadier, less motion sickness).")]
        [SerializeField] float hookFollowSharpness = 3.5f;
        [Tooltip("Distance (m) of the spotter view from the drop zone.")]
        [SerializeField] float spotterDistance = 10f;
        [Tooltip("How steeply (degrees) the spotter view looks down at the drop zone.")]
        [SerializeField] float spotterPitch = 42f;

        enum RigView { None, Side, Hook, Spotter }

        RigView rigView;
        int viewStep;               // which of the part's views Tab has picked
        RigPart lastPart;
        bool crashView;             // was on the crane when it went over
        float rigSide = 1f;         // which side of the beam the side view looks from
        float rigBaseYaw;
        float rigYawOffset;
        float rigDistance = -1f;
        float hookDistance = -1f;
        float spotYawOffset, spotPitchNow, spotDistanceNow = -1f;
        Vector3 rigFocus;

        /// <summary>True while a crane rig view is on (the local player has a part).</summary>
        public bool InRigView => rigView != RigView.None;
        /// <summary>The Hook's wide (side-on) view is on.</summary>
        public bool WideView => rigView == RigView.Side && lastPart == RigPart.Hook;
        /// <summary>The spotter view of the drop zone is on.</summary>
        public bool InSpotterView => rigView == RigView.Spotter;

        bool UpdateRigCamera(PlayerController player, LocalInput input, Vector2 look, float wheel, float dt)
        {
            CraneRig rig = CraneRig.Instance;
            bool hasRig = rig != null && rig.IsSpawned && rig.BeamPivot != null && rig.Tip != null;
            RigPart part = hasRig ? rig.SeatOf(player.OwnerClientId) : RigPart.None;

            // Thrown off by a tip-over: keep watching the crane go over (side view) until it stands up again.
            if (hasRig && rig.IsTipping && part == RigPart.None && lastPart != RigPart.None) crashView = true;
            if (!hasRig || !rig.IsTipping) crashView = false;

            if (part != lastPart && part != RigPart.None) viewStep = 0;
            if (part != RigPart.None || !crashView) lastPart = part;

            if (part == RigPart.None && !crashView)
            {
                if (rigView != RigView.None)
                {
                    rigView = RigView.None;
                    initialized = false; // over the shoulder again, snapped onto the worker
                }
                return false;
            }

            if (rigDistance < 0f) rigDistance = rigViewDistance;
            if (hookDistance < 0f) hookDistance = hookViewDistance;
            if (spotDistanceNow < 0f) spotDistanceNow = spotterDistance;

            RigView wanted = RigView.Side;
            if (!crashView)
            {
                ChallengeManager manager = ChallengeManager.Instance;
                DeliveryZone zone = manager != null && manager.IsSpawned ? manager.CurrentZone : null;
                bool spotter = zone != null && rig.Controls(player.OwnerClientId, RigPart.Winch);
                int count = (part == RigPart.Hook ? 2 : 1) + (spotter ? 1 : 0);
                if (input.WideViewPressed) viewStep = (viewStep + 1) % count;
                viewStep = Mathf.Clamp(viewStep, 0, count - 1);
                if (part == RigPart.Hook) wanted = viewStep == 0 ? RigView.Hook : viewStep == 1 ? RigView.Side : RigView.Spotter;
                else wanted = viewStep == 0 ? RigView.Side : RigView.Spotter;

                if (wanted == RigView.Spotter) SpotterView(rig, zone, look, wheel, dt);
                else if (wanted == RigView.Hook) HookView(player, look, wheel, dt);
                else SideView(rig, look, wheel, dt);
            }
            else
            {
                SideView(rig, look, wheel, dt);
            }

            initialized = false;
            lastFollowed = null;
            return true;
        }

        void SideView(CraneRig rig, Vector2 look, float wheel, float dt)
        {
            Vector3 forward = rig.BeamForwardFlat;
            float beamYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            if (rigView != RigView.Side)
            {
                // Start on the side of the beam the camera is already on, at about the current angle.
                float fromRight = Mathf.Abs(Mathf.DeltaAngle(yaw, beamYaw + 90f));
                float fromLeft = Mathf.Abs(Mathf.DeltaAngle(yaw, beamYaw - 90f));
                rigSide = fromRight <= fromLeft ? 1f : -1f;
                rigBaseYaw = beamYaw + 90f * rigSide;
                rigYawOffset = Mathf.Clamp(Mathf.DeltaAngle(rigBaseYaw, yaw), -45f, 45f);
                pitch = Mathf.Clamp(Mathf.Max(pitch, rigViewPitch), 5f, 55f);
                if (rigView == RigView.None) rigFocus = RigFocus(rig);
                rigView = RigView.Side;
            }

            rigYawOffset = Mathf.Clamp(rigYawOffset + look.x, -80f, 80f);
            pitch = Mathf.Clamp(pitch - look.y, 5f, 55f);
            if (Mathf.Abs(wheel) > 0.01f)
            {
                rigDistance = Mathf.Clamp(rigDistance - Mathf.Sign(wheel) * 1.2f, rigViewMinDistance, rigViewMaxDistance);
            }

            // Follow the beam round (softly), stay side-on to it.
            rigBaseYaw = Mathf.LerpAngle(rigBaseYaw, beamYaw + 90f * rigSide, 1f - Mathf.Exp(-3f * dt));
            yaw = Mathf.Repeat(rigBaseYaw + rigYawOffset, 360f);
            rigFocus = Vector3.Lerp(rigFocus, RigFocus(rig), 1f - Mathf.Exp(-4f * dt));

            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 back = rotation * Vector3.back;
            float distance = CastDistance(rigFocus, back, rigDistance);
            transform.SetPositionAndRotation(rigFocus + back * distance, rotation);
        }

        /// <summary>Between the post top and the tip, pulled down toward the hook: the whole rig in frame.</summary>
        static Vector3 RigFocus(CraneRig rig)
        {
            Vector3 beam = Vector3.Lerp(rig.BeamPivot.position, rig.Tip.position, 0.35f);
            return Vector3.Lerp(beam, rig.VisualHookRopePoint(), 0.35f);
        }

        void HookView(PlayerController player, Vector2 look, float wheel, float dt)
        {
            Vector3 target = player.transform.position + Vector3.up * 1.2f;
            if (rigView != RigView.Hook)
            {
                rigFocus = target;
                currentDistance = hookDistance;
                pitch = Mathf.Clamp(pitch, -30f, 70f);
                rigView = RigView.Hook;
            }

            yaw = Mathf.Repeat(yaw + look.x, 360f);
            pitch = Mathf.Clamp(pitch - look.y, -30f, 70f);
            if (Mathf.Abs(wheel) > 0.01f) hookDistance = Mathf.Clamp(hookDistance - Mathf.Sign(wheel) * 0.6f, 3f, 12f);

            // Steady: follows the swinging player softly (softer still up and down), never rolls.
            float k = 1f - Mathf.Exp(-hookFollowSharpness * dt);
            float kv = 1f - Mathf.Exp(-hookFollowSharpness * 0.7f * dt);
            rigFocus = new Vector3(Mathf.Lerp(rigFocus.x, target.x, k), Mathf.Lerp(rigFocus.y, target.y, kv), Mathf.Lerp(rigFocus.z, target.z, k));

            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 back = rotation * Vector3.back;
            float allowed = CastDistance(rigFocus, back, hookDistance);
            currentDistance = allowed < currentDistance ? allowed : Mathf.MoveTowards(currentDistance, allowed, easeOutSpeed * dt);
            transform.SetPositionAndRotation(rigFocus + back * currentDistance, rotation);
        }

        /// <summary>
        /// The drop zone from above, looking from the crane's side (so the load comes in toward the camera's view).
        /// Mouse swings it round the zone (±75°) and tilts it; the wheel zooms when it doesn't run the winch.
        /// </summary>
        void SpotterView(CraneRig rig, DeliveryZone zone, Vector2 look, float wheel, float dt)
        {
            Vector3 focus = zone.Center + Vector3.up * 0.3f;
            Vector3 toZone = focus - (rig.Turntable != null ? rig.Turntable.position : rig.transform.position);
            toZone.y = 0f;
            float baseYaw = toZone.sqrMagnitude > 0.01f ? Mathf.Atan2(toZone.x, toZone.z) * Mathf.Rad2Deg : yaw;
            if (rigView != RigView.Spotter)
            {
                spotYawOffset = 25f;
                spotPitchNow = spotterPitch;
                rigFocus = focus;
                rigView = RigView.Spotter;
            }

            spotYawOffset = Mathf.Clamp(spotYawOffset + look.x, -75f, 75f);
            spotPitchNow = Mathf.Clamp(spotPitchNow - look.y, 15f, 80f);
            if (Mathf.Abs(wheel) > 0.01f) spotDistanceNow = Mathf.Clamp(spotDistanceNow - Mathf.Sign(wheel) * 1f, 5f, 18f);

            rigFocus = Vector3.Lerp(rigFocus, focus, 1f - Mathf.Exp(-4f * dt));
            yaw = Mathf.Repeat(baseYaw + spotYawOffset, 360f);
            pitch = spotPitchNow;
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 back = rotation * Vector3.back;
            float distance = CastDistance(rigFocus, back, spotDistanceNow);
            transform.SetPositionAndRotation(rigFocus + back * distance, rotation);
        }
    }
}
